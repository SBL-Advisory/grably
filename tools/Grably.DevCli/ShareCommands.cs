using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Grably.Core.Sharing;
using Grably.Core.YouTube;
using static Grably.DevCli.RecordingCommands;
using static Grably.DevCli.StreamCommands;

namespace Grably.DevCli;

/// <summary>
/// grably-dev upload-test: uploads with Grably's custom uploader to a server on 127.0.0.1 and checks what arrived: a
/// form with its fields, a raw body, headers and query values, the link read by JSON path and by regex, the
/// messages for a refusal, a reply without a link and a server that is not there, and that no token or link is in
/// anything logged.
/// </summary>
internal static class ShareCommands
{
    // Made-up secrets and links: none may appear in a log line.
    private const string Token = "grably-upload-token-71c2";
    private const string FormSecret = "grably-form-secret-93ad";
    private const string QuerySecret = "grably-query-secret-4e10";
    private const string LinkId = "grably-link-0f5e";
    private const string FileText = "GRABLY-UPLOAD-TEST-FILE";

    public static int UploadTest(string[] args)
    {
        using var server = new UploadServer();
        var logger = new CapturingLogger();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var root = $"http://127.0.0.1:{server.Port}";
        var failures = 0;

        // A form, as most image hosts take it, with the link in a JSON reply.
        var form = new UploaderConfig
        {
            RequestUrl = $"{root}/form?sig={QuerySecret}",
            FileFormName = "image",
            Parameters = { ["name"] = "{filename}" },
            Headers = { ["Authorization"] = $"Bearer {Token}" },
            Arguments = { ["key"] = FormSecret },
            Url = "{json:data.files[0].url}",
            DeletionUrl = "{json:data.files[0].delete}",
        };
        var result = Upload(form, http, logger, "shot 1.png");
        var formRequest = server.Last("/form");
        failures += Check(result?.Url == $"https://share.example/i/{LinkId}.png", "a form upload gave the link from the JSON reply");
        failures += Check(result?.DeletionUrl == $"https://share.example/d/{LinkId}", "and its deletion link");
        failures += Check(formRequest is { Method: "POST" }
            && formRequest.Headers.GetValueOrDefault("Authorization") == $"Bearer {Token}"
            && formRequest.Query.GetValueOrDefault("sig") == QuerySecret && formRequest.Query.GetValueOrDefault("name") == "shot 1.png",
            "the header and the query values arrived");
        failures += Check(formRequest is not null
            && formRequest.Headers.GetValueOrDefault("Content-Type", "").StartsWith("multipart/form-data", StringComparison.Ordinal)
            && formRequest.Body.Contains("name=image; filename=\"shot 1.png\"", StringComparison.Ordinal)
            && formRequest.Body.Contains(FileText, StringComparison.Ordinal)
            && formRequest.Body.Contains(FormSecret, StringComparison.Ordinal),
            "the file and the other field arrived in the form");

        // The file as the whole body with PUT, the link found with a regex in a text reply.
        var raw = new UploaderConfig
        {
            RequestUrl = $"{root}/raw",
            Method = "PUT",
            Body = UploadBody.Binary,
            Headers = { ["X-Api-Key"] = Token, ["Content-Type"] = "application/octet-stream" },
            Url = "{regex:Your link: (\\S+)|1}",
        };
        result = Upload(raw, http, logger, "clip.png");
        var rawRequest = server.Last("/raw");
        failures += Check(result?.Url == $"https://share.example/r/{LinkId}", "a raw upload gave the link found by the regex");
        failures += Check(rawRequest is { Method: "PUT", Body: FileText }
            && rawRequest.Headers.GetValueOrDefault("X-Api-Key") == Token
            && rawRequest.Headers.GetValueOrDefault("Content-Type") == "application/octet-stream",
            "the file was the whole body, with the uploader's content type and key");

        var refused = Failure(new UploaderConfig { RequestUrl = $"{root}/refuse", Url = "{json:link}", ErrorMessage = "{json:error.message}", Headers = { ["Authorization"] = Token } }, http, logger);
        failures += Check(refused is { Status: 401 } && refused.Message == "The upload failed: the server answered 401. Token expired",
            $"a refusal says the status and the server's reason ({refused?.Message})");

        var noLink = Failure(new UploaderConfig { RequestUrl = $"{root}/nolink", Url = "{json:link}" }, http, logger);
        failures += Check(noLink?.Message.Contains("no value at link", StringComparison.Ordinal) == true, $"a reply without the link says where it was looked for ({noLink?.Message})");

        var html = Failure(new UploaderConfig { RequestUrl = $"{root}/nolink", Url = "{response}" }, http, logger);
        failures += Check(html?.Message.Contains("no link was found", StringComparison.Ordinal) == true, $"a reply that is no link is not taken for one ({html?.Message})");

        var gone = Failure(new UploaderConfig { RequestUrl = $"http://127.0.0.1:{ClosedPort()}/up?sig={QuerySecret}" }, http, logger);
        failures += Check(gone?.Message.Contains("could not reach the server", StringComparison.Ordinal) == true && !gone.Message.Contains("127.0.0.1", StringComparison.Ordinal),
            $"a server that is not there is reported without its address ({gone?.Message})");

        var before = server.Requests.Count;
        var unsafeConfig = Failure(new UploaderConfig { RequestUrl = $"http://example.com/up" }, http, logger);
        failures += Check(unsafeConfig?.Message.Contains("https://", StringComparison.Ordinal) == true && server.Requests.Count == before,
            "plain http to another computer is refused before anything is sent");

        string[] secrets = [Token, FormSecret, QuerySecret, LinkId];
        var leaked = logger.Lines.Where(l => secrets.Any(s => l.Contains(s, StringComparison.Ordinal))).ToList();
        failures += Check(logger.Lines.Count > 0 && leaked.Count == 0,
            $"no token, field, query value or link is in the {logger.Lines.Count} log lines{(leaked.Count == 0 ? "" : $": {leaked[0]}")}");

        Console.WriteLine(failures == 0 ? "PASS upload-test" : $"FAIL upload-test ({failures} checks failed)");
        return failures == 0 ? 0 : 1;
    }

    private static UploadResult? Upload(UploaderConfig config, HttpClient http, CapturingLogger logger, string name)
    {
        try
        {
            using var file = new MemoryStream(Encoding.ASCII.GetBytes(FileText));
            return new CustomUploader(http, config, logger).UploadAsync(file, name, "image/png").GetAwaiter().GetResult();
        }
        catch (UploadException ex)
        {
            Console.WriteLine($"INFO upload failed: {ex.Message}");
            return null;
        }
    }

    private static UploadException? Failure(UploaderConfig config, HttpClient http, CapturingLogger logger)
    {
        try
        {
            using var file = new MemoryStream(Encoding.ASCII.GetBytes(FileText));
            new CustomUploader(http, config, logger).UploadAsync(file, "a.png", "image/png").GetAwaiter().GetResult();
            return null;
        }
        catch (UploadException ex)
        {
            return ex;
        }
    }

    /// <summary>A port nothing listens on: taken and released again.</summary>
    private static int ClosedPort()
    {
        var listener = LoopbackHttp.StartListener();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Answers each path as an upload service would, and keeps every request.</summary>
    private sealed class UploadServer : IDisposable
    {
        private readonly TcpListener _listener = LoopbackHttp.StartListener();
        private readonly CancellationTokenSource _stop = new();

        public UploadServer()
        {
            Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(ServeAsync);
        }

        public int Port { get; }

        public ConcurrentQueue<LoopbackRequest> Requests { get; } = new();

        public LoopbackRequest? Last(string path) => Requests.LastOrDefault(r => r.Path == path);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _stop.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    var stream = client.GetStream();
                    if (await LoopbackHttp.ReadRequestAsync(stream, _stop.Token) is not { } request)
                    {
                        continue;
                    }

                    Requests.Enqueue(request);
                    var (status, body, type) = request.Path switch
                    {
                        "/form" => (200, $$"""{ "data": { "files": [ { "url": "https://share.example/i/{{LinkId}}.png", "delete": "https://share.example/d/{{LinkId}}" } ] } }""", "application/json"),
                        "/raw" => (200, $"Uploaded.\nYour link: https://share.example/r/{LinkId}\n", "text/plain"),
                        "/refuse" => (401, """{ "error": { "message": "Token expired" } }""", "application/json"),
                        _ => (200, "<html><body>Thanks</body></html>", "text/html"),
                    };
                    await LoopbackHttp.WriteResponseAsync(stream, status, body, type, cancellationToken: _stop.Token);
                }
            }
        }
    }
}
