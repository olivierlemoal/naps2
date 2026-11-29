using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Widgets;
using NAPS2.Scan;
using NAPS2.Scan.Internal;

namespace NAPS2.EtoForms.Ui;

/// <summary>
/// Scans a low-resolution preview of the flatbed, lets the user select an area on it, then scans only that area with
/// the profile's settings. The form stays open so several areas can be scanned in a row.
/// </summary>
public class ScanAreaForm : EtoDialogBase
{
    private const int PREVIEW_DPI = 75;
    // The whole flatbed is requested for the preview; drivers clamp this to the actual scan area
    private const decimal MAX_AREA_MM = 1000;
    private const float MIN_SELECTION_MM = 2;
    private const int SELECTION_PEN_WIDTH = 2;

    private readonly IScanPerformer _scanPerformer;
    private readonly IProfileManager _profileManager;
    private readonly DesktopImagesController _desktopImagesController;
    private readonly ThumbnailController _thumbnailController;
    private readonly ColorScheme _colorScheme;
    private readonly ErrorOutput _errorOutput;

    private readonly ScrollZoomImageViewer _viewer = new();
    private readonly DropDownWidget<ScanProfile> _profile = new();
    private readonly ResolutionDropDownWidget _resolution;
    private readonly Label _size = new();
    private readonly Button _preview;
    private readonly Button _scan;
    private readonly Button _close;

    private IMemoryImage? _previewImage;
    private Bitmap? _previewBitmap;
    private float _mmPerPixel;
    private bool _busy;

    // Selection in millimetres from the top-left of the preview
    private RectangleF? _selection;
    private PointF _dragOrigin;
    private RectangleF? _dragStartSelection;
    private bool _dragging;

    public ScanAreaForm(Naps2Config config, IScanPerformer scanPerformer, IProfileManager profileManager,
        DesktopImagesController desktopImagesController, ThumbnailController thumbnailController,
        ColorScheme colorScheme, ErrorOutput errorOutput) : base(config)
    {
        Title = UiStrings.ScanAreaFormTitle;
        IconName = "transform_crop";
        Maximizable = true;

        _scanPerformer = scanPerformer;
        _profileManager = profileManager;
        _desktopImagesController = desktopImagesController;
        _thumbnailController = thumbnailController;
        _colorScheme = colorScheme;
        _errorOutput = errorOutput;

        _resolution = new ResolutionDropDownWidget(this);
        _resolution.SelectedItemChanged += (_, _) => UpdateState();
        _profile.Format = x => x.DisplayName;
        _profile.SelectedItemChanged += (_, _) => UpdateResolutions();
        _preview = C.Button(UiStrings.Preview, () => _ = Preview());
        _scan = C.Button(UiStrings.ScanSelection, () => _ = ScanSelection());
        _close = C.Button(UiStrings.Close, Close);

        _viewer.PanEnabled = false;
        _viewer.FitIsMinZoom = true;
        _viewer.ImagePadding = SELECTION_PEN_WIDTH;
        _viewer.PaintOverlay += PaintOverlay;
        _viewer.OverlayMouseDown += ViewerMouseDown;
        _viewer.OverlayMouseMove += ViewerMouseMove;
        _viewer.OverlayMouseUp += ViewerMouseUp;
    }

    protected override void BuildLayout()
    {
        FormStateController.AutoLayoutSize = false;
        FormStateController.DefaultClientSize = new Size(700, 800);

        _profile.Items = _profileManager.Profiles;
        _profile.SelectedItem = _profileManager.DefaultProfile ?? _profileManager.Profiles.FirstOrDefault();
        UpdateResolutions();
        DefaultButton = _scan;
        AbortButton = _close;
        UpdateState();

        LayoutController.Content = L.Column(
            L.Row(
                C.Label(UiStrings.ProfileLabel).AlignCenter(),
                _profile.AsControl().Scale(),
                C.Label(UiStrings.ResolutionLabel).AlignCenter(),
                _resolution.AsControl().Width(120)
            ),
            C.Label(UiStrings.ScanAreaHelp),
            _viewer.Scale(),
            L.Row(
                _size.Scale().AlignCenter(),
                _preview,
                _scan,
                _close
            )
        );
    }

    private void UpdateResolutions()
    {
        if (_profile.SelectedItem is not { } profile) return;
        var resolutions = profile.Caps?.Glass?.Resolutions;
        _resolution.VisiblePresets = resolutions is [_, ..]
            ? resolutions
            : EnumDropDownWidget<ScanDpi>.DefaultItems.Select(x => x.ToIntDpi());
        _resolution.SetDpi(profile.Resolution.Dpi);
    }

    private ScanParams BaseScanParams(ScanArea area) => new()
    {
        Area = area,
        Dpi = _resolution.SelectedItem?.Dpi is > 0 and var dpi ? dpi : null,
        NoAutoSave = Config.Get(c => c.DisableAutoSave),
        OcrParams = Config.OcrAfterScanningParams(),
        ThumbnailSize = _thumbnailController.RenderSize
    };

    private async Task Preview()
    {
        var profile = _profile.SelectedItem;
        if (profile == null || _busy || !CheckDriver(profile)) return;

        SetBusy(true);
        try
        {
            var scanParams = new ScanParams
            {
                Area = new ScanArea(0, 0, MAX_AREA_MM, MAX_AREA_MM),
                Dpi = PREVIEW_DPI,
                NoAutoSave = true,
                SkipPostProcessing = true
            };
            IMemoryImage? rendered = null;
            await foreach (var image in _scanPerformer.PerformScan(profile, scanParams, NativeHandle))
            {
                using (image)
                {
                    rendered ??= image.Render();
                }
            }
            if (rendered == null) return;

            var dpi = rendered.HorizontalResolution > 0 ? rendered.HorizontalResolution : PREVIEW_DPI;
            _mmPerPixel = 25.4f / dpi;
            SetPreviewImage(rendered);
            if (_selection is { } sel && !PreviewBoundsMm.Contains(sel))
            {
                _selection = null;
            }
        }
        catch (Exception ex)
        {
            Log.ErrorException(ex.Message, ex);
            _errorOutput.DisplayError(ex.Message, ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ScanSelection()
    {
        var profile = _profile.SelectedItem;
        if (profile == null || _busy || _selection is not { } sel) return;

        SetBusy(true);
        try
        {
            var area = new ScanArea(
                Math.Round((decimal) sel.X, 1),
                Math.Round((decimal) sel.Y, 1),
                Math.Round((decimal) sel.Width, 1),
                Math.Round((decimal) sel.Height, 1));
            var imageCallback = _desktopImagesController.ReceiveScannedImage();
            await foreach (var image in _scanPerformer.PerformScan(profile, BaseScanParams(area), NativeHandle))
            {
                imageCallback(image);
            }
        }
        catch (Exception ex)
        {
            Log.ErrorException(ex.Message, ex);
            _errorOutput.DisplayError(ex.Message, ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool CheckDriver(ScanProfile profile)
    {
        var driver = ScanPerformer.ParseDriver(profile.DriverName);
        if (driver == Driver.Default)
        {
            driver = ScanOptionsValidator.SystemDefaultDriver;
        }
        if (driver is Driver.Sane or Driver.Escl)
        {
            return true;
        }
        _errorOutput.DisplayError(string.Format(UiStrings.ScanAreaUnsupportedDriver, driver));
        return false;
    }

    private void SetPreviewImage(IMemoryImage image)
    {
        var oldBitmap = _previewBitmap;
        _previewImage?.Dispose();
        _previewImage = image;
        _previewBitmap = image.ToEtoImage();
        _viewer.SetImage(_previewBitmap);
        oldBitmap?.Dispose();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateState();
    }

    private void UpdateState()
    {
        _profile.Enabled = !_busy;
        _preview.Enabled = !_busy;
        _scan.Enabled = !_busy && _selection != null;
        var dpi = _resolution.SelectedItem?.Dpi ?? 0;
        _size.Text = _selection is { } sel
            ? string.Format(UiStrings.ScanAreaSize, Math.Round(sel.Width), Math.Round(sel.Height),
                Math.Round(sel.Width / 25.4 * dpi), Math.Round(sel.Height / 25.4 * dpi))
            : "";
        _viewer.Invalidate();
    }

    private RectangleF PreviewBoundsMm => _previewImage == null
        ? RectangleF.Empty
        : new RectangleF(0, 0, _previewImage.Width * _mmPerPixel, _previewImage.Height * _mmPerPixel);

    private PointF ViewToMm(PointF point)
    {
        var rect = _viewer.ImageRect;
        var bounds = PreviewBoundsMm;
        var x = ((point.X - rect.Left) / rect.Width * bounds.Width).Clamp(0, bounds.Width);
        var y = ((point.Y - rect.Top) / rect.Height * bounds.Height).Clamp(0, bounds.Height);
        return new PointF(x, y);
    }

    private RectangleF MmToView(RectangleF mm)
    {
        var rect = _viewer.ImageRect;
        var bounds = PreviewBoundsMm;
        var sx = rect.Width / bounds.Width;
        var sy = rect.Height / bounds.Height;
        return new RectangleF(rect.Left + mm.X * sx, rect.Top + mm.Y * sy, mm.Width * sx, mm.Height * sy);
    }

    private void ViewerMouseDown(object? sender, MouseEventArgs e)
    {
        if (_previewImage == null || _busy || e.Buttons != MouseButtons.Primary) return;
        _dragging = true;
        _dragOrigin = ViewToMm(e.Location);
        // Dragging inside the selection moves it, anywhere else starts a new one
        _dragStartSelection = _selection is { } sel && sel.Contains(_dragOrigin) ? sel : null;
    }

    private void ViewerMouseMove(object? sender, MouseEventArgs e)
    {
        if (_previewImage == null) return;
        var pos = ViewToMm(e.Location);
        _viewer.OverlayCursor = _dragStartSelection != null || _selection is { } sel && sel.Contains(pos)
            ? Cursors.Move
            : Cursors.Crosshair;
        if (!_dragging) return;

        var bounds = PreviewBoundsMm;
        if (_dragStartSelection is { } start)
        {
            var x = (start.X + pos.X - _dragOrigin.X).Clamp(0, bounds.Width - start.Width);
            var y = (start.Y + pos.Y - _dragOrigin.Y).Clamp(0, bounds.Height - start.Height);
            _selection = new RectangleF(x, y, start.Width, start.Height);
        }
        else
        {
            _selection = RectangleF.FromSides(
                Math.Min(_dragOrigin.X, pos.X), Math.Min(_dragOrigin.Y, pos.Y),
                Math.Max(_dragOrigin.X, pos.X), Math.Max(_dragOrigin.Y, pos.Y));
        }
        UpdateState();
    }

    private void ViewerMouseUp(object? sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _dragStartSelection = null;
        if (_selection is { } sel && (sel.Width < MIN_SELECTION_MM || sel.Height < MIN_SELECTION_MM))
        {
            _selection = null;
        }
        UpdateState();
    }

    private void PaintOverlay(object? sender, PaintEventArgs e)
    {
        if (_previewImage == null || _selection is not { } sel) return;
        var rect = _viewer.ImageRect;
        var view = MmToView(sel);

        using var fade = new GraphicsPath { FillMode = FillMode.Alternate };
        fade.AddRectangle(rect);
        fade.AddRectangle(view);
        e.Graphics.FillPath(new Color(0.3f, 0.3f, 0.3f, 0.5f), fade);
        e.Graphics.DrawRectangle(new Pen(_colorScheme.CropColor, SELECTION_PEN_WIDTH), view);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _viewer.SetImage(null);
        _previewBitmap?.Dispose();
        _previewImage?.Dispose();
    }
}
