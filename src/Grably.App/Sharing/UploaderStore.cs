using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grably.Core;
using Grably.Core.Sharing;
using Microsoft.Extensions.Logging;

namespace Grably.App.Sharing;

/// <summary>
/// Keeps the custom uploader, encrypted with Windows DPAPI for the current user in its own file: its headers and
/// fields usually hold an API key, so it is never in settings.json and never logged.
/// </summary>
public sealed class UploaderStore(AppPaths paths, ILogger<UploaderStore> logger)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Grably custom uploader v1");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>An uploader was saved, or removed.</summary>
    public event EventHandler? Changed;

    public bool HasUploader => File.Exists(paths.UploaderFile);

    /// <summary>The saved uploader, or null when there is none or it cannot be decrypted.</summary>
    public UploaderConfig? Load()
    {
        if (!HasUploader)
        {
            return null;
        }

        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(paths.UploaderFile), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<UploaderConfig>(plain, Json);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("The saved uploader could not be read ({Error}); it must be set up again", ex.GetType().Name);
            return null;
        }
    }

    public void Save(UploaderConfig config)
    {
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(config, Json), Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.UploaderFile)!);
        var temporary = paths.UploaderFile + ".tmp";
        File.WriteAllBytes(temporary, encrypted);
        File.Move(temporary, paths.UploaderFile, overwrite: true);
        logger.LogInformation("The custom uploader was saved");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove()
    {
        if (HasUploader)
        {
            File.Delete(paths.UploaderFile);
            logger.LogInformation("The custom uploader was removed");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}