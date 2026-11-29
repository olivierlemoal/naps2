using System.Threading;
using NAPS2.Ocr;

namespace NAPS2.Scan;

/// <summary>
/// Scan configuration that is separate from the user profile.
/// This lets scans behave a bit differently in the Batch Scan window, NAPS2.Console, etc.
/// </summary>
public class ScanParams
{
    public bool DetectPatchT { get; set; }

    public bool Modal { get; set; } = true;

    public bool NoUI { get; set; }

    public bool NoAutoSave { get; set; }

    public int? ThumbnailSize { get; set; }

    /// <summary>
    /// Disables post-processing that changes the image geometry or content (deskew, crop, rotation, correction, blank
    /// page exclusion, scaling), so the image maps directly to the scanned area.
    /// </summary>
    public bool SkipPostProcessing { get; set; }

    /// <summary>
    /// Scans this area of the flatbed instead of the profile's page size.
    /// </summary>
    public ScanArea? Area { get; set; }

    /// <summary>
    /// Overrides the profile's resolution.
    /// </summary>
    public int? Dpi { get; set; }

    public OcrParams? OcrParams { get; set; }

    public CancellationToken OcrCancelToken { get; set; }
}

/// <summary>
/// A rectangle of the scanner's flatbed, in millimetres from its top-left corner.
/// </summary>
public record ScanArea(decimal X, decimal Y, decimal Width, decimal Height);