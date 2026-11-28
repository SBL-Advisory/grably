using System.IO;
using System.Security.Cryptography;
using System.Text;
using Grably.Core;
using Microsoft.Extensions.Logging;

namespace Grably.App.Recording;

/// <summary>
/// Keeps the live stream key, encrypted with Windows DPAPI for the current user, in its own file: never in
/// settings.json (plain text, and roaming) and never in a log. Anyone with the key can stream to the channel.
/// </summary>
public sealed class StreamKeyStore(AppPaths paths, ILogger<StreamKeyStore> logger)
{
    /// <summary>Ties the encrypted bytes to Grably's purpose, so another app's DPAPI blob is not mistaken for the key.</summary>
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Grably live stream key v1");

    /// <summary>A key has been saved (it may still fail to open, for example after a Windows profile reset).</summary>
    public bool HasKey => File.Exists(paths.StreamKeyFile);

    /// <summary>The saved key, or null when there is none or it cannot be decrypted.</summary>
    public string? Load()
    {
        if (!HasKey)
        {
            return null;
        }

        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(paths.StreamKeyFile), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The saved stream key could not be read ({Error}); it must be entered again", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Saves the key (trimmed), replacing any saved one.</summary>
    public void Save(string key)
    {
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.StreamKeyFile)!);
        var temporary = paths.StreamKeyFile + ".tmp";
        File.WriteAllBytes(temporary, encrypted);
        File.Move(temporary, paths.StreamKeyFile, overwrite: true);
        logger.LogInformation("A stream key was saved");
    }

    public void Remove()
    {
        if (HasKey)
        {
            File.Delete(paths.StreamKeyFile);
            logger.LogInformation("The stream key was removed");
        }
    }
}
