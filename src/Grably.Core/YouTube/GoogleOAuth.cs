using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Grably.Core.YouTube;

/// <summary>An access token (short-lived) and, after a sign-in, the refresh token that gets new ones.</summary>
/// <param name="RefreshToken">Secret: lets Grably manage the channel's live streams until it is revoked.</param>
public sealed record GoogleTokens(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken)
{
    public override string ToString() =>
        $"GoogleTokens {{ AccessToken = {Recording.Secrets.Mask}, ExpiresAt = {ExpiresAt:O}, RefreshToken = {Recording.Secrets.Mask} }}";
}

/// <summary>
/// Signs in to Google the way installed apps do: the browser opens Google's own page (the user picks the account and
/// the YouTube channel there, and Grably never sees the password), Google sends the browser back to a one-time address
/// on 127.0.0.1 with a code, and the code is exchanged for tokens. PKCE ties the code to this sign-in, and the state
/// value makes Grably ignore any other page that calls the address.
/// </summary>
public sealed class GoogleOAuth(HttpClient http, GoogleEndpoints endpoints, GoogleClient client, ILogger logger, TimeProvider? time = null)
{
    /// <summary>Manage the YouTube account: needed to create, bind and end live broadcasts.</summary>
    public const string Scope = "https://www.googleapis.com/auth/youtube";

    /// <summary>How long the browser has to come back before Grably stops waiting.</summary>
    public static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(5);

    /// <summary>A browser connection that sends nothing (Chrome opens spare ones) is dropped after this.</summary>
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(15);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Opens Google's sign-in with <paramref name="openBrowser"/> and waits for it to come back.</summary>
    /// <exception cref="YouTubeException">Cancelled, refused, too slow, or the exchange failed.</exception>
    public async Task<GoogleTokens> SignInAsync(Action<Uri> openBrowser, CancellationToken cancellationToken)
    {
        var (verifier, challenge) = NewPkce();
        var state = RandomText(16);
        using var listener = LoopbackHttp.StartListener();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(SignInLimit);

        logger.LogInformation("Google sign-in started; waiting for the browser on {Redirect}", redirect);
        openBrowser(AuthorizeUrl(redirect, challenge, state));
        string code;
        try
        {
            code = await WaitForCodeAsync(listener, state, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new YouTubeException(YouTubeProblem.Cancelled, "The Google sign-in was not finished in time. Try again.");
        }

        var tokens = await TokenRequestAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier,
            },
            requireScope: true,
            cancellationToken);
        if (tokens.RefreshToken is null)
        {
            throw new YouTubeException(YouTubeProblem.Other, "Google did not let Grably stay signed in. Try signing in again.");
        }

        logger.LogInformation("Google sign-in finished");
        return tokens;
    }

    /// <summary>A new access token from the refresh token kept since sign-in.</summary>
    /// <exception cref="YouTubeException">With <see cref="YouTubeProblem.SignInNeeded"/> when the sign-in was revoked or expired.</exception>
    public Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken) =>
        TokenRequestAsync(
            new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken },
            requireScope: false,
            cancellationToken);

    /// <summary>Tells Google to forget Grably's access (signing out). Failures are logged, not thrown: the token is deleted anyway.</summary>
    public async Task RevokeAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.PostAsync(endpoints.Revoke, new FormUrlEncodedContent([new("token", token)]), cancellationToken);
            logger.LogInformation("Google access revoked ({Status})", (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Revoking Google access failed ({Error}); it ends when unused for six months, or in the Google account", ex.GetType().Name);
        }
    }

    /// <summary>Google's sign-in page for this sign-in.</summary>
    internal Uri AuthorizeUrl(string redirect, string challenge, string state)
    {
        var query = string.Join('&', new Dictionary<string, string>
        {
            ["client_id"] = client.Id,
            ["redirect_uri"] = redirect,
            ["response_type"] = "code",
            ["scope"] = Scope,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["access_type"] = "offline",

            // Pick the account (and with it the channel) every time, and always get a refresh token.
            ["prompt"] = "select_account consent",
        }.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        return new Uri($"{endpoints.Authorize}?{query}");
    }

    /// <summary>A PKCE pair: the verifier kept here and its S256 challenge sent in the sign-in address.</summary>
    internal static (string Verifier, string Challenge) NewPkce()
    {
        var verifier = RandomText(32);
        return (verifier, Challenge(verifier));
    }

    internal static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken cancellationToken)
    {
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
        var connections = new List<Task>();
        while (!result.Task.IsCompleted)
        {
            var accept = listener.AcceptTcpClientAsync(cancellationToken).AsTask();
            if (await Task.WhenAny(accept, result.Task) != accept)
            {
                _ = accept.ContinueWith(t => t.Exception, TaskScheduler.Default); // ends when the listener closes
                break;
            }

            TcpClient connection;
            try
            {
                connection = await accept;
            }
            catch (OperationCanceledException)
            {
                break;
            }

            // Each connection on its own, so a silent one never holds up the real redirect.
            connections.Add(AnswerAsync(connection, state, result, cancellationToken));
        }

        try
        {
            await Task.WhenAll(connections).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        catch (TimeoutException)
        {
            // A browser still holding a spare connection: the answer is already known.
        }

        return await result.Task;
    }

    private async Task AnswerAsync(TcpClient connection, string state, TaskCompletionSource<string> result, CancellationToken cancellationToken)
    {
        using var _ = connection;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(RequestLimit);
        try
        {
            var stream = connection.GetStream();
            var request = await LoopbackHttp.ReadRequestAsync(stream, limit.Token);
            if (request is null)
            {
                return;
            }

            var query = request.Query;
            if (request.Path != "/" || !query.TryGetValue("state", out var returned))
            {
                await LoopbackHttp.WriteResponseAsync(stream, 404, "Not found", cancellationToken: limit.Token);
                return;
            }

            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(returned), Encoding.ASCII.GetBytes(state)))
            {
                logger.LogWarning("A sign-in reply with the wrong state was ignored");
                await LoopbackHttp.WriteResponseAsync(stream, 400, Page("This is not the sign-in Grably started", "Start the sign-in again from Grably."), "text/html; charset=utf-8", cancellationToken: limit.Token);
                return;
            }

            if (query.TryGetValue("error", out var error))
            {
                await LoopbackHttp.WriteResponseAsync(stream, 200, Page("Grably was not signed in", "You can close this tab."), "text/html; charset=utf-8", cancellationToken: limit.Token);
                logger.LogInformation("Google sign-in ended without access ({Error})", error);
                result.TrySetException(new YouTubeException(
                    YouTubeProblem.Cancelled,
                    error == "access_denied" ? "Grably was not given access to YouTube, so it cannot go live." : $"Google sign-in failed ({error})."));
                return;
            }

            if (query.TryGetValue("code", out var code) && code.Length > 0)
            {
                await LoopbackHttp.WriteResponseAsync(stream, 200, Page("You are signed in", "You can close this tab and go back to Grably."), "text/html; charset=utf-8", cancellationToken: limit.Token);
                result.TrySetResult(code);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // A browser that went away mid-request; the next connection may still bring the code.
        }
    }

    private async Task<GoogleTokens> TokenRequestAsync(Dictionary<string, string> form, bool requireScope, CancellationToken cancellationToken)
    {
        form["client_id"] = client.Id;
        form["client_secret"] = client.Secret;
        JsonNode? json;
        HttpStatusCode status;
        try
        {
            using var response = await http.PostAsync(endpoints.Token, new FormUrlEncodedContent(form), cancellationToken);
            status = response.StatusCode;
            json = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (HttpRequestException ex)
        {
            throw new YouTubeException(YouTubeProblem.Network, "Grably could not reach Google. Check the internet connection and try again.", ex);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new YouTubeException(YouTubeProblem.Other, "Google sent a reply Grably could not read. Try again.", ex);
        }

        if (json?["error"]?.GetValue<string>() is { } error)
        {
            logger.LogWarning("Google refused the token request ({Status} {Error})", (int)status, error);
            throw error is "invalid_grant" or "unauthorized_client"
                ? new YouTubeException(YouTubeProblem.SignInNeeded, "The YouTube sign-in has expired or was removed. Sign in again.")
                : new YouTubeException(YouTubeProblem.Other, $"Google refused the sign-in ({error}).");
        }

        if (json?["access_token"]?.GetValue<string>() is not { Length: > 0 } accessToken)
        {
            throw new YouTubeException(YouTubeProblem.Other, "Google sent a reply Grably could not read. Try again.");
        }

        // With granular consent the user can leave the YouTube box unticked; Grably can do nothing without it.
        if (requireScope && json["scope"]?.GetValue<string>() is { } scopes && !scopes.Split(' ').Contains(Scope))
        {
            throw new YouTubeException(YouTubeProblem.Cancelled, "Grably needs permission to manage your YouTube live streams. Sign in again and allow it.");
        }

        var seconds = json["expires_in"]?.GetValue<int>() ?? 3600;
        return new GoogleTokens(accessToken, _time.GetUtcNow().AddSeconds(seconds), json["refresh_token"]?.GetValue<string>());
    }

    private static string Page(string title, string text) =>
        $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Grably</title></head>"
        + "<body style=\"font-family:'Segoe UI',sans-serif;margin:64px auto;max-width:480px;text-align:center\">"
        + $"<h1 style=\"font-weight:600\">{WebUtility.HtmlEncode(title)}</h1><p>{WebUtility.HtmlEncode(text)}</p></body></html>";

    private static string RandomText(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
