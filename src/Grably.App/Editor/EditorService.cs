using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Grably.App.Capture;
using Grably.App.Imaging;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Annotations;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;
using Grably.Core.Library;
using Grably.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grably.App.Editor;

/// <summary>Opens editor windows and does their saving, copying and exporting.</summary>
public sealed class EditorService(
    IServiceProvider services, SettingsStore settings, AppPaths paths, LibraryService library, UserNotifications notifications,
    ILogger<EditorService> logger)
{
    private readonly List<EditorWindow> _open = [];

    public IReadOnlyList<EditorWindow> OpenWindows => _open;

    /// <summary>Whether an open editor would write <paramref name="filePath"/> or <paramref name="projectPath"/> on Save.</summary>
    public bool IsEditing(string? filePath, string? projectPath) => _open.Any(w =>
        SamePath(w.Source.ImagePath, filePath) || SamePath(w.Source.ProjectPath, projectPath));

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>A fresh capture: its file is already saved; Save overwrites it with the annotated version.</summary>
    /// <param name="document">Its annotations and project when it was saved with a frame (new captures' frame).</param>
    public EditorWindow OpenCapture(CaptureResult capture, string imagePath, AnnotationDocument? document = null, string? projectPath = null) => Show(new EditorDocumentSource
    {
        Original = capture.Image,
        OriginalPng = EncodePng(capture.Image),
        Document = document is null ? AnnotationDocument.ForImage(capture.Image.Width, capture.Image.Height) : AnnotationJson.Deserialize(AnnotationJson.Serialize(document)), // each window its own copy
        ImagePath = imagePath,
        ProjectPath = projectPath ?? NewProjectPath(),
    });

    /// <summary>
    /// A new capture with the frame chosen for new captures: the framed image is what gets saved, and a project keeps
    /// it editable. Null when no frame is chosen.
    /// </summary>
    public (AnnotationDocument Document, BitmapSource Framed, string ProjectPath)? FrameNewCapture(PixelBuffer image)
    {
        if (settings.Current.Editor.NewCaptureFrame is not { } frame)
        {
            return null;
        }

        var document = AnnotationDocument.ForImage(image.Width, image.Height);
        document.Frame = frame.Normalized();
        return (document, AnnotationRenderer.Flatten(document, image), NewProjectPath());
    }

    /// <summary>Writes the project of a framed new capture (see <see cref="FrameNewCapture"/>) and links it to the library item.</summary>
    public void KeepFramedCapture(PixelBuffer image, AnnotationDocument document, string imagePath, string projectPath, BitmapSource framed)
    {
        try
        {
            ProjectFile.Save(projectPath, EncodePng(image), document, new ProjectInfo(imagePath, DateTime.UtcNow));
            library.RecordSave(imagePath, projectPath, framed);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The framed picture is saved; only re-editing the frame is lost.
            logger.LogWarning(ex, "Could not keep the project of a framed capture");
        }
    }

    /// <summary>Opens a .grably project (editable annotations) or any image file.</summary>
    public EditorWindow? OpenFile(string path)
    {
        try
        {
            if (string.Equals(Path.GetExtension(path), ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                var (png, document, info) = ProjectFile.Load(path);
                var trusted = IsTrustedImagePath(info?.ImagePath, path);
                return Show(new EditorDocumentSource
                {
                    Original = Decode(png),
                    OriginalPng = png,
                    Document = document,
                    ImagePath = trusted ? info!.ImagePath : null,
                    OpenedFrom = trusted ? null : info?.ImagePath, // only a name and folder to suggest, never written to
                    ProjectPath = path,
                });
            }

            // Someone else's image: annotate it, but never save over it without asking (first Save is a Save as).
            var bytes = File.ReadAllBytes(path);
            var image = Decode(bytes);
            var isPng = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);
            return Show(new EditorDocumentSource
            {
                Original = image,
                OriginalPng = isPng ? bytes : EncodePng(image),
                Document = AnnotationDocument.ForImage(image.Width, image.Height),
                ImagePath = null,
                OpenedFrom = path,
                ProjectPath = NewProjectPath(),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not open {Path}", path);
            notifications.Show($"Could not open {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Opens a library item: with its annotations when it has a project. Library files are Grably's own (captures
    /// and files saved from the editor), so Save writes back to the item's file.
    /// </summary>
    public EditorWindow? OpenLibraryItem(LibraryItem item)
    {
        try
        {
            var file = item.FilePath is { } f && File.Exists(f) ? f : null;
            if (item.ProjectPath is { } project && File.Exists(project))
            {
                var (png, document, info) = ProjectFile.Load(project);
                return Show(new EditorDocumentSource
                {
                    Original = Decode(png),
                    OriginalPng = png,
                    Document = document,
                    ImagePath = file,
                    OpenedFrom = file is null ? info?.ImagePath : null,
                    ProjectPath = project,
                });
            }

            if (file is null)
            {
                notifications.Show($"{item.Title} is no longer on disk.");
                return null;
            }

            var bytes = File.ReadAllBytes(file);
            var image = Decode(bytes);
            var isPng = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);
            return Show(new EditorDocumentSource
            {
                Original = image,
                OriginalPng = isPng ? bytes : EncodePng(image),
                Document = AnnotationDocument.ForImage(image.Width, image.Height),
                ImagePath = file,
                ProjectPath = NewProjectPath(),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not open library item {Id}", item.Id);
            notifications.Show($"Could not open {item.Title}: {ex.Message}");
            return null;
        }
    }

    /// <summary>An image from the clipboard becomes a new, unsaved document.</summary>
    public EditorWindow? OpenClipboardImage() => Clipboard.GetImage() is { } bitmap ? OpenImage(bitmap) : null;

    /// <summary>Any picture (a frame from the trim editor, the clipboard) as a new, unsaved document.</summary>
    /// <param name="capturedFrom">The app the picture shows (a frame of a recording of it), kept on its library item.</param>
    public EditorWindow OpenImage(BitmapSource bitmap, CaptureSource? capturedFrom = null) => Open(NewDocument(bitmap.ToPixelBuffer(), capturedFrom));

    /// <summary>
    /// A new, unsaved document for <paramref name="image"/>. Safe on any thread, so a large picture can be encoded off
    /// the UI thread and then shown with <see cref="Open(EditorDocumentSource)"/>.
    /// </summary>
    public EditorDocumentSource NewDocument(PixelBuffer image, CaptureSource? capturedFrom = null) => new()
    {
        Original = image,
        OriginalPng = EncodePng(image),
        Document = AnnotationDocument.ForImage(image.Width, image.Height),
        ImagePath = null,
        ProjectPath = NewProjectPath(),
        CapturedFrom = capturedFrom,
    };

    /// <summary>Shows a document made by <see cref="NewDocument"/>. Call on the UI thread.</summary>
    public EditorWindow Open(EditorDocumentSource source) => Show(source);

    /// <summary>Writes the flattened image over the document's file and keeps the project in sync.</summary>
    public bool Save(EditorDocumentSource source, AnnotationDocument document)
    {
        if (source.ImagePath is not { } imagePath)
        {
            return false;
        }

        try
        {
            var flattened = WriteImage(source, document, imagePath);
            ProjectFile.Save(source.ProjectPath, source.OriginalPng, document, new ProjectInfo(imagePath, DateTime.UtcNow));
            library.RecordSave(imagePath, source.ProjectPath, flattened);
            logger.LogInformation("Saved {Count} annotation(s) to {Image} and project {Project}", document.Items.Count, imagePath, source.ProjectPath);
            notifications.Show($"Saved {Path.GetFileName(imagePath)}");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Saving {Image} failed", imagePath);
            notifications.Show($"Could not save {Path.GetFileName(imagePath)}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Writes a copy elsewhere. An unsaved document (no file yet) adopts the new file as its own.</summary>
    public bool SaveAs(EditorDocumentSource source, AnnotationDocument document, string path)
    {
        try
        {
            var flattened = WriteImage(source, document, path);
            if (source.ImagePath is null)
            {
                source.ImagePath = path;
                ProjectFile.Save(source.ProjectPath, source.OriginalPng, document, new ProjectInfo(path, DateTime.UtcNow));
                library.RecordSave(path, source.ProjectPath, flattened, source.CapturedFrom);
            }

            logger.LogInformation("Saved a copy to {Path}", path);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Saving {Path} failed", path);
            notifications.Show($"Could not save {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Copies the text of the original image inside the crop (annotations are not read).</summary>
    public Task CopyTextAsync(EditorDocumentSource source, AnnotationDocument document) =>
        services.GetRequiredService<Text.TextCaptureService>().CopyTextAsync(TextSource(source.Original, document), "Editor text copy");

    /// <summary>What Copy text reads: the original screenshot within the crop, so text cropped away is never copied.</summary>
    public static PixelBuffer TextSource(PixelBuffer original, AnnotationDocument document)
    {
        var area = document.ViewArea;
        return area == new PixelRect(0, 0, original.Width, original.Height) ? original : original.Crop(area);
    }

    /// <summary>
    /// Smart redact: reads the text of the original inside the crop and finds personal details, with boxes in image
    /// pixels. Null when Windows has no OCR language. Only the number found is logged, never the text.
    /// </summary>
    /// <returns>The finds, and whether some text could not be checked in time; null without OCR.</returns>
    public async Task<(IReadOnlyList<Core.Text.SensitiveMatch> Found, bool Incomplete)?> FindSensitiveAsync(
        EditorDocumentSource source, AnnotationDocument document, CancellationToken cancellationToken)
    {
        var ocr = services.GetRequiredService<Platform.Text.OcrService>();
        if (!ocr.IsAvailable)
        {
            return null;
        }

        var area = document.ViewArea;
        var image = TextSource(source.Original, document);
        var outcome = await Task.Run(() => ocr.RecognizeAsync(image, cancellationToken), cancellationToken);
        var found = await Task.Run(() => (Core.Text.SensitiveTextFinder.Find(outcome.Lines, out var incomplete), incomplete), cancellationToken);
        logger.LogInformation(
            "Smart redact found {Count} item(s) in {Lines} line(s){Incomplete}", found.Item1.Count, outcome.Lines.Count, found.incomplete ? ", some not fully checked" : string.Empty);
        return ([.. found.Item1.Select(m => m with { Box = m.Box.Offset(area.X, area.Y) })], found.incomplete);
    }

    public void ReportSmartRedactFailure(Exception ex)
    {
        logger.LogError(ex, "Smart redact failed");
        notifications.Show($"Smart redact could not read the picture: {ex.Message}");
    }

    /// <summary>Uploads the edited image (as PNG, without saving it) and copies its link.</summary>
    public Task ShareImageAsync(EditorDocumentSource source, AnnotationDocument document, string name) =>
        services.GetRequiredService<Sharing.ShareService>().ShareImageAsync(AnnotationRenderer.Flatten(document, source.Original), name);

    /// <summary>Pins the edited image on the screen, in the middle of the monitor under the pointer.</summary>
    public void PinImage(EditorDocumentSource source, AnnotationDocument document) =>
        services.GetRequiredService<Capture.PinService>().PinCentred(AnnotationRenderer.Flatten(document, source.Original));

    public void CopyImage(EditorDocumentSource source, AnnotationDocument document)
    {
        try
        {
            ImageOutput.CopyToClipboard(AnnotationRenderer.Flatten(document, source.Original));
            notifications.Show("Image copied to the clipboard");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Copy to clipboard failed");
            notifications.Show("The clipboard is busy; try copying again.");
        }
    }

    /// <summary>
    /// Asks every editor with unsaved changes whether to save (tray Exit). Returns false if the user cancelled, in
    /// which case nothing should close.
    /// </summary>
    public bool ConfirmCloseAll() => CloseCoordinator.ConfirmAll(_open);

    /// <summary>
    /// Windows is signing out or shutting down and there is no time to ask: keep every unsaved document's
    /// annotations in its project (the image file is left untouched), then let the editors close without a prompt.
    /// </summary>
    public void SaveForSessionEnd() => CloseCoordinator.SessionEnding(_open);

    /// <summary>
    /// Writes only the project (never the image), for sign-out. The image path recorded is one Grably may write
    /// (a capture or a Save as result), never a file the user merely opened.
    /// </summary>
    public void KeepForLater(EditorDocumentSource source, AnnotationDocument document)
    {
        try
        {
            ProjectFile.Save(source.ProjectPath, source.OriginalPng, document, new ProjectInfo(source.ImagePath, DateTime.UtcNow));
            library.RecordKeptProject(source.ImagePath, source.ProjectPath, source.DisplayName, AnnotationRenderer.Flatten(document, source.Original));
            logger.LogWarning("Session ending: kept unsaved annotations of {Name} in {Project}", source.DisplayName, source.ProjectPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Session ending: could not keep the annotations of {Name}", source.DisplayName);
        }
    }

    /// <summary>
    /// Whether Save may write over a project's recorded image path without asking: it must be an existing PNG or
    /// JPEG, and either inside a screenshots folder or belong to one of Grably's own projects. A project from
    /// elsewhere could otherwise aim Save at any image on the machine.
    /// </summary>
    public bool IsTrustedImagePath(string? imagePath, string projectPath) =>
        EditorDocumentSource.IsTrustedImagePath(imagePath, projectPath, paths.ProjectsFolder, ScreenshotFolders());

    private IEnumerable<string> ScreenshotFolders()
    {
        yield return paths.DefaultScreenshotsFolder;
        if (settings.Current.General.ScreenshotsFolder is { Length: > 0 } custom)
        {
            yield return custom;
        }
    }

    /// <summary>A flattened copy in the temp folder, for dragging onto other apps.</summary>
    public string WriteTemporaryCopy(EditorDocumentSource source, AnnotationDocument document)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Grably", "drag");
        Directory.CreateDirectory(folder);
        var name = (source.ImagePath ?? source.OpenedFrom) is { } p ? Path.GetFileNameWithoutExtension(p) : "Grably";
        var path = Path.Combine(folder, name + ".png");
        ImageOutput.Save(AnnotationRenderer.Flatten(document, source.Original), path, ImageFormat.Png, 100);
        return path;
    }

    private BitmapSource WriteImage(EditorDocumentSource source, AnnotationDocument document, string path)
    {
        var format = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" ? ImageFormat.Jpeg : ImageFormat.Png;
        var flattened = AnnotationRenderer.Flatten(document, source.Original);
        ImageOutput.Save(flattened, path, format, settings.Current.Screenshot.JpegQuality);
        return flattened;
    }

    private EditorWindow Show(EditorDocumentSource source)
    {
        var window = ActivatorUtilities.CreateInstance<EditorWindow>(services, source);
        if (source.Document.SkippedItems > 0)
        {
            logger.LogWarning("{Count} annotation(s) of unknown kinds were left out of {Name}", source.Document.SkippedItems, source.DisplayName);
        }

        Views.WindowPlacement.CenterOnMonitor(window, window.SizeForImage);
        _open.Add(window);
        window.Closed += (_, _) => _open.Remove(window);
        window.Show();
        window.Activate();
        logger.LogInformation("Editor opened for {Name} ({Width}x{Height})", source.DisplayName, source.Original.Width, source.Original.Height);
        return window;
    }

    private string NewProjectPath() => Path.Combine(paths.ProjectsFolder, $"{Guid.NewGuid():N}{ProjectFile.Extension}");

    private static byte[] EncodePng(PixelBuffer image)
    {
        using var stream = new MemoryStream();
        PngWriter.Write(image, stream);
        return stream.ToArray();
    }

    private static PixelBuffer Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return frame.ToPixelBuffer();
    }
}
