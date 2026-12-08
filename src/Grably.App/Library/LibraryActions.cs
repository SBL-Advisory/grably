using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Grably.App.Capture;
using Grably.App.Editor;
using Grably.App.Imaging;
using Grably.App.Shell;
using Grably.App.Trim;
using Grably.Core;
using Grably.Core.Annotations;
using Grably.Core.Imaging;
using Grably.Core.Library;
using Grably.Core.Recording;
using Grably.Platform.Shell;
using Microsoft.Extensions.Logging;

namespace Grably.App.Library;

/// <summary>What the library can do with its items. Every action reports problems to the user instead of throwing.</summary>
public sealed class LibraryActions(
    LibraryService library, EditorService editors, TrimService trims, AppPaths paths, UserNotifications notifications,
    PinService pins, Sharing.ShareService sharing, Captions.CaptionService captions, ILogger<LibraryActions> logger)
{
    /// <summary>Uploads the items' files with the user's uploader and copies the links (one per line for several).</summary>
    public Task ShareAsync(IReadOnlyCollection<LibraryItem> items)
    {
        var paths = items.Where(Exists).Select(i => i.FilePath!).ToList();
        return paths.Count == 0 ? Task.CompletedTask : sharing.ShareFilesAsync(paths);
    }

    /// <summary>Copies the link an earlier upload kept on the item.</summary>
    public void CopyLink(LibraryItem item)
    {
        if (item.ShareUrl is { } link)
        {
            Try("copy the link", () =>
            {
                Clipboard.SetText(link);
                notifications.Show("Link copied");
            });
        }
    }

    /// <summary>Screenshots open in the image editor, videos in the trim editor, GIFs and sounds in the default app.</summary>
    public void Open(LibraryItem item)
    {
        if (item.Kind == LibraryItemKind.Screenshot)
        {
            editors.OpenLibraryItem(item);
        }
        else if (!Exists(item))
        {
            return;
        }
        else if (item.Kind == LibraryItemKind.Recording)
        {
            trims.Open(item.FilePath!);
        }
        else
        {
            Try(item.Kind == LibraryItemKind.Audio ? "play the sound" : "open the GIF", () => Process.Start(new ProcessStartInfo(item.FilePath!) { UseShellExecute = true }));
        }
    }

    /// <summary>
    /// Saves the sound of each recording in <paramref name="items"/> as an M4A beside it (the recordings stay), one
    /// after another in the background; each finished one joins the library. Other items are skipped.
    /// </summary>
    public async Task SaveSoundAsync(IReadOnlyCollection<LibraryItem> items)
    {
        foreach (var item in items.Where(i => i.Kind == LibraryItemKind.Recording))
        {
            if (Exists(item))
            {
                await trims.ExportSoundAsync(item.FilePath!);
            }
        }
    }

    /// <summary>Makes captions (an SRT beside each, and searchable speech) for the recordings among <paramref name="items"/>.</summary>
    public void MakeCaptions(IReadOnlyCollection<LibraryItem> items)
    {
        var videos = items.Where(i => i.Kind == LibraryItemKind.Recording).Where(Exists).Select(i => i.FilePath!).ToList();
        if (videos.Count > 0)
        {
            captions.Make(videos);
        }
    }

    private bool _combining;

    /// <summary>
    /// Joins the screenshots among <paramref name="items"/>, in the order given, into one picture and opens it in the
    /// editor as a new, unsaved document. Needs at least two on disk; other kinds are skipped. One combine at a time.
    /// </summary>
    public async Task CombineAsync(IReadOnlyList<LibraryItem> items, CombineLayout layout)
    {
        if (_combining)
        {
            notifications.Show("Pictures are already being combined.");
            return;
        }

        var pictures = items.Where(i => i.Kind == LibraryItemKind.Screenshot).ToList();
        var files = pictures.Select(i => i.FilePath).OfType<string>().Where(File.Exists).ToList();
        if (files.Count < 2)
        {
            notifications.Show(files.Count < pictures.Count
                ? "Some of those pictures are no longer on disk. Choose two or more that are."
                : "Choose two or more pictures to combine.");
            return;
        }

        _combining = true;
        notifications.Show($"Combining {files.Count} pictures...");
        try
        {
            // Off the UI thread: the sizes come from the file headers, so a result that is too large is refused before
            // anything is decoded; then one picture at a time is decoded and drawn, and the new document is encoded.
            var options = new CombineOptions(layout);
            var document = await Task.Run(() =>
            {
                var plan = ImageCombiner.Measure([.. files.Select(ReadSize)], options);
                var image = ImageCombiner.Combine(plan, i => BitmapConversion.Decode(File.ReadAllBytes(files[i])).ToPixelBuffer(), options);
                return editors.NewDocument(image);
            });
            logger.LogInformation("Combined {Count} pictures ({Layout}) into {Width} x {Height}", files.Count, layout, document.Original.Width, document.Original.Height);
            editors.Open(document);
        }
        catch (ImageTooLargeException ex)
        {
            logger.LogInformation("Combining {Count} pictures was refused as too large", files.Count);
            notifications.Show(ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not combine {Count} pictures", files.Count);
            notifications.Show($"Could not combine the pictures: {ex.Message}");
        }
        finally
        {
            _combining = false;
        }
    }

    /// <summary>A picture's size from its header, without decoding its pixels.</summary>
    private static Core.Geometry.PixelSize ReadSize(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return new(frame.PixelWidth, frame.PixelHeight);
    }

    public void CopyImage(LibraryItem item)
    {
        if (item.Kind == LibraryItemKind.Audio)
        {
            notifications.Show("A sound has no image to copy. Copy path or drag it out instead.");
            return;
        }

        if (!Exists(item))
        {
            return;
        }

        Try("copy the image", () =>
        {
            // Through a stream: a file name with '#' or '%' would be misread as a URI.
            using var stream = File.OpenRead(item.FilePath!);
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            ImageOutput.CopyToClipboard(image);
            notifications.Show("Image copied to the clipboard");
        });
    }

    /// <summary>Pins a screenshot on the screen, in the middle of the monitor under the pointer.</summary>
    public void Pin(LibraryItem item)
    {
        if (item.Kind != LibraryItemKind.Screenshot || !Exists(item))
        {
            return;
        }

        Try("pin the image", () =>
        {
            using var stream = File.OpenRead(item.FilePath!);
            pins.PinCentred(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
        });
    }

    public void CopyPath(LibraryItem item)
    {
        if (item.FilePath is { } path)
        {
            Try("copy the path", () => Clipboard.SetText(path));
        }
    }

    public void ShowInFolder(LibraryItem item)
    {
        var path = item.FilePath is { } f && File.Exists(f) ? f : item.ProjectPath;
        if (path is not null && File.Exists(path))
        {
            Try("open the folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }));
        }
        else
        {
            notifications.Show($"{item.Title} is no longer on disk.");
        }
    }

    /// <summary>Renames the file in its folder, keeping the extension. Returns false (and says why) if it cannot.</summary>
    public bool Rename(LibraryItem item, string newName)
    {
        if (!Exists(item) || IsBeingEdited(item, "renaming"))
        {
            return false;
        }

        newName = newName.Trim();
        if (newName.Length == 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            notifications.Show("That name cannot be used for a file.");
            return false;
        }

        var target = Path.Combine(Path.GetDirectoryName(item.FilePath!)!, newName + Path.GetExtension(item.FilePath));
        if (string.Equals(target, item.FilePath, StringComparison.Ordinal))
        {
            return true;
        }

        if (File.Exists(target) && !string.Equals(target, item.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            notifications.Show($"There is already a file called {Path.GetFileName(target)}.");
            return false;
        }

        var source = item.FilePath!;
        return Try("rename the file", () =>
        {
            File.Move(source, target);
            if (library.Rename(item, target) is null)
            {
                File.Move(target, source); // keep the file where the library (and its project) expect it
                throw new IOException("The library could not be updated, so the file keeps its old name.");
            }

            if (item.Kind == LibraryItemKind.Recording)
            {
                MoveOrForgetEdits(() => TrimEdits.Move(paths.TrimsFolder, source, target));
                MoveOrForgetEdits(() => MoveCaptions(source, target));
            }

            // The project remembers which image it flattens to; Grably.exe <project> must save to the new name.
            if (item.ProjectPath is { } project && File.Exists(project))
            {
                try
                {
                    ProjectFile.SaveInfo(project, new ProjectInfo(target, ProjectFile.Load(project).Info?.CreatedUtc ?? DateTime.UtcNow));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // The rename itself worked; opening the project from the library still finds the new name.
                    logger.LogWarning(ex, "Could not update the image path in {Project}", project);
                }
            }
        });
    }

    /// <summary>
    /// Moves the items' files and projects to the Recycle Bin and forgets the items whose files are gone. Windows asks
    /// before destroying a file it cannot recycle; files the user keeps stay in the library.
    /// </summary>
    public void Delete(IReadOnlyCollection<LibraryItem> items, nint owner = 0)
    {
        var deletable = items.Where(i => !IsBeingEdited(i, "deleting")).ToList();
        if (deletable.Count == 0)
        {
            return;
        }

        // Images first; an item's annotations go only once its image is really gone (the user may keep a file that
        // could not be recycled, and it must keep its project).
        var images = deletable.Select(i => i.FilePath).OfType<string>().ToList();
        if (!RecycleBin.Send(images, owner))
        {
            logger.LogWarning("The Recycle Bin did not take all of {Count} image(s)", images.Count);
        }

        var projects = deletable.Where(i => !(i.FilePath is { } f && File.Exists(f))).Select(i => i.ProjectPath).OfType<string>().ToList();
        if (!RecycleBin.Send(projects, owner))
        {
            logger.LogWarning("The Recycle Bin did not take all of {Count} project(s)", projects.Count);
        }

        var gone = deletable.Where(i => !(i.FilePath is { } f && File.Exists(f)) && !(i.ProjectPath is { } p && File.Exists(p))).ToList();
        library.Remove(gone);
        foreach (var video in gone.Where(i => i.Kind == LibraryItemKind.Recording && i.FilePath is not null))
        {
            MoveOrForgetEdits(() => TrimEdits.Delete(paths.TrimsFolder, video.FilePath!));
        }

        // A deleted recording's captions go to the Recycle Bin with it.
        var captionFiles = gone.Where(i => i.Kind == LibraryItemKind.Recording && i.FilePath is not null)
            .Select(i => Core.Speech.Srt.PathFor(i.FilePath!)).Where(File.Exists).ToList();
        if (captionFiles.Count > 0 && !RecycleBin.Send(captionFiles, owner))
        {
            logger.LogWarning("The Recycle Bin did not take all of {Count} captions file(s)", captionFiles.Count);
        }

        if (gone.Count < deletable.Count)
        {
            notifications.Show(deletable.Count == 1
                ? $"{deletable[0].Title} was not deleted."
                : $"{deletable.Count - gone.Count} of {deletable.Count} items were not deleted.");
        }
        else
        {
            notifications.Show(gone.Count == 1 ? $"{gone[0].Title} moved to the Recycle Bin" : $"{gone.Count} items moved to the Recycle Bin");
        }
    }

    /// <summary>Forgets those of the items whose files are still gone (nothing on disk is touched).</summary>
    public void RemoveMissing(IEnumerable<LibraryItem> items)
    {
        var missing = items.Where(LibraryService.IsMissing).ToList();
        library.Remove(missing);
        foreach (var video in missing.Where(i => i.Kind == LibraryItemKind.Recording && i.FilePath is not null))
        {
            MoveOrForgetEdits(() => TrimEdits.Delete(paths.TrimsFolder, video.FilePath!));
        }
    }

    private bool IsBeingEdited(LibraryItem item, string what)
    {
        if (trims.IsOpen(item.FilePath))
        {
            notifications.Show($"{item.Title} is open in the trim editor. Close it before {what} it.");
            return true;
        }

        if (!editors.IsEditing(item.FilePath, item.ProjectPath))
        {
            return false;
        }

        notifications.Show($"{item.Title} is open in the editor. Close it before {what} it.");
        return true;
    }

    /// <summary>A recording's captions keep its name; ones already under the new name are left alone.</summary>
    private static void MoveCaptions(string video, string renamed)
    {
        var from = Core.Speech.Srt.PathFor(video);
        var to = Core.Speech.Srt.PathFor(renamed);
        if (File.Exists(from) && !File.Exists(to))
        {
            File.Move(from, to);
        }
    }

    /// <summary>A video's saved trim edits and captions follow it when it is renamed; its edits go when it is deleted.</summary>
    private void MoveOrForgetEdits(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The video itself was handled; at worst its trimming starts afresh next time.
            logger.LogWarning(ex, "Could not move or delete the saved edits of a video");
        }
    }

    private bool Exists(LibraryItem item)
    {
        if (item.FilePath is { } path && File.Exists(path))
        {
            return true;
        }

        notifications.Show($"{item.Title} is no longer on disk.");
        return false;
    }

    private bool Try(string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not {What}", what);
            notifications.Show($"Could not {what}: {ex.Message}");
            return false;
        }
    }
}
