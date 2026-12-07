using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grably.Core;
using Microsoft.Extensions.Logging;

namespace Grably.App.Recording;

/// <summary>What is kept of a YouTube sign-in: the refresh token and which channel it is for.</summary>
/// <param name="RefreshToken">Secret: lets Grably manage the channel's live streams until it is revoked.</param>
public sealed record YouTubeSignIn(string RefreshToken, string ChannelId, string ChannelTitle)
{
    public override string ToString() => $"YouTubeSignIn {{ Channel = {ChannelTitle} ({ChannelId}) }}";
}

/// <summary>
/// Keeps the YouTube sign-in encrypted with Windows DPAPI for the current user, in its own file (like
/// <see cref="StreamKeyStore"/>): never in settings.json and never in a log.
/// </summary>
public sealed class YouTubeTokenStore(AppPaths paths, ILogger<YouTubeTokenStore> logger)
{
    /// <summary>Ties the encrypted bytes to this purpose. Changing it signs everyone out.</summary>
    public const string EntropyText = "Grably YouTube sign-in v1";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(EntropyText);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool HasSignIn => File.Exists(paths.YouTubeTokenFile);

    /// <summary>The saved sign-in, or null when there is none or it cannot be read (it must then be made again).</summary>
    public YouTubeSignIn? Load()
    {
        if (!HasSignIn)
        {
            return null;
        }

        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(paths.YouTubeTokenFile), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<YouTubeSignIn>(plain, Json) is { RefreshToken.Length: > 0 } signIn ? signIn : null;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("The saved YouTube sign-in could not be read ({Error}); sign in again", ex.GetType().Name);
            return null;
        }
    }

    public void Save(YouTubeSignIn signIn)
    {
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(signIn, Json), Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.YouTubeTokenFile)!);
        var temporary = paths.YouTubeTokenFile + ".tmp";
        File.WriteAllBytes(temporary, encrypted);
        File.Move(temporary, paths.YouTubeTokenFile, overwrite: true);
        logger.LogInformation("The YouTube sign-in was saved for channel {Channel}", signIn.ChannelId);
    }

    public void Remove()
    {
        if (HasSignIn)
        {
            File.Delete(paths.YouTubeTokenFile);
            logger.LogInformation("The YouTube sign-in was removed");
        }
    }
}
