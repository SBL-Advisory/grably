using System.Windows;
using Grably.App.Capture;
using Grably.App.Shell;
using Grably.Core.Imaging;
using Grably.Core.Text;
using Grably.Platform.Text;
using Microsoft.Extensions.Logging;

namespace Grably.App.Text;

/// <summary>
/// "Capture text" and the editor's "Copy text": recognise the text and read the QR codes in an area or image, and put
/// them on the clipboard. Only counts are logged, never the text or a code. A link in a code is shown, never opened.
/// </summary>
public sealed class TextCaptureService(
    ScreenshotService screenshots, OcrService ocr, UserNotifications notifications, ILogger<TextCaptureService> logger)
{
    /// <summary>Lets the user pick an area of the screen and copies the text and codes in it.</summary>
    public Task CaptureAsync() => screenshots.RunExclusiveAsync(async () =>
    {
        // Without Windows OCR the area can still hold a QR code, so the capture goes on.
        if (await screenshots.PickAreaAsync("Drag over the text or QR code to copy, or click a window. Esc cancels.") is { } picked)
        {
            await CopyTextAsync(picked.Image, "Text capture");
        }
    });

    /// <summary>Copies the text and QR codes in <paramref name="image"/> and says what was found.</summary>
    public async Task CopyTextAsync(PixelBuffer image, string what)
    {
        try
        {
            // Both readers run together; one failing never loses what the other found.
            var codesTask = Task.Run(() => QrReader.Read(image));
            var textTask = ocr.IsAvailable ? Task.Run(() => ocr.RecognizeAsync(image)) : null;
            Exception? failure = ocr.IsAvailable ? null : new OcrUnavailableException();
            OcrOutcome? outcome = null;
            IReadOnlyList<QrCode> codes = [];
            if (textTask is not null)
            {
                try
                {
                    outcome = await textTask;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    logger.LogError(ex, "{What}: reading text failed", what);
                    failure = ex;
                }
            }

            try
            {
                codes = await codesTask;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogError(ex, "{What}: reading QR codes failed", what);
                failure ??= ex;
            }

            var lines = outcome?.Lines.Count ?? 0;
            logger.LogInformation("{What} found {Lines} line(s) and {Codes} QR code(s)", what, lines, codes.Count);
            if (lines == 0 && codes.Count == 0)
            {
                notifications.Show(failure switch
                {
                    null => "No text or QR code was found.",
                    OcrUnavailableException => failure.Message,
                    _ => $"The text could not be read: {failure.Message}",
                });
                return;
            }

            try
            {
                // WPF retries for about a second if another app holds the clipboard.
                Clipboard.SetText(TextAndCodes.ClipboardText(codes, lines == 0 ? string.Empty : outcome!.Text));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                notifications.Show("The text was read, but the clipboard is busy. Try again.");
                return;
            }

            notifications.Show(TextAndCodes.Summary(codes, lines));
        }
        catch (OcrUnavailableException ex)
        {
            notifications.Show(ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "{What} failed", what);
            notifications.Show($"The text could not be read: {ex.Message}");
        }
    }
}
