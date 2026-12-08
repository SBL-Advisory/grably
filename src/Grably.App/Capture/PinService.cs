using System.Windows.Media.Imaging;
using Grably.App.Imaging;
using Grably.Core.Geometry;
using Grably.Platform.Display;
using Microsoft.Extensions.Logging;

namespace Grably.App.Capture;

/// <summary>Keeps the pinned images. Pins live until closed or until Grably quits; they are not restored.</summary>
public sealed class PinService(Editor.EditorService editors, ILogger<PinService> logger)
{
    private readonly List<PinWindow> _pins = [];

    /// <summary>A pin was opened, closed, locked or unlocked (the tray menu shows pin actions only when they apply).</summary>
    public event EventHandler? Changed;

    public int Count => _pins.Count;

    public bool AnyLocked => _pins.Any(p => p.IsLocked);

    /// <summary>Pins an image where it was captured (physical pixels of the virtual desktop).</summary>
    public PinWindow Pin(BitmapSource image, PixelRect area) => Open(image, area.Location, new PixelSize(image.PixelWidth, image.PixelHeight));

    /// <summary>Pins an image in the middle of the work area of the monitor under the pointer, shrunk to fit it.</summary>
    public PinWindow PinCentred(BitmapSource image)
    {
        var pointer = ScreenPointer.Position();
        var monitors = MonitorService.GetMonitors();
        var work = (monitors.FirstOrDefault(m => m.Bounds.Contains(pointer)) ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0]).WorkArea;
        var size = new PixelSize(image.PixelWidth, image.PixelHeight);
        var (area, zoom) = Core.Capture.CaptureAreas.FitCentred(size, work);
        var pin = Open(image, area.Location, size);
        if (zoom < 1)
        {
            pin.SetZoom(zoom);
        }

        return pin;
    }

    public PinWindow Pin(Core.Imaging.PixelBuffer image, PixelRect area) => Pin(image.ToBitmapSource(), area);

    public void CloseAll()
    {
        foreach (var pin in _pins.ToList())
        {
            pin.Close();
        }
    }

    public void UnlockAll()
    {
        foreach (var pin in _pins)
        {
            pin.SetLocked(false);
        }
    }

    private PinWindow Open(BitmapSource image, PixelPoint topLeft, PixelSize size)
    {
        var pin = new PinWindow(image, topLeft, size);
        pin.EditRequested += (_, bitmap) => editors.OpenImage(bitmap);
        pin.CloseAllRequested += (_, _) => CloseAll();
        pin.LockChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        pin.Closed += (_, _) =>
        {
            _pins.Remove(pin);
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _pins.Add(pin);
        pin.Show();
        logger.LogInformation("Pinned a {Width}x{Height} image ({Count} pin(s) open)", size.Width, size.Height, _pins.Count);
        Changed?.Invoke(this, EventArgs.Empty);
        return pin;
    }
}
