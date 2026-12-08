using System.Windows;
using System.Windows.Interop;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Platform.Display;

namespace Grably.App.Views;

/// <summary>
/// Opens app windows centred on the monitor the user is working on, sized for that monitor's work area and scale.
/// WPF's CenterScreen sizes a window for the main monitor and then lets Windows rescale it when it lands on a monitor
/// with another scale, which could leave the title bar and close button off the screen.
/// </summary>
internal static class WindowPlacement
{
    /// <summary>
    /// Call before Show. The window opens centred on <paramref name="monitor"/> (default: the one with the pointer),
    /// at the size <paramref name="wanted"/> gives for that monitor's scale (default: its Width and Height), but no
    /// larger than <see cref="WindowFit.MaxShare"/> of the work area.
    /// </summary>
    public static PixelRect CenterOnMonitor(Window window, Func<double, Size>? wanted = null, MonitorInfo? monitor = null)
    {
        monitor ??= Active();
        var scale = monitor.Dpi / 96.0;
        var size = wanted?.Invoke(scale) ?? new Size(window.Width, window.Height);
        var bounds = WindowFit.Centered(monitor.WorkArea, scale, size.Width, size.Height, window.MinWidth, window.MinHeight);

        // A minimum the work area cannot hold gives way, or WPF would grow the window past the screen again.
        window.MinWidth = Math.Min(window.MinWidth, bounds.Width / scale);
        window.MinHeight = Math.Min(window.MinHeight, bounds.Height / scale);
        window.Width = bounds.Width / scale;
        window.Height = bounds.Height / scale;
        window.WindowStartupLocation = WindowStartupLocation.Manual;

        void Place() => ScreenPointer.Place(new WindowInteropHelper(window).Handle, bounds);
        var opening = true;
        window.SourceInitialized += (_, _) => Place();

        // Moving onto a monitor with another scale makes Windows resize the window by the ratio of the two scales:
        // put it back to the size meant for this monitor. Later moves by the user are left alone.
        window.DpiChanged += (_, _) =>
        {
            if (opening)
            {
                window.Dispatcher.BeginInvoke(Place);
            }
        };
        window.ContentRendered += (_, _) => window.Dispatcher.BeginInvoke(() => opening = false, System.Windows.Threading.DispatcherPriority.ContextIdle);
        return bounds;
    }

    /// <summary>The monitor with the pointer, where the user just captured or recorded; else the main one.</summary>
    private static MonitorInfo Active()
    {
        var monitors = MonitorService.GetMonitors();
        var pointer = ScreenPointer.Position();
        return monitors.FirstOrDefault(m => m.Bounds.Contains(pointer)) ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }
}
