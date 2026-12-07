using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Grably.Core.YouTube;

namespace Grably.DevCli;

/// <summary>
/// A local stand-in for Google's sign-in and the YouTube Live API calls Grably makes, so going live with a YouTube
/// account can be checked without a Google account. It checks what Google would (PKCE, tokens, expiry), hands out
/// an RTMP address on this PC as the ingest, and reports a broadcast as live after a few status checks. It speaks
/// HTTP on 127.0.0.1 only.
/// </summary>
internal sealed class FakeGoogle : IDisposable
{
    public const string ChannelId = "UCgrablyFakeChannel";
    public const string ChannelTitle = "Grably Test Channel";
    public const string RefreshToken = "fake-refresh-token-91c2d7";
    public const string Code = "fake-code-3e8a";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _accessTokens = [];
    private readonly Dictionary<string, (string LifeCycle, string? StreamId, int Polls)> _broadcasts = [];
    private readonly string _ingest;
    private readonly string _streamKey;
    private readonly TimeSpan _tokenLife;
    private readonly int _pollsUntilLive;
    private readonly string? _logFile;
    private string? _challenge;
    private bool _revoked;
    private bool _streamCreated;
    private int _next;

    /// <param name="ingest">The RTMP address handed out as the stream's ingest.</param>
    /// <param name="streamKey">The stream name handed out with it (the key).</param>
    /// <param name="tokenLife">How long an access token works (short, to make Grably refresh).</param>
    /// <param name="pollsUntilLive">Status checks a bound broadcast answers before it goes live.</param>
    /// <param name="logFile">Every call is also appended here, for the end-to-end script.</param>
    public FakeGoogle(int port, string ingest, string streamKey, TimeSpan tokenLife, int pollsUntilLive, string? logFile = null)
    {
        _ingest = ingest;
        _streamKey = streamKey;
        _tokenLife = tokenLife;
        _pollsUntilLive = pollsUntilLive;
        _logFile = logFile;
        _listener = LoopbackHttp.StartListener(port);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    public Uri Root => new($"http://127.0.0.1:{Port}/");

    /// <summary>"METHOD path" of every call (refresh and code exchanges are "POST /token refresh_token" and so on).</summary>
    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_lock)
            {
                return [.. _calls];
            }
        }
    }

    private readonly List<string> _calls = [];

    /// <summary>The sign-in's code came with the verifier of the challenge it was asked with.</summary>
    public bool PkceMatched { get; private set; }

    public int Refreshes { get; private set; }

    public bool Revoked => _revoked;

    public IReadOnlyDictionary<string, string> BroadcastStates
    {
        get
        {
            lock (_lock)
            {
                return _broadcasts.ToDictionary(b => b.Key, b => b.Value.LifeCycle);
            }
        }
    }

    public IReadOnlyList<string> DeletedBroadcasts
    {
        get
        {
            lock (_lock)
            {
                return [.. _deleted];
            }
        }
    }

    private readonly List<string> _deleted = [];

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient connection;
            try
            {
                connection = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using var _ = connection;
                try
                {
                    var stream = connection.GetStream();
                    if (await LoopbackHttp.ReadRequestAsync(stream, _stop.Token) is { } request)
                    {
                        var (status, body, location) = Answer(request);
                        await LoopbackHttp.WriteResponseAsync(stream, status, body, "application/json; charset=utf-8", location, _stop.Token);
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                {
                }
            });
        }
    }

    private (int Status, string Body, string? Location) Answer(LoopbackRequest request)
    {
        lock (_lock)
        {
            var form = request.Form;
            var call = $"{request.Method} {request.Path}" + (request.Path == "/token" ? $" {form.GetValueOrDefault("grant_type")}" : string.Empty)
                + (request.Path.EndsWith("/transition", StringComparison.Ordinal) ? $" {request.Query.GetValueOrDefault("broadcastStatus")}" : string.Empty);
            _calls.Add(call);
            if (_logFile is not null)
            {
                File.AppendAllText(_logFile, call + Environment.NewLine);
            }

            return request.Path switch
            {
                "/o/oauth2/v2/auth" => Authorize(request.Query),
                "/token" => Token(form),
                "/revoke" => Revoke(form),
                _ when request.Path.StartsWith("/youtube/v3/", StringComparison.Ordinal) => Api(request),
                _ => (404, Error(404, "notFound"), null),
            };
        }
    }

    /// <summary>The user "signs in" at once: the browser is sent back with a code, as Google does.</summary>
    private (int, string, string?) Authorize(IReadOnlyDictionary<string, string> query)
    {
        if (query.GetValueOrDefault("code_challenge_method") != "S256" || query.GetValueOrDefault("client_id") is not { Length: > 0 }
            || query.GetValueOrDefault("redirect_uri") is not { } redirect || !redirect.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
        {
            return (400, Error(400, "invalid_request"), null);
        }

        _challenge = query.GetValueOrDefault("code_challenge");
        var back = $"{redirect}?state={Uri.EscapeDataString(query.GetValueOrDefault("state") ?? string.Empty)}&code={Code}&scope={Uri.EscapeDataString(GoogleOAuth.Scope)}";
        return (302, string.Empty, back);
    }

    private (int, string, string?) Token(IReadOnlyDictionary<string, string> form)
    {
        if (form.GetValueOrDefault("client_secret") is not { Length: > 0 })
        {
            return (401, """{ "error": "invalid_client" }""", null);
        }

        switch (form.GetValueOrDefault("grant_type"))
        {
            case "authorization_code":
                PkceMatched = form.GetValueOrDefault("code") == Code && _challenge is not null
                    && Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(form.GetValueOrDefault("code_verifier") ?? string.Empty))) == _challenge;
                if (!PkceMatched)
                {
                    return (400, """{ "error": "invalid_grant" }""", null);
                }

                _revoked = false;
                return (200, TokenReply(withRefresh: true), null);
            case "refresh_token" when form.GetValueOrDefault("refresh_token") == RefreshToken && !_revoked:
                Refreshes++;
                return (200, TokenReply(withRefresh: false), null);
            default:
                return (400, """{ "error": "invalid_grant", "error_description": "Token has been expired or revoked." }""", null);
        }
    }

    private (int, string, string?) Revoke(IReadOnlyDictionary<string, string> form)
    {
        if (form.GetValueOrDefault("token") == RefreshToken)
        {
            _revoked = true;
            _accessTokens.Clear();
        }

        return (200, "{}", null);
    }

    private string TokenReply(bool withRefresh)
    {
        var token = $"fake-access-{++_next}-{Guid.NewGuid():N}";
        _accessTokens[token] = DateTimeOffset.UtcNow + _tokenLife;
        var reply = new JsonObject
        {
            ["access_token"] = token,
            ["expires_in"] = (int)Math.Ceiling(_tokenLife.TotalSeconds),
            ["scope"] = GoogleOAuth.Scope,
            ["token_type"] = "Bearer",
        };
        if (withRefresh)
        {
            reply["refresh_token"] = RefreshToken;
        }

        return reply.ToJsonString();
    }

    private (int, string, string?) Api(LoopbackRequest request)
    {
        var bearer = request.Headers.GetValueOrDefault("Authorization")?.Replace("Bearer ", string.Empty, StringComparison.Ordinal);
        if (bearer is null || !_accessTokens.TryGetValue(bearer, out var expires) || expires < DateTimeOffset.UtcNow)
        {
            return (401, Error(401, "authError", "Invalid Credentials"), null);
        }

        var query = request.Query;
        var id = query.GetValueOrDefault("id");
        switch ((request.Method, request.Path))
        {
            case ("GET", "/youtube/v3/channels"):
                return Ok(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = ChannelId, ["snippet"] = new JsonObject { ["title"] = ChannelTitle } }) });
            case ("GET", "/youtube/v3/liveStreams") when id is not null:
                var receiving = _broadcasts.Values.Any(b => b.StreamId == id && b.Polls > 0);
                return Ok(Items(new JsonObject { ["id"] = id, ["status"] = new JsonObject { ["streamStatus"] = receiving ? "active" : "inactive" } }));
            case ("GET", "/youtube/v3/liveStreams"):
                return Ok(_streamCreated ? Items(Stream()) : new JsonObject { ["items"] = new JsonArray() });
            case ("POST", "/youtube/v3/liveStreams"):
                _streamCreated = true;
                return Ok(Stream());
            case ("POST", "/youtube/v3/liveBroadcasts"):
                var created = $"fakeBroadcast{++_next}";
                _broadcasts[created] = ("created", null, 0);
                return Ok(new JsonObject { ["id"] = created, ["status"] = new JsonObject { ["lifeCycleStatus"] = "created" } });
            case ("POST", "/youtube/v3/liveBroadcasts/bind") when id is not null && _broadcasts.TryGetValue(id, out var bound):
                _broadcasts[id] = ("ready", query.GetValueOrDefault("streamId"), bound.Polls);
                return Ok(new JsonObject { ["id"] = id });
            case ("GET", "/youtube/v3/liveBroadcasts") when id is not null && _broadcasts.TryGetValue(id, out var polled):
                var polls = polled.Polls + 1;
                var lifeCycle = polled.LifeCycle == "ready" && polls > _pollsUntilLive ? "live" : polled.LifeCycle;
                _broadcasts[id] = (lifeCycle, polled.StreamId, polls);
                return Ok(Items(new JsonObject { ["id"] = id, ["status"] = new JsonObject { ["lifeCycleStatus"] = lifeCycle } }));
            case ("GET", "/youtube/v3/liveBroadcasts"):
                return Ok(new JsonObject { ["items"] = new JsonArray() });
            case ("POST", "/youtube/v3/liveBroadcasts/transition") when id is not null && _broadcasts.TryGetValue(id, out var ending):
                if (ending.LifeCycle != "live" || query.GetValueOrDefault("broadcastStatus") != "complete")
                {
                    return (403, Error(403, "invalidTransition"), null);
                }

                _broadcasts[id] = ("complete", ending.StreamId, ending.Polls);
                return Ok(new JsonObject { ["id"] = id });
            case ("DELETE", "/youtube/v3/liveBroadcasts") when id is not null && _broadcasts.Remove(id):
                _deleted.Add(id);
                return (204, string.Empty, null);
            default:
                return (404, Error(404, "notFound"), null);
        }
    }

    private JsonObject Stream() => new()
    {
        ["id"] = "fakeStream1",
        ["snippet"] = new JsonObject { ["title"] = YouTubeLiveClient.StreamTitle },
        ["contentDetails"] = new JsonObject { ["isReusable"] = true },
        ["cdn"] = new JsonObject
        {
            ["ingestionType"] = "rtmp",
            ["ingestionInfo"] = new JsonObject { ["rtmpsIngestionAddress"] = _ingest, ["ingestionAddress"] = _ingest, ["streamName"] = _streamKey },
        },
    };

    private static JsonObject Items(JsonObject item) => new() { ["items"] = new JsonArray(item) };

    private static (int, string, string?) Ok(JsonObject body) => (200, body.ToJsonString(), null);

    private static string Error(int code, string reason, string? message = null) =>
        new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message ?? reason,
                ["errors"] = new JsonArray(new JsonObject { ["reason"] = reason }),
            },
        }.ToJsonString();

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>grably-dev fake-youtube: serves until Ctrl+C, the process is stopped, or --seconds pass.</summary>
    public static int Serve(string[] args)
    {
        var port = int.Parse(Option(args, "--port") ?? "0", CultureInfo.InvariantCulture);
        var rtmpPort = int.Parse(Option(args, "--rtmp-port") ?? throw new ArgumentException("--rtmp-port is needed."), CultureInfo.InvariantCulture);
        var key = Option(args, "--key") ?? "fake-youtube-key";
        using var fake = new FakeGoogle(
            port, $"rtmp://127.0.0.1:{rtmpPort}/live", key, TimeSpan.FromMinutes(60),
            int.Parse(Option(args, "--live-after") ?? "2", CultureInfo.InvariantCulture), Option(args, "--log"));
        Console.WriteLine($"READY {fake.Root}");
        using var done = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            done.Set();
        };
        var seconds = Option(args, "--seconds") is { } limit ? double.Parse(limit, CultureInfo.InvariantCulture) : -1;
        done.Wait(seconds < 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(seconds));
        return 0;
    }

    private static string? Option(string[] args, string name) =>
        Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}
