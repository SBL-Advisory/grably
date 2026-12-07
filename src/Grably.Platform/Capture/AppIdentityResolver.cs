using System.Diagnostics;
using System.Runtime.InteropServices;
using Grably.Core.Capture;
using Grably.Platform.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Shell;

namespace Grably.Platform.Capture;

/// <summary>
/// The app a window belongs to, as people know it.
/// </summary>
/// <param name="ProcessName">The process name ("chrome"); for a Store app, the app's own process, not its frame's.</param>
/// <param name="DisplayName">"Google Chrome", "Calculator"; the process name when nothing better is known.</param>
/// <param name="ExecutablePath">The app's executable, when it can be read (its icon comes from there).</param>
/// <param name="AppUserModelId">A packaged app's id (its name and logo come from there); null for other apps.</param>
public sealed record AppIdentity(string ProcessName, string DisplayName, string? ExecutablePath, string? AppUserModelId);

/// <summary>
/// Works out which app a captured window belongs to. Called once per capture, after the screen is taken, never for
/// every window on screen: reading an app's details takes a few milliseconds.
/// </summary>
public static class AppIdentityResolver
{
    /// <summary>The process that draws the frame of every Store (UWP) app window; the app itself is a child window.</summary>
    private const string FrameHost = "ApplicationFrameHost";

    /// <summary>
    /// The app of <paramref name="window"/>, or null when its process cannot be identified (or it is a Store app's
    /// frame with no app in it yet).
    /// </summary>
    public static AppIdentity? Resolve(WindowInfo window)
    {
        var processId = window.ProcessId;
        var processName = window.ProcessName;
        if (string.Equals(processName, FrameHost, StringComparison.OrdinalIgnoreCase))
        {
            // An empty frame (the app still starting, or suspended) has no app to name: it must not become an app,
            // or unrelated Store apps would share its name and icon.
            if (HostedProcess(window.Handle, processId) is not { } hosted || ProcessNameOf(hosted) is not { } hostedName)
            {
                return null;
            }

            processId = hosted;
            processName = hostedName;
        }

        if (string.IsNullOrEmpty(processName))
        {
            return null; // exited, or a process Windows would not name
        }

        var path = ExecutableInfo.PathOfProcess(processId);
        var appId = PackagedAppId(processId);
        var name = (appId is null ? null : PackagedName(appId)) ?? (path is null ? null : FileDescription(path));
        return new AppIdentity(processName, string.IsNullOrWhiteSpace(name) ? processName : name.Trim(), path, appId);
    }

    /// <summary>
    /// Calls <paramref name="use"/> with the executable's 32x32 icon (an HICON, destroyed afterwards), or returns
    /// default when it has none.
    /// </summary>
    public static unsafe T? WithExecutableIcon<T>(string path, Func<nint, T> use)
    {
        var info = default(SHFILEINFOW);
        nuint found;
        fixed (char* file = path)
        {
            found = PInvoke.SHGetFileInfo(
                file, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, &info, (uint)sizeof(SHFILEINFOW), SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_LARGEICON);
        }

        if (found == 0 || info.hIcon.IsNull)
        {
            return default;
        }

        try
        {
            return use((nint)info.hIcon.Value);
        }
        finally
        {
            PInvoke.DestroyIcon(info.hIcon);
        }
    }

    /// <summary>A packaged app's logo as image bytes (PNG), about <paramref name="size"/> pixels square, or null.</summary>
    public static async Task<byte[]?> PackagedLogoAsync(string appUserModelId, int size)
    {
        try
        {
            var app = global::Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appUserModelId);
            var logo = app.DisplayInfo.GetLogo(new global::Windows.Foundation.Size(size, size));
            using var stream = await logo.OpenReadAsync().AsTask().ConfigureAwait(false);
            using var read = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream);
            using var bytes = new MemoryStream();
            await read.CopyToAsync(bytes).ConfigureAwait(false);
            return bytes.Length > 0 ? bytes.ToArray() : null;
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or IOException or UnauthorizedAccessException)
        {
            return null; // not installed for this user any more, or no logo
        }
    }

    /// <summary>The process of the Store app inside a frame window: its child window owned by another process.</summary>
    private static unsafe int? HostedProcess(nint frame, int frameProcess)
    {
        int? hosted = null;
        PInvoke.EnumChildWindows(new HWND((void*)frame), (child, lParam) =>
        {
            uint processId;
            _ = PInvoke.GetWindowThreadProcessId(child, &processId);
            if (processId != 0 && processId != (uint)frameProcess)
            {
                hosted = (int)processId;
                return false;
            }

            return true;
        }, default);
        return hosted;
    }

    private static string? ProcessNameOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The app's AppUserModelID when the process belongs to a package (a Store or MSIX app), else null.</summary>
    private static unsafe string? PackagedAppId(int processId)
    {
        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (process.IsInvalid)
        {
            return null;
        }

        var buffer = new char[256]; // APPLICATION_USER_MODEL_ID_MAX_LENGTH is 130
        var length = (uint)buffer.Length;
        return PInvoke.GetApplicationUserModelId(process, ref length, buffer.AsSpan()) == WIN32_ERROR.ERROR_SUCCESS && length > 1
            ? new string(buffer, 0, (int)length - 1) // the length counts the terminating null
            : null;
    }

    private static string? PackagedName(string appUserModelId)
    {
        try
        {
            return global::Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appUserModelId).DisplayInfo.DisplayName;
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The "File description" of the executable's version resource: what Task Manager calls the app.</summary>
    private static string? FileDescription(string path)
    {
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrWhiteSpace(version.FileDescription) ? version.FileDescription
                : !string.IsNullOrWhiteSpace(version.ProductName) ? version.ProductName
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
