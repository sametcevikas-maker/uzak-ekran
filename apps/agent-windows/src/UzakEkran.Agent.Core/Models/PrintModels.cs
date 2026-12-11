using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Remote print configuration.
/// </summary>
public class RemotePrintConfig
{
    /// <summary>
    /// Enable remote print service.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Virtual printer name to create.
    /// </summary>
    public string VirtualPrinterName { get; set; } = "UzakEkran Remote Printer";

    /// <summary>
    /// Default printer to use for incoming print jobs.
    /// </summary>
    public string? DefaultPrinter { get; set; }

    /// <summary>
    /// Automatically save incoming print jobs as PDF.
    /// </summary>
    public bool AutoSaveAsPdf { get; set; } = true;

    /// <summary>
    /// Directory to save PDF files.
    /// </summary>
    public string PdfOutputDirectory { get; set; } = @"C:\ProgramData\UzakEkran\PrintJobs";

    /// <summary>
    /// Maximum print job size in MB.
    /// </summary>
    public int MaxJobSizeMb { get; set; } = 100;

    /// <summary>
    /// Supported print data formats.
    /// </summary>
    public List<PrintDataFormat> SupportedFormats { get; set; } = new()
    {
        PrintDataFormat.Pdf,
        PrintDataFormat.Xps,
        PrintDataFormat.Emf,
        PrintDataFormat.Raw
    };

    /// <summary>
    /// Enable print job compression.
    /// </summary>
    public bool CompressJobs { get; set; } = true;

    /// <summary>
    /// Keep print job history.
    /// </summary>
    public bool KeepHistory { get; set; } = true;

    /// <summary>
    /// Maximum history entries.
    /// </summary>
    public int MaxHistoryEntries { get; set; } = 1000;

    /// <summary>
    /// History retention days.
    /// </summary>
    public int HistoryRetentionDays { get; set; } = 30;
}

/// <summary>
/// Print job history entry.
/// </summary>
public class PrintJobHistoryEntry
{
    /// <summary>
    /// Job ID.
    /// </summary>
    public string JobId { get; set; } = string.Empty;

    /// <summary>
    /// Document name.
    /// </summary>
    public string DocumentName { get; set; } = string.Empty;

    /// <summary>
    /// User name.
    /// </summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>
    /// Printer used.
    /// </summary>
    public string PrinterName { get; set; } = string.Empty;

    /// <summary>
    /// Number of pages.
    /// </summary>
    public int Pages { get; set; }

    /// <summary>
    /// Number of copies.
    /// </summary>
    public int Copies { get; set; }

    /// <summary>
    /// Data size in bytes.
    /// </summary>
    public long DataSize { get; set; }

    /// <summary>
    /// Job status.
    /// </summary>
    public PrintJobStatus Status { get; set; }

    /// <summary>
    /// Submission time.
    /// </summary>
    public DateTime SubmittedAt { get; set; }

    /// <summary>
    /// Completion time.
    /// </summary>
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Error message if failed.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Remote peer ID.
    /// </summary>
    public string? RemotePeerId { get; set; }

    /// <summary>
    /// Output file path (if saved as PDF).
    /// </summary>
    public string? OutputFilePath { get; set; }
}

/// <summary>
/// Print job status.
/// </summary>
public enum PrintJobStatus
{
    /// <summary>
    /// Job is queued.
    /// </summary>
    Queued = 0,

    /// <summary>
    /// Job is being processed.
    /// </summary>
    Processing = 1,

    /// <summary>
    /// Job completed successfully.
    /// </summary>
    Completed = 2,

    /// <summary>
    /// Job failed.
    /// </summary>
    Failed = 3,

    /// <summary>
    /// Job was cancelled.
    /// </summary>
    Cancelled = 4,

    /// <summary>
    /// Job saved as PDF.
    /// </summary>
    SavedAsPdf = 5
}

/// <summary>
/// Print message for WebRTC data channel.
/// </summary>
public class PrintMessage
{
    /// <summary>
    /// Message type.
    /// </summary>
    public PrintMessageType Type { get; set; }

    /// <summary>
    /// Print job data.
    /// </summary>
    public PrintJob? Job { get; set; }

    /// <summary>
    /// Job ID for status messages.
    /// </summary>
    public string? JobId { get; set; }

    /// <summary>
    /// Status for status messages.
    /// </summary>
    public PrintJobStatus? Status { get; set; }

    /// <summary>
    /// Error message for error messages.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Request ID for request/response correlation.
    /// </summary>
    public string RequestId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Timestamp.
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Print message types.
/// </summary>
public enum PrintMessageType : byte
{
    /// <summary>
    /// Print job submission.
    /// </summary>
    PrintJob = 0x01,

    /// <summary>
    /// Print job status update.
    /// </summary>
    JobStatus = 0x02,

    /// <summary>
    /// Print job cancel request.
    /// </summary>
    CancelJob = 0x03,

    /// <summary>
    /// Printer list request.
    /// </summary>
    GetPrinters = 0x04,

    /// <summary>
    /// Printer list response.
    /// </summary>
    PrinterList = 0x05,

    /// <summary>
    /// Print job history request.
    /// </summary>
    GetHistory = 0x06,

    /// <summary>
    /// Print job history response.
    /// </summary>
    History = 0x07,

    /// <summary>
    /// Error message.
    /// </summary>
    Error = 0xFF
}