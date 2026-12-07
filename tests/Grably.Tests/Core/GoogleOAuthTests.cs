using System.Net;
using System.Net.Http;
using Grably.Core.YouTube;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.Core;

public sealed class GoogleOAuthTests
{
    private static readonly GoogleClient Client = new("client-id", "client-secret");
    private static readonly GoogleEndpoints Endpoints = GoogleEndpoints.At(new Uri("http://google.test/"));

    private static string TokenReply(string scope = GoogleOAuth.Scope) =>
        $$"""{ "access_token": "access-1", "expires_in": 3599, "refresh_token": "refresh-1", "scope": "{{scope}}", "token_type": "Bearer" }""";

    [Fact]
    public void The_pkce_challenge_is_the_s256_of_the_verifier()
    {
        // RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", GoogleOAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

        var (verifier, challenge) = GoogleOAuth.NewPkce();
        Assert.InRange(verifier.Length, 43, 128);
        Assert.Equal(GoogleOAuth.Challenge(verifier), challenge);
    }

    [Fact]
    public void The_sign_in_page_asks_for_youtube_offline_access_and_an_account_choice()
    {
        var oauth = new GoogleOAuth(new HttpClient(), Endpoints, Client, NullLogger.Instance);

        var query = LoopbackRequest.ParseForm(oauth.AuthorizeUrl("http://127.0.0.1:5000/", "the-challenge", "the-state").Query.TrimStart('?'));

        Assert.Equal("client-id", query["client_id"]);
        Assert.Equal("http://127.0.0.1:5000/", query["redirect_uri"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal(GoogleOAuth.Scope, query["scope"]);
        Assert.Equal("the-challenge", query["code_challenge"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("the-state", query["state"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Contains("select_account", query["prompt"], StringComparison.Ordinal);
        Assert.False(query.ContainsKey("client_secret"));
    }

    [Fact]
    public async Task Signing_in_exchanges_the_code_from_the_browser_with_the_pkce_verifier()
    {
        var google = new StubHttpHandler((_, _) => (HttpStatusCode.OK, TokenReply()));
        var oauth = new GoogleOAuth(new HttpClient(google), Endpoints, Client, NullLogger.Instance);
        string? challenge = null;

        var tokens = await oauth.SignInAsync(
            uri =>
            {
                var query = LoopbackRequest.ParseForm(uri.Query.TrimStart('?'));
                challenge = query["code_challenge"];
                _ = BrowserReturnsAsync(query["redirect_uri"], $"code=the-code&state={query["state"]}&scope={Uri.EscapeDataString(GoogleOAuth.Scope)}");
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("access-1", tokens.AccessToken);
        Assert.Equal("refresh-1", tokens.RefreshToken);
        var exchange = LoopbackRequest.ParseForm(Assert.Single(google.Requests).Body);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.Equal("the-code", exchange["code"]);
        Assert.Equal("client-secret", exchange["client_secret"]);
        Assert.Equal(challenge, GoogleOAuth.Challenge(exchange["code_verifier"]));
        Assert.StartsWith("http://127.0.0.1:", exchange["redirect_uri"], StringComparison.Ordinal);
        Assert.DoesNotContain("refresh-1", tokens.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_with_another_state_is_ignored_and_the_real_one_still_signs_in()
    {
        var google = new StubHttpHandler((_, _) => (HttpStatusCode.OK, TokenReply()));
        var oauth = new GoogleOAuth(new HttpClient(google), Endpoints, Client, NullLogger.Instance);
        HttpStatusCode? forged = null;

        var tokens = await oauth.SignInAsync(
            uri =>
            {
                var query = LoopbackRequest.ParseForm(uri.Query.TrimStart('?'));
                _ = Task.Run(async () =>
                {
                    forged = await BrowserReturnsAsync(query["redirect_uri"], "code=evil&state=not-ours");
                    await BrowserReturnsAsync(query["redirect_uri"], $"code=the-code&state={query["state"]}");
                });
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, forged);
        Assert.Equal("the-code", LoopbackRequest.ParseForm(Assert.Single(google.Requests).Body)["code"]);
        Assert.Equal("refresh-1", tokens.RefreshToken);
    }

    [Fact]
    public async Task Refusing_access_in_the_browser_ends_the_sign_in_as_cancelled()
    {
        var google = new StubHttpHandler((_, _) => (HttpStatusCode.OK, TokenReply()));
        var oauth = new GoogleOAuth(new HttpClient(google), Endpoints, Client, NullLogger.Instance);

        var error = await Assert.ThrowsAsync<YouTubeException>(() => oauth.SignInAsync(
            uri =>
            {
                var query = LoopbackRequest.ParseForm(uri.Query.TrimStart('?'));
                _ = BrowserReturnsAsync(query["redirect_uri"], $"error=access_denied&state={query["state"]}");
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeProblem.Cancelled, error.Problem);
        Assert.Empty(google.Requests);
    }

    [Fact]
    public async Task Unticking_the_youtube_permission_is_refused()
    {
        var google = new StubHttpHandler((_, _) => (HttpStatusCode.OK, TokenReply(scope: "openid")));
        var oauth = new GoogleOAuth(new HttpClient(google), Endpoints, Client, NullLogger.Instance);

        var error = await Assert.ThrowsAsync<YouTubeException>(() => oauth.SignInAsync(
            uri =>
            {
                var query = LoopbackRequest.ParseForm(uri.Query.TrimStart('?'));
                _ = BrowserReturnsAsync(query["redirect_uri"], $"code=c&state={query["state"]}");
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeProblem.Cancelled, error.Problem);
    }

    [Fact]
    public async Task A_revoked_refresh_token_means_signing_in_again()
    {
        var google = new StubHttpHandler((_, _) => (HttpStatusCode.BadRequest, """{ "error": "invalid_grant", "error_description": "Token has been expired or revoked." }"""));
        var oauth = new GoogleOAuth(new HttpClient(google), Endpoints, Client, NullLogger.Instance);

        var error = await Assert.ThrowsAsync<YouTubeException>(() => oauth.RefreshAsync("refresh-1", TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeProblem.SignInNeeded, error.Problem);
        var form = LoopbackRequest.ParseForm(Assert.Single(google.Requests).Body);
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal("refresh-1", form["refresh_token"]);
    }

    [Fact]
    public async Task Refreshing_gives_a_new_access_token_with_its_expiry()
    {
        var now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var google = new StubHttpHandler((_, _) => (HttpStatusCode.OK, """{ "access_token": "access-2", "expires_in": 3600 }"""));
        var oauth = new GoogleOAuth(new HttpClient(google), Endpoints, Client, NullLogger.Instance, new FixedTime(now));

        var tokens = await oauth.RefreshAsync("refresh-1", TestContext.Current.CancellationToken);

        Assert.Equal("access-2", tokens.AccessToken);
        Assert.Equal(now.AddHours(1), tokens.ExpiresAt);
        Assert.Null(tokens.RefreshToken);
    }

    /// <summary>What the browser does when Google sends it back: a GET to the loopback address.</summary>
    private static async Task<HttpStatusCode> BrowserReturnsAsync(string redirect, string query)
    {
        using var browser = new HttpClient();
        using var response = await browser.GetAsync(new Uri($"{redirect}?{query}"));
        return response.StatusCode;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
