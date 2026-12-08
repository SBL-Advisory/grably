using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Grably.Core;
using Grably.Core.YouTube;
using Microsoft.Extensions.Logging;

namespace Grably.App.Recording;

/// <summary>
/// The YouTube channel Grably is signed in to, and the API calls made for it. Signing in opens Google's page in the
/// browser; the refresh token is kept encrypted (<see cref="YouTubeTokenStore"/>) and access tokens only in memory.
/// A sign-in that Google no longer accepts (revoked, expired) is forgotten, so the next Go live asks again.
/// </summary>
public sealed class YouTubeAccount : IDisposable
{
    private static readonly TimeSpan TokenMargin = TimeSpan.FromMinutes(1);

    private readonly YouTubeTokenStore _store;
    private readonly ILogger<YouTubeAccount> _logger;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly GoogleOAuth? _oauth;
    private readonly YouTubeLiveClient? _api;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private YouTubeSignIn? _signIn;
    private string? _refreshToken;
    private GoogleTokens? _access;
    private CancellationTokenSource? _signingIn;

    public YouTubeAccount(YouTubeTokenStore store, ILogger<YouTubeAccount> logger)
    {
        _store = store;
        _logger = logger;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Grably/{AppInfo.Version}");
        if (YouTubeClientConfig.Client is { } client)
        {
            _oauth = new GoogleOAuth(_http, YouTubeClientConfig.Endpoints, client, logger);
            _api = new YouTubeLiveClient(_http, YouTubeClientConfig.Endpoints, AccessTokenAsync, logger);
            _signIn = store.Load();
            _refreshToken = _signIn?.RefreshToken;
            if (YouTubeClientConfig.IsFake)
            {
                logger.LogWarning("YouTube calls go to a local fake Google at {Api}", YouTubeClientConfig.Endpoints.Api);
            }
        }
    }

    /// <summary>This build can sign in to YouTube (it was built with a Google client).</summary>
    public bool IsAvailable => _oauth is not null || ShownForSnapshot;

    public bool IsSignedIn => _signIn is not null;

    /// <summary>Going live uses this account: the build can sign in and Settings chose it over a stream key.</summary>
    public bool IsChosen(Core.Settings.StreamingSettings streaming) =>
        IsAvailable && streaming.Method == Core.Settings.StreamingMethod.YouTubeAccount;

    /// <summary>
    /// Going live can start now: signed in, when signing in to YouTube is the chosen way, otherwise a stream key is
    /// saved. Go live is offered in the Library and the tray only then.
    /// </summary>
    public bool IsReadyToGoLive(Core.Settings.StreamingSettings streaming, StreamKeyStore streamKeys) =>
        IsChosen(streaming) ? IsSignedIn : streamKeys.HasKey;

    /// <summary>The channel's name, or null when signed out.</summary>
    public string? ChannelTitle => _signIn?.ChannelTitle;

    /// <summary>The browser has been opened and Grably is waiting for it.</summary>
    public bool IsSigningIn => _signingIn is not null;

    /// <summary>Signed in, signed out, or a sign-in started or ended. May be raised on any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Opens a web page. Replaced in checks so no real browser opens.</summary>
    internal Action<Uri> OpenBrowser { get; set; } = uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });

    /// <summary>
    /// Opens Google's sign-in in the browser, where the user picks the account and channel, and waits for it (up to
    /// five minutes). A sign-in already waiting is abandoned: the user started again, maybe after closing the tab.
    /// </summary>
    /// <exception cref="YouTubeException">Not finished, refused, or the account has no channel.</exception>
    public async Task<YouTubeChannel> SignInAsync(CancellationToken cancellationToken = default)
    {
        var oauth = _oauth ?? throw new YouTubeException(YouTubeProblem.Other, "This copy of Grably cannot sign in to YouTube. Use a stream key instead.");
        _signingIn?.Cancel();
        using var signingIn = _signingIn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            var tokens = await oauth.SignInAsync(OpenBrowser, signingIn.Token);
            await _tokenLock.WaitAsync(signingIn.Token);
            try
            {
                _access = tokens;
                _refreshToken = tokens.RefreshToken;
            }
            finally
            {
                _tokenLock.Release();
            }

            YouTubeChannel channel;
            try
            {
                channel = await _api!.GetChannelAsync(signingIn.Token);
            }
            catch
            {
                // No channel, or no permission: nothing usable was signed in to, so Google is told to forget it too.
                await ForgetAsync(revoke: true);
                throw;
            }

            var previous = _signIn;
            _signIn = new YouTubeSignIn(tokens.RefreshToken!, channel.Id, channel.Title);
            try
            {
                _store.Save(_signIn);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                _logger.LogWarning("The YouTube sign-in could not be saved ({Error}); it lasts until Grably closes", ex.GetType().Name);
            }

            if (previous is not null && previous.RefreshToken != _signIn.RefreshToken)
            {
                await oauth.RevokeAsync(previous.RefreshToken, CancellationToken.None);
            }

            _logger.LogInformation("Signed in to YouTube channel {Channel}", channel.Id);
            return channel;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new YouTubeException(YouTubeProblem.Cancelled, "The YouTube sign-in was stopped.");
        }
        finally
        {
            if (_signingIn == signingIn)
            {
                _signingIn = null;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Signs out: Google is told to forget Grably's access, and the saved sign-in is deleted.</summary>
    public async Task SignOutAsync()
    {
        _signingIn?.Cancel();
        await ForgetAsync(revoke: true);
        _logger.LogInformation("Signed out of YouTube");
    }

    /// <inheritdoc cref="YouTubeLiveClient.CreateBroadcastAsync"/>
    public Task<YouTubeBroadcast> CreateBroadcastAsync(string title, BroadcastPrivacy privacy, bool madeForKids, CancellationToken cancellationToken) =>
        Api.CreateBroadcastAsync(title, privacy, madeForKids, cancellationToken);

    /// <inheritdoc cref="YouTubeLiveClient.GetStatusAsync"/>
    public Task<BroadcastStatus> GetStatusAsync(YouTubeBroadcast broadcast, CancellationToken cancellationToken, bool withStream = true) =>
        Api.GetStatusAsync(broadcast, cancellationToken, withStream);

    /// <inheritdoc cref="YouTubeLiveClient.EndAsync"/>
    public Task EndBroadcastAsync(YouTubeBroadcast broadcast, CancellationToken cancellationToken) =>
        Api.EndAsync(broadcast, cancellationToken);

#if DEBUG
    /// <summary>Set by <see cref="ShowSignedInForSnapshot"/>: offer YouTube even when this build has no client.</summary>
    private bool ShownForSnapshot { get; set; }

    /// <summary>UI snapshots: looks signed in to <paramref name="channel"/>, whatever this build has. Makes no calls.</summary>
    internal void ShowSignedInForSnapshot(string channel)
    {
        ShownForSnapshot = true;
        _signIn = new YouTubeSignIn("snapshot", "UCsnapshot", channel);
    }
#else
    private static bool ShownForSnapshot => false;
#endif

    public void Dispose()
    {
        _signingIn?.Cancel();
        _http.Dispose();
        _tokenLock.Dispose();
    }

    private YouTubeLiveClient Api => _api is not null && _refreshToken is not null
        ? _api
        : throw new YouTubeException(YouTubeProblem.SignInNeeded, "Sign in to YouTube first.");

    /// <summary>A valid access token, refreshed when it is about to expire or <paramref name="fresh"/> asks.</summary>
    private async Task<string> AccessTokenAsync(bool fresh, CancellationToken cancellationToken)
    {
        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!fresh && _access is { } access && access.ExpiresAt - DateTimeOffset.UtcNow > TokenMargin)
            {
                return access.AccessToken;
            }

            var refresh = _refreshToken ?? throw new YouTubeException(YouTubeProblem.SignInNeeded, "Sign in to YouTube first.");
            try
            {
                _access = await _oauth!.RefreshAsync(refresh, cancellationToken);
                return _access.AccessToken;
            }
            catch (YouTubeException ex) when (ex.Problem == YouTubeProblem.SignInNeeded)
            {
                _logger.LogWarning("Google no longer accepts the YouTube sign-in; it is forgotten");
                Forget();
                Changed?.Invoke(this, EventArgs.Empty);
                throw;
            }
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task ForgetAsync(bool revoke)
    {
        var token = _refreshToken;
        await _tokenLock.WaitAsync();
        try
        {
            Forget();
        }
        finally
        {
            _tokenLock.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        if (revoke && token is not null && _oauth is not null)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await _oauth.RevokeAsync(token, limit.Token);
        }
    }

    /// <summary>Drops the tokens and the saved sign-in. Call holding the token lock.</summary>
    private void Forget()
    {
        _access = null;
        _refreshToken = null;
        _signIn = null;
        try
        {
            _store.Remove();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The saved YouTube sign-in could not be deleted");
        }
    }
}
