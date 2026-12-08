using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media.Imaging;
using Grably.App.Capture;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core.Sharing;
using Microsoft.Extensions.Logging;

namespace Grably.App.Sharing;

/// <summary>
/// "Share link": uploads with the user's own uploader, copies the link and keeps it on the library item. Links,
/// addresses and headers are never logged; failures are shown to the user with the reason.
/// </summary>
public sealed class ShareService(UploaderStore store, LibraryService library, UserNotifications notifications, ILogger<ShareService> logger)
{
    // No redirects: custom headers (API keys) would follow one to another host. Long timeout: recordings are large.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(30) };

    private CancellationTokenSource? _batch;

    /// <summary>Uploads started or finished (the tray offers to stop a batch while one runs).</summary>
    public event EventHandler? Changed;

    /// <summary>An uploader is set up in Settings > Sharing.</summary>
    public bool IsSetUp => store.HasUploader;

    /// <summary>Several files are being uploaded one after another.</summary>
    public bool IsUploadingBatch => _batch is not null;

    /// <summary>Uploads a saved file, copies its link and keeps it on the library item. Returns the link or null.</summary>
    public async Task<string?> ShareFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (Uploader() is not { } uploader)
        {
            return null;
        }

        try
        {
            await using var file = OpenShared(path);
            var result = await uploader.UploadAsync(file, Path.GetFileName(path), ContentType(path), cancellationToken);
            library.SetShareUrl(path, result.Url);
            CopyLink(result.Url, "Link copied");
            return result.Url;
        }
        catch (UploadException ex)
        {
            notifications.Show(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read the file to upload");
            notifications.Show("The file could not be read for the upload.");
        }

        return null;
    }

    /// <summary>Uploads an image that is not saved yet (the editor's picture), as PNG.</summary>
    public async Task<string?> ShareImageAsync(BitmapSource image, string name)
    {
        if (Uploader() is not { } uploader)
        {
            return null;
        }

        try
        {
            using var png = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(png);
            png.Position = 0;
            var result = await uploader.UploadAsync(png, Path.ChangeExtension(name, ".png"), "image/png");
            CopyLink(result.Url, "Link copied");
            return result.Url;
        }
        catch (UploadException ex)
        {
            notifications.Show(ex.Message);
            return null;
        }
    }

    /// <summary>Uploads several files one after another; their links are copied together, one per line.</summary>
    public async Task ShareFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1)
        {
            await ShareFileAsync(paths[0]);
            return;
        }

        if (_batch is not null)
        {
            notifications.Show("Grably is already uploading. Stop it from the tray menu first.");
            return;
        }

        if (Uploader() is not { } uploader)
        {
            return;
        }

        using var batch = new CancellationTokenSource();
        _batch = batch;
        Changed?.Invoke(this, EventArgs.Empty);
        var links = new List<string>();
        try
        {
            notifications.Show($"Uploading {paths.Count} files. Stop from the tray menu.");
            foreach (var path in paths)
            {
                batch.Token.ThrowIfCancellationRequested();
                if (await UploadOneAsync(uploader, path, batch.Token) is { } link)
                {
                    links.Add(link);
                }
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Uploads stopped after {Count} of {Total}", links.Count, paths.Count);
        }
        finally
        {
            _batch = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        if (links.Count > 0)
        {
            CopyLink(string.Join(Environment.NewLine, links), $"{links.Count} of {paths.Count} links copied");
        }
        else
        {
            notifications.Show("No file was uploaded.");
        }
    }

    public void StopBatch() => _batch?.Cancel();

    /// <summary>Uploads a small test picture with <paramref name="config"/> (not saved yet) and returns its link.</summary>
    /// <exception cref="UploadException">The test failed; the message says why.</exception>
    public static async Task<string> TestAsync(UploaderConfig config, ILogger logger)
    {
        var bitmap = BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null,
            new byte[] { 0x20, 0x81, 0xF3, 0, 0x8A, 0x3E, 0x24, 0, 0x8A, 0x3E, 0x24, 0, 0x20, 0x81, 0xF3, 0 }, 8);
        using var png = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(png);
        png.Position = 0;
        var result = await new CustomUploader(Http, config, logger).UploadAsync(png, "grably-test.png", "image/png");
        return result.Url;
    }

    private async Task<string?> UploadOneAsync(CustomUploader uploader, string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = OpenShared(path);
            var result = await uploader.UploadAsync(file, Path.GetFileName(path), ContentType(path), cancellationToken);
            library.SetShareUrl(path, result.Url);
            return result.Url;
        }
        catch (UploadException ex)
        {
            notifications.Show($"{Path.GetFileName(path)}: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read a file to upload");
            notifications.Show($"{Path.GetFileName(path)} could not be read for the upload.");
        }

        return null;
    }

    /// <summary>Lets the editor save over the file, and the library rename or delete it, while it uploads.</summary>
    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private CustomUploader? Uploader()
    {
        if (store.Load() is not { } config)
        {
            notifications.Show(store.HasUploader
                ? "The uploader could not be read. Set it up again in Settings > Sharing."
                : "To share links, set up your uploader in Settings > Sharing.");
            return null;
        }

        return new CustomUploader(Http, config, logger);
    }

    private void CopyLink(string text, string message)
    {
        try
        {
            Clipboard.SetText(text);
            notifications.Show(message);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            notifications.Show("The upload worked, but the clipboard is busy. Copy the link from the Library.");
        }
    }

    private static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".mp4" => "video/mp4",
        ".m4a" => "audio/mp4",
        _ => "application/octet-stream",
    };
}