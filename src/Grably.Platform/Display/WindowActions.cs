using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Grably.Platform.Display;

public static class WindowActions
{
    /// <summary>Asks a window to close, exactly as Alt+F4 or its close button would (posts WM_CLOSE).</summary>
    public static bool RequestClose(nint hwnd) =>
        PInvoke.PostMessage(new HWND(hwnd), PInvoke.WM_CLOSE, default, default);

    /// <summary>The window in front (it has the keyboard).</summary>
    public static nint Foreground() => PInvoke.GetForegroundWindow();

    /// <summary>
    /// A window's visible frame in physical pixels (DWM's extended frame bounds, without the invisible resize border),
    /// with one cheap call; null if it is gone.
    /// </summary>
    public static unsafe Grably.Core.Geometry.PixelRect? FrameBounds(nint hwnd)
    {
        RECT r;
        return hwnd != 0 && PInvoke.DwmGetWindowAttribute(new HWND((void*)hwnd), Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Succeeded
            ? Grably.Core.Geometry.PixelRect.FromEdges(r.left, r.top, r.right, r.bottom)
            : null;
    }

    /// <summary>A window's rectangle on screen in physical pixels (GetWindowRect), or null if it is gone.</summary>
    public static unsafe Grably.Core.Geometry.PixelRect? Bounds(nint hwnd) =>
        PInvoke.GetWindowRect(new HWND((void*)hwnd), out var r) ? Grably.Core.Geometry.PixelRect.FromEdges(r.left, r.top, r.right, r.bottom) : null;

    /// <summary>
    /// Leaves the window out of every screen capture (it still shows on the monitor), so Grably's own status
    /// windows never end up in a screenshot or recording. Returns false on Windows versions without support.
    /// </summary>
    public static bool ExcludeFromCapture(nint hwnd) =>
        PInvoke.SetWindowDisplayAffinity(new HWND(hwnd), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE);

    /// <summary>
    /// Lets clicks pass through the window to whatever is under it (a locked pin), or makes it clickable again. The
    /// window must already be layered (WPF windows with AllowsTransparency are).
    /// </summary>
    public static void SetClickThrough(nint hwnd, bool clickThrough)
    {
        var handle = new HWND(hwnd);
        var style = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        style = clickThrough
            ? style | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_LAYERED
            : style & ~WINDOW_EX_STYLE.WS_EX_TRANSPARENT;
        _ = PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(uint)style);
    }

    /// <summary>
    /// The window never takes the focus, even when clicked, so the app the user is working in stays active (and
    /// Alt+F4 never reaches it).
    /// </summary>
    public static void SetNoActivate(nint hwnd)
    {
        var handle = new HWND(hwnd);
        var style = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        _ = PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(uint)(style | WINDOW_EX_STYLE.WS_EX_NOACTIVATE));
    }
}
