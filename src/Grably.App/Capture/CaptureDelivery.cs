using Grably.App.Editor;
using Grably.App.Imaging;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Capture;
using Grably.Core.Settings;
using Grably.Platform.Display;
using Microsoft.Extensions.Logging;

namespace Grably.App.Capture;

/// <summary>What happens to a finished screenshot: file, clipboard, library, then the editor or a preview.</summary>
public sealed class CaptureDelivery(
    SettingsStore settings, AppPaths paths, EditorService editors, LibraryService library, UserNotifications notifications,
    PinService pins, CaptureFileNames fileNames, Sharing.ShareService shares, ILogger<CaptureDelivery> logger)
{
    /// <summary>
    /// Saves (always first, so nothing is lost), then runs the after-capture actions in a fixed order: clipboard (image
    /// and path), library, pin, upload (in the background), then the editor, preview or notification. A failing action is reported and the rest
    /// still run. Returns the saved file's path.
    /// </summary>
    public string Deliver(CaptureResult capture)
    {
        var options = settings.Current.Screenshot;
        // With a frame chosen for new captures, the framed picture is the one saved, copied and pinned. A long
        // scrolling capture is left as it is (a frame would double its memory), and if framing fails the plain
        // picture is saved: a frame is never worth losing the screenshot.
        (Grably.Core.Annotations.AnnotationDocument Document, System.Windows.Media.Imaging.BitmapSource Framed, string ProjectPath)? framed = null;
        if (capture.Kind != CaptureKind.Scrolling)
        {
            try
            {
                framed = editors.FrameNewCapture(capture.Image);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "Could not frame the new screenshot; saving it without the frame");
            }
        }

        var bitmap = framed?.Framed ?? capture.Image.ToBitmapSource();

        // A framed picture is pinned so the screenshot itself stays where it was taken, the background around it.
        var pinArea = capture.Area;
        if (framed is { } f)
        {
            var output = f.Document.OutputArea;
            var view = f.Document.ViewArea;
            pinArea = new Core.Geometry.PixelRect(capture.Area.X - (view.X - output.X), capture.Area.Y - (view.Y - output.Y), output.Width, output.Height);
        }

        var folder = settings.Current.General.ScreenshotsFolder is { Length: > 0 } custom ? custom : paths.DefaultScreenshotsFolder;
        var context = new NameContext(
            capture.CapturedAt, capture.Source.AppName ?? capture.Source.ProcessName, CaptureNaming.KindWord(capture.Kind),
            bitmap.PixelWidth, bitmap.PixelHeight); // the size of the file saved
        var path = fileNames.NewPath(folder, options.FileNamePattern, context, ImageOutput.Extension(options.Format));
        ImageOutput.Save(bitmap, path, options.Format, options.JpegQuality);

        logger.LogInformation(
            "{Kind} capture {Width}x{Height} at {Area} from {Process} saved to {Path}",
            capture.Kind, capture.Image.Width, capture.Image.Height, capture.Area,
            string.IsNullOrEmpty(capture.Source.ProcessName) ? "(desktop)" : capture.Source.ProcessName, path);

        var copied = false;
        if (options.CopyToClipboard || options.CopyPath)
        {
            try
            {
                if (options.CopyToClipboard)
                {
                    ImageOutput.CopyToClipboard(bitmap, options.CopyPath ? path : null);
                }
                else
                {
                    System.Windows.Clipboard.SetText(path);
                }

                copied = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Usually another app (a clipboard manager, a remote desktop session) holding the clipboard. The file
                // is already saved, so this is never a failed screenshot.
                logger.LogWarning(ex, "Could not copy the screenshot to the clipboard");
            }
        }

        library.AddCapture(capture, path, bitmap);
        if (framed is { } kept)
        {
            editors.KeepFramedCapture(capture.Image, kept.Document, path, kept.ProjectPath, kept.Framed);
        }

        if (options.PinAfterCapture)
        {
            try
            {
                pins.Pin(bitmap, pinArea);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "Could not pin the screenshot");
                notifications.Show("The screenshot was saved, but it could not be pinned.");
            }
        }

        if (options.UploadAfterCapture)
        {
            _ = shares.ShareFileAsync(path); // reports its own result; the link replaces the image on the clipboard
        }

        switch (options.AfterCapture)
        {
            case AfterCaptureAction.OpenEditor:
                editors.OpenCapture(capture, path, framed?.Document, framed?.ProjectPath);
                if ((options.CopyToClipboard || options.CopyPath) && !copied)
                {
                    notifications.Show("The clipboard was busy, so the screenshot was not copied.");
                }

                break;

            case AfterCaptureAction.ShowPreview:
                var monitor = MonitorService.GetMonitors().FirstOrDefault(m => m.Bounds.Contains(capture.Area.Center))
                    ?? MonitorService.GetMonitors()[0];
                new CapturePreviewWindow(path, bitmap, monitor.WorkArea, () => editors.OpenCapture(capture, path, framed?.Document, framed?.ProjectPath), () => pins.Pin(bitmap, pinArea), () => _ = shares.ShareFileAsync(path)).Show();
                break;

            default:
                notifications.Show((options.CopyToClipboard || options.CopyPath) && !copied
                    ? $"Screenshot saved to {folder}, but the clipboard was busy so it was not copied."
                    : $"Screenshot {(copied ? "copied and " : string.Empty)}saved to {folder}");
                break;
        }

        return path;
    }
}
