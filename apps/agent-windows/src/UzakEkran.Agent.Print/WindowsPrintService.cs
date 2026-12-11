using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Printing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using CorePrintJobStatus = UzakEkran.Agent.Core.Models.PrintJobStatus;

namespace UzakEkran.Agent.Print;

/// <summary>
/// Windows print service implementation.
/// Handles remote print jobs by saving as PDF or forwarding to local printers.
/// </summary>
public sealed class WindowsPrintService : IPrintService, IDisposable
{
    private readonly ILogger<WindowsPrintService> _logger;
    private readonly RemotePrintConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<string, PrintJobHistoryEntry> _history = new();
    private readonly ConcurrentQueue<PrintJob> _jobQueue = new();
    private Task? _processingTask;
    private bool _isRunning = false;
    private LocalPrintServer? _printServer;

    public event Action<PrintJob>? PrintJobReceived;

    public bool IsRunning => _isRunning;

    public IReadOnlyList<PrinterInfo> AvailablePrinters
    {
        get
        {
            var printers = new List<PrinterInfo>();
            try
            {
                _printServer ??= new LocalPrintServer();
                var printQueues = _printServer.GetPrintQueues();

                foreach (var queue in printQueues)
                {
                    try
                    {
                        printers.Add(new PrinterInfo
                        {
                            Id = queue.Name,
                            Name = queue.Name,
                            IsDefault = queue.Name.Equals(_printServer.DefaultPrintQueue?.Name, StringComparison.OrdinalIgnoreCase),
                            Status = GetPrinterStatus(queue),
                            Location = queue.Location,
                            Comment = queue.Description,
                            SupportsColor = true, // Default to true
                            SupportsDuplex = true // Default to true
                        });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to get info for printer {Name}", queue.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enumerate printers");
            }
            return printers;
        }
    }

    public string? DefaultPrinter
    {
        get => _config.DefaultPrinter;
        set => _config.DefaultPrinter = value;
    }

    public WindowsPrintService(
        ILogger<WindowsPrintService> logger,
        IOptions<RemotePrintConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        bool shouldStart;
        lock (_lock)
        {
            if (_isRunning)
            {
                _logger.LogWarning("Print service already running");
                return true;
            }
            shouldStart = true;
        }

        if (shouldStart)
        {
            try
            {
                _logger.LogInformation("Starting Windows print service...");

                // Create output directory
                if (!Directory.Exists(_config.PdfOutputDirectory))
                {
                    Directory.CreateDirectory(_config.PdfOutputDirectory);
                }

                // Initialize print server
                _printServer = new LocalPrintServer();

                // Set default printer if not configured
                if (string.IsNullOrEmpty(_config.DefaultPrinter))
                {
                    _config.DefaultPrinter = _printServer.DefaultPrintQueue?.Name;
                }

                lock (_lock)
                {
                    _isRunning = true;
                }

                // Start job processing loop
                _processingTask = Task.Run(ProcessJobQueueAsync, _cts.Token);

                _logger.LogInformation("Windows print service started. Default printer: {Printer}", _config.DefaultPrinter ?? "none");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start print service");
                lock (_lock) { _isRunning = false; }
                return false;
            }
        }
        return true;
    }

    public async Task StopAsync()
    {
        bool shouldStop;
        lock (_lock)
        {
            shouldStop = _isRunning;
        }

        if (shouldStop)
        {
            _logger.LogInformation("Stopping Windows print service...");

            _cts.Cancel();

            if (_processingTask != null)
            {
                try
                {
                    await _processingTask.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException)
                {
                    _logger.LogWarning("Print job processing task did not stop gracefully");
                }
            }

            lock (_lock)
            {
                _printServer?.Dispose();
                _printServer = null;
                _isRunning = false;
            }

            _logger.LogInformation("Windows print service stopped");
        }
    }

    public async Task<bool> PrintAsync(PrintJob job, CancellationToken cancellationToken = default)
    {
        if (!_isRunning)
        {
            _logger.LogError("Print service not running");
            return false;
        }

        try
        {
            _logger.LogInformation("Processing print job {JobId}: {DocumentName}", job.Id, job.DocumentName);

            var historyEntry = new PrintJobHistoryEntry
            {
                JobId = job.Id,
                DocumentName = job.DocumentName,
                UserName = job.UserName,
                PrinterName = _config.DefaultPrinter ?? "unknown",
                Copies = job.Copies,
                DataSize = job.Data.Length,
                Status = CorePrintJobStatus.Processing,
                SubmittedAt = job.CreatedAt,
                RemotePeerId = job.RemotePeerId
            };

            _history.TryAdd(job.Id, historyEntry);

            bool success = false;

            // Save as PDF if enabled
            if (_config.AutoSaveAsPdf)
            {
                var pdfPath = await SaveAsPdfAsync(job, null, cancellationToken);
                if (!string.IsNullOrEmpty(pdfPath))
                {
                    historyEntry.OutputFilePath = pdfPath;
                    historyEntry.Status = CorePrintJobStatus.SavedAsPdf;
                    success = true;
                }
            }

            // Print to physical printer if configured
            if (!string.IsNullOrEmpty(_config.DefaultPrinter))
            {
                success = await PrintToPrinterAsync(job, _config.DefaultPrinter, cancellationToken);
                if (success)
                {
                    historyEntry.Status = CorePrintJobStatus.Completed;
                }
            }

            if (!success)
            {
                historyEntry.Status = CorePrintJobStatus.Failed;
                historyEntry.ErrorMessage = "No output method configured";
            }

            historyEntry.CompletedAt = DateTime.UtcNow;
            _history.TryUpdate(job.Id, historyEntry, historyEntry);

            // Trim history
            TrimHistory();

            PrintJobReceived?.Invoke(job);

            _logger.LogInformation("Print job {JobId} completed: {Status}", job.Id, historyEntry.Status);
            return success;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process print job {JobId}", job.Id);

            if (_history.TryGetValue(job.Id, out var entry))
            {
                entry.Status = CorePrintJobStatus.Failed;
                entry.ErrorMessage = ex.Message;
                entry.CompletedAt = DateTime.UtcNow;
            }

            return false;
        }
    }

    public async Task<string?> SaveAsPdfAsync(PrintJob job, string? filePath = null, CancellationToken cancellationToken = default)
    {
        try
        {
            filePath ??= Path.Combine(
                _config.PdfOutputDirectory,
                $"{SanitizeFileName(job.DocumentName)}_{job.Id}.pdf");

            // Ensure directory exists
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // Convert print job data to PDF based on format
            byte[] pdfData = job.Format switch
            {
                PrintDataFormat.Pdf => job.Data,
                PrintDataFormat.Xps => ConvertXpsToPdf(job.Data),
                PrintDataFormat.Emf => ConvertEmfToPdf(job.Data),
                PrintDataFormat.Raw => ConvertRawToPdf(job.Data),
                PrintDataFormat.Text => ConvertTextToPdf(job.Data),
                _ => ConvertRawToPdf(job.Data)
            };

            if (pdfData == null || pdfData.Length == 0)
            {
                _logger.LogWarning("Failed to convert print job {JobId} to PDF", job.Id);
                return null;
            }

            await File.WriteAllBytesAsync(filePath, pdfData, cancellationToken);

            _logger.LogInformation("Saved print job {JobId} as PDF: {Path}", job.Id, filePath);
            return filePath;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save print job {JobId} as PDF", job.Id);
            return null;
        }
    }

    private async Task<bool> PrintToPrinterAsync(PrintJob job, string printerName, CancellationToken cancellationToken)
    {
        try
        {
            if (_printServer == null) return false;

            var printQueue = _printServer.GetPrintQueue(printerName);
            if (printQueue == null)
            {
                _logger.LogError("Printer not found: {PrinterName}", printerName);
                return false;
            }

            // For now, we save as XPS and use PrintQueue to print
            var xpsData = job.Format == PrintDataFormat.Xps ? job.Data : ConvertToXps(job.Data, job.Format);

            if (xpsData == null || xpsData.Length == 0)
            {
                _logger.LogWarning("Failed to convert job {JobId} to XPS for printing", job.Id);
                return false;
            }

            // Write to temp file and use PrintQueue.AddJob
            var tempPath = Path.Combine(Path.GetTempPath(), $"uzek_print_{job.Id}.xps");
            await File.WriteAllBytesAsync(tempPath, xpsData, cancellationToken);

            try
            {
                // Use PrintQueue to submit the job
                var jobIdentifier = printQueue.AddJob(job.DocumentName, tempPath, false);
                _logger.LogInformation("Submitted print job {JobId} to printer {PrinterName} (spooler ID: {SpoolerId})", job.Id, printerName, jobIdentifier);
                return true;
            }
            finally
            {
                // Clean up temp file after a delay
                _ = Task.Run(async () =>
                {
                    await Task.Delay(5000);
                    try { File.Delete(tempPath); } catch { }
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to print job {JobId} to printer {PrinterName}", job.Id, printerName);
            return false;
        }
    }

    private byte[]? ConvertXpsToPdf(byte[] xpsData)
    {
        // TODO: Implement XPS to PDF conversion using Windows.Data.Pdf or third-party library
        // For now, return null to indicate conversion not implemented
        _logger.LogWarning("XPS to PDF conversion not implemented");
        return null;
    }

    private byte[]? ConvertEmfToPdf(byte[] emfData)
    {
        // TODO: Implement EMF to PDF conversion
        _logger.LogWarning("EMF to PDF conversion not implemented");
        return null;
    }

    private byte[]? ConvertRawToPdf(byte[] rawData)
    {
        // TODO: Implement raw to PDF conversion
        _logger.LogWarning("Raw to PDF conversion not implemented");
        return null;
    }

    private byte[]? ConvertTextToPdf(byte[] textData)
    {
        // TODO: Implement text to PDF conversion
        _logger.LogWarning("Text to PDF conversion not implemented");
        return null;
    }

    private byte[]? ConvertToXps(byte[] data, PrintDataFormat format)
    {
        // TODO: Implement conversion to XPS
        if (format == PrintDataFormat.Xps) return data;
        _logger.LogWarning("Conversion to XPS from {Format} not implemented", format);
        return null;
    }

    private PrinterStatus GetPrinterStatus(PrintQueue queue)
    {
        try
        {
            var status = queue.QueueStatus;
            if (status.HasFlag(PrintQueueStatus.Printing)) return PrinterStatus.Printing;
            if (status.HasFlag(PrintQueueStatus.Paused)) return PrinterStatus.Paused;
            if (status.HasFlag(PrintQueueStatus.Error)) return PrinterStatus.Error;
            if (status.HasFlag(PrintQueueStatus.Offline)) return PrinterStatus.Offline;
            if (status.HasFlag(PrintQueueStatus.Busy)) return PrinterStatus.Busy;
            return PrinterStatus.Ready;
        }
        catch
        {
            return PrinterStatus.Error;
        }
    }

    private async Task ProcessJobQueueAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                if (_jobQueue.TryDequeue(out var job))
                {
                    await PrintAsync(job, _cts.Token);
                }
                else
                {
                    await Task.Delay(100, _cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in print job processing loop");
                await Task.Delay(1000, _cts.Token);
            }
        }
    }

    public void QueuePrintJob(PrintJob job)
    {
        _jobQueue.Enqueue(job);
    }

    public PrintStatistics GetStatistics()
    {
        var entries = _history.Values.ToList();
        return new PrintStatistics
        {
            TotalJobs = entries.Count,
            CompletedJobs = entries.Count(e => e.Status == CorePrintJobStatus.Completed),
            FailedJobs = entries.Count(e => e.Status == CorePrintJobStatus.Failed),
            TotalPages = entries.Sum(e => e.Pages),
            TotalBytes = entries.Sum(e => e.DataSize),
            AverageProcessingTimeMs = entries.Where(e => e.CompletedAt.HasValue)
                .DefaultIfEmpty()
                .Average(e => e?.CompletedAt.HasValue == true ? (e.CompletedAt.Value - e.SubmittedAt).TotalMilliseconds : 0)
        };
    }

    public IReadOnlyList<PrintJobHistoryEntry> GetHistory(int maxEntries = 100)
    {
        return _history.Values
            .OrderByDescending(e => e.SubmittedAt)
            .Take(maxEntries)
            .ToList();
    }

    public void TrimHistory()
    {
        if (_history.Count <= _config.MaxHistoryEntries)
            return;

        var toRemove = _history.Values
            .OrderBy(e => e.SubmittedAt)
            .Take(_history.Count - _config.MaxHistoryEntries)
            .Select(e => e.JobId)
            .ToList();

        foreach (var id in toRemove)
        {
            _history.TryRemove(id, out _);
        }

        // Also remove old entries based on retention
        var cutoff = DateTime.UtcNow.AddDays(-_config.HistoryRetentionDays);
        var oldEntries = _history.Values
            .Where(e => e.SubmittedAt < cutoff)
            .Select(e => e.JobId)
            .ToList();

        foreach (var id in oldEntries)
        {
            _history.TryRemove(id, out _);
        }
    }

    private static string SanitizeFileName(string fileName)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(c, '_');
        }
        return fileName;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _processingTask?.Wait(TimeSpan.FromSeconds(5));
        _printServer?.Dispose();
        _cts.Dispose();
    }
}