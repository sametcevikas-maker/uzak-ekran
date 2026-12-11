using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform print service abstraction.
/// Implementations: Windows (Virtual Printer), Linux (CUPS), macOS (CUPS).
/// </summary>
public interface IPrintService : IDisposable
{
    /// <summary>
    /// Event raised when a print job is received.
    /// </summary>
    event Action<PrintJob>? PrintJobReceived;

    /// <summary>
    /// Gets whether the print service is running.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Gets the list of available local printers.
    /// </summary>
    IReadOnlyList<PrinterInfo> AvailablePrinters { get; }

    /// <summary>
    /// Gets or sets the default printer to use for remote print jobs.
    /// </summary>
    string? DefaultPrinter { get; set; }

    /// <summary>
    /// Starts the print service (installs virtual printer if needed).
    /// </summary>
    Task<bool> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the print service.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Submits a print job to the local printer.
    /// </summary>
    Task<bool> PrintAsync(PrintJob job, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a print job as PDF to a file.
    /// </summary>
    Task<string?> SaveAsPdfAsync(PrintJob job, string? filePath = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets print service statistics.
    /// </summary>
    PrintStatistics GetStatistics();
}

/// <summary>
/// Information about a printer.
/// </summary>
public class PrinterInfo
{
    /// <summary>
    /// Unique printer identifier.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Printer display name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Whether this is the default printer.
    /// </summary>
    public bool IsDefault { get; set; }

    /// <summary>
    /// Printer status.
    /// </summary>
    public PrinterStatus Status { get; set; }

    /// <summary>
    /// Printer location.
    /// </summary>
    public string? Location { get; set; }

    /// <summary>
    /// Printer comment/description.
    /// </summary>
    public string? Comment { get; set; }

    /// <summary>
    /// Supported paper sizes.
    /// </summary>
    public List<PaperSize> SupportedPaperSizes { get; set; } = new();

    /// <summary>
    /// Supported orientations.
    /// </summary>
    public List<PageOrientation> SupportedOrientations { get; set; } = new();

    /// <summary>
    /// Whether printer supports color.
    /// </summary>
    public bool SupportsColor { get; set; } = true;

    /// <summary>
    /// Whether printer supports duplex.
    /// </summary>
    public bool SupportsDuplex { get; set; }
}

/// <summary>
/// Printer status.
/// </summary>
public enum PrinterStatus
{
    /// <summary>
    /// Printer is ready.
    /// </summary>
    Ready = 0,

    /// <summary>
    /// Printer is printing.
    /// </summary>
    Printing = 1,

    /// <summary>
    /// Printer is paused.
    /// </summary>
    Paused = 2,

    /// <summary>
    /// Printer has an error.
    /// </summary>
    Error = 3,

    /// <summary>
    /// Printer is offline.
    /// </summary>
    Offline = 4,

    /// <summary>
    /// Printer is busy.
    /// </summary>
    Busy = 5
}

/// <summary>
/// Paper size.
/// </summary>
public class PaperSize
{
    /// <summary>
    /// Paper size name (e.g., "A4", "Letter").
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Width in hundredths of millimeters.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Height in hundredths of millimeters.
    /// </summary>
    public int Height { get; set; }
}

/// <summary>
/// Page orientation.
/// </summary>
public enum PageOrientation
{
    /// <summary>
    /// Portrait orientation.
    /// </summary>
    Portrait = 0,

    /// <summary>
    /// Landscape orientation.
    /// </summary>
    Landscape = 1,

    /// <summary>
    /// Reverse portrait.
    /// </summary>
    ReversePortrait = 2,

    /// <summary>
    /// Reverse landscape.
    /// </summary>
    ReverseLandscape = 3
}

/// <summary>
/// Print job representation.
/// </summary>
public class PrintJob
{
    /// <summary>
    /// Unique job identifier.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Document name.
    /// </summary>
    public string DocumentName { get; set; } = string.Empty;

    /// <summary>
    /// User who submitted the job.
    /// </summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>
    /// Print job data (EMF, XPS, PDF, or raw).
    /// </summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// Data format.
    /// </summary>
    public PrintDataFormat Format { get; set; }

    /// <summary>
    /// Number of copies.
    /// </summary>
    public int Copies { get; set; } = 1;

    /// <summary>
    /// Page range (e.g., "1-5,7,10-12").
    /// </summary>
    public string? PageRange { get; set; }

    /// <summary>
    /// Paper size.
    /// </summary>
    public string PaperSize { get; set; } = "A4";

    /// <summary>
    /// Page orientation.
    /// </summary>
    public PageOrientation Orientation { get; set; } = PageOrientation.Portrait;

    /// <summary>
    /// Color mode.
    /// </summary>
    public PrintColorMode ColorMode { get; set; } = PrintColorMode.Color;

    /// <summary>
    /// Duplex mode.
    /// </summary>
    public PrintDuplexMode Duplex { get; set; } = PrintDuplexMode.Simplex;

    /// <summary>
    /// Print quality (DPI).
    /// </summary>
    public int Quality { get; set; } = 600;

    /// <summary>
    /// Timestamp when job was created.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Remote peer ID that sent this job (for remote printing).
    /// </summary>
    public string? RemotePeerId { get; set; }
}

/// <summary>
/// Print data format.
/// </summary>
public enum PrintDataFormat
{
    /// <summary>
    /// Enhanced Metafile Format (Windows).
    /// </summary>
    Emf = 0,

    /// <summary>
    /// XML Paper Specification.
    /// </summary>
    Xps = 1,

    /// <summary>
    /// Portable Document Format.
    /// </summary>
    Pdf = 2,

    /// <summary>
    /// Raw printer data (PCL, PostScript, etc.).
    /// </summary>
    Raw = 3,

    /// <summary>
    /// Text data.
    /// </summary>
    Text = 4
}

/// <summary>
/// Print color mode.
/// </summary>
public enum PrintColorMode
{
    /// <summary>
    /// Monochrome/black and white.
    /// </summary>
    Monochrome = 0,

    /// <summary>
    /// Grayscale.
    /// </summary>
    Grayscale = 1,

    /// <summary>
    /// Full color.
    /// </summary>
    Color = 2
}

/// <summary>
/// Print duplex mode.
/// </summary>
public enum PrintDuplexMode
{
    /// <summary>
    /// Single-sided printing.
    /// </summary>
    Simplex = 0,

    /// <summary>
    /// Double-sided, flip on long edge.
    /// </summary>
    DuplexLongEdge = 1,

    /// <summary>
    /// Double-sided, flip on short edge.
    /// </summary>
    DuplexShortEdge = 2
}

/// <summary>
/// Print service statistics.
/// </summary>
public class PrintStatistics
{
    /// <summary>
    /// Total print jobs processed.
    /// </summary>
    public long TotalJobs { get; set; }

    /// <summary>
    /// Successfully completed jobs.
    /// </summary>
    public long CompletedJobs { get; set; }

    /// <summary>
    /// Failed jobs.
    /// </summary>
    public long FailedJobs { get; set; }

    /// <summary>
    /// Total pages printed.
    /// </summary>
    public long TotalPages { get; set; }

    /// <summary>
    /// Total bytes processed.
    /// </summary>
    public long TotalBytes { get; set; }

    /// <summary>
    /// Average processing time per job in milliseconds.
    /// </summary>
    public double AverageProcessingTimeMs { get; set; }
}