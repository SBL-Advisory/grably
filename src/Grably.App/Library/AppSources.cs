using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Grably.Core;
using Grably.Core.Capture;
using Grably.Platform.Capture;
using Microsoft.Extensions.Logging;

namespace Grably.App.Library;

/// <summary>
/// Names the app a capture came from and keeps a small icon of each app for the Library. Icons are saved once per
/// app (one PNG under <see cref="AppPaths.AppIconsFolder"/>) the first time something is captured from it.
/// </summary>
public sealed class AppSources(AppPaths paths, ILogger<AppSources> logger)
{
    /// <summary>Icon size in pixels: enough for the sidebar and the list at 200% scaling.</summary>
    public const int IconSize = 32;

    private readonly ConcurrentDictionary<string, ImageSource?> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _saving = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the UI thread after a new app icon was saved.</summary>
    public event EventHandler? IconSaved;

    /// <summary>
    /// Where a capture of <paramref name="window"/> came from: its app as people know it (a Store app by its own
    /// name, not its frame's) and the window title. A screen or an area with no window has no app. Saves the app's
    /// icon if it is new.
    /// </summary>
    public CaptureSource Describe(WindowInfo? window)
    {
        if (window is null)
        {
            return new CaptureSource(null, null);
        }

        AppIdentity? identity;
        try
        {
            identity = AppIdentityResolver.Resolve(window);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not identify the app of {Process}", window.ProcessName);
            identity = null;
        }

        if (identity is null)
        {
            return new CaptureSource(window.Title, NullIfEmpty(window.ProcessName));
        }

        SaveIcon(identity);
        var name = string.Equals(identity.DisplayName, identity.ProcessName, StringComparison.OrdinalIgnoreCase) ? null : identity.DisplayName;
        return new CaptureSource(window.Title, identity.ProcessName, name);
    }

    /// <summary>The saved icon of <paramref name="app"/> (a process name), or null when there is none.</summary>
    public ImageSource? Icon(string? app)
    {
        if (string.IsNullOrEmpty(app))
        {
            return null;
        }

        if (_loaded.TryGetValue(app, out var loaded))
        {
            return loaded;
        }

        // Only icons found are kept: one being saved right now must show once it is there.
        var path = IconPath(app);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read now, so the file is not kept open
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return _loaded[app] = image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            logger.LogDebug(ex, "Could not read the icon of {App}", app);
            return null;
        }
    }

    /// <summary>Where the icon of <paramref name="app"/> is kept: the process name, made safe for a file name.</summary>
    public string IconPath(string app)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(app.ToLowerInvariant().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return Path.Combine(paths.AppIconsFolder, name + ".png");
    }

    private void SaveIcon(AppIdentity identity)
    {
        var path = IconPath(identity.ProcessName);
        if (File.Exists(path) || !_saving.TryAdd(identity.ProcessName, 0))
        {
            return;
        }

        // In the background, so a capture never waits for it (reading an icon can hang on a network drive). The
        // bitmaps made there are made, used and dropped on that thread.
        _ = Task.Run(() => SaveIconAsync(identity, path));
    }

    private async Task SaveIconAsync(AppIdentity identity, string path)
    {
        try
        {
            var png = identity.AppUserModelId is { } appId
                ? await AppIdentityResolver.PackagedLogoAsync(appId, IconSize).ConfigureAwait(false) is { } logo
                    ? Shrink(logo) // the nearest logo the package has can be 300 px
                    : null
                : identity.ExecutablePath is { } exe ? AppIdentityResolver.WithExecutableIcon(exe, EncodeIcon) : null;
            if (png is not null)
            {
                Write(identity.ProcessName, path, png);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not save the icon of {App}", identity.ProcessName);
        }
        finally
        {
            _saving.TryRemove(identity.ProcessName, out _);
        }
    }

    private static byte[] EncodeIcon(nint icon)
    {
        var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(IconSize, IconSize));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A picture as a PNG at most <see cref="IconSize"/> pixels wide.</summary>
    private static byte[] Shrink(byte[] picture)
    {
        using var input = new MemoryStream(picture);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        if (frame.PixelWidth <= IconSize)
        {
            return picture;
        }

        var scale = (double)IconSize / frame.PixelWidth;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(frame, new ScaleTransform(scale, scale))));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>Writes beside the final name and then moves into place, so a reader never sees half an icon.</summary>
    private void Write(string app, string path, byte[] png)
    {
        Directory.CreateDirectory(paths.AppIconsFolder);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, png);
        File.Move(temporary, path, overwrite: true);
        _loaded.TryRemove(app, out _);
        logger.LogInformation("Saved the icon of {App}", app);
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => IconSaved?.Invoke(this, EventArgs.Empty));
        }
        else
        {
            IconSaved?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;
}
