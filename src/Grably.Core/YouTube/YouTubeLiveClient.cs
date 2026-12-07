using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Grably.Core.YouTube;

/// <summary>
/// The few YouTube Data API calls that going live needs: the channel, a reusable stream (the ingest address and
/// key), a broadcast for each time Grably goes live, bound to that stream, its status while live, and ending it.
/// Bodies, tokens and stream keys are never logged; only which call was made and Google's status code.
/// </summary>
/// <param name="accessToken">An access token; true asks for a fresh one (the API said the last one was refused).</param>
public sealed class YouTubeLiveClient(
    HttpClient http, GoogleEndpoints endpoints, Func<bool, CancellationToken, Task<string>> accessToken, ILogger logger, TimeProvider? time = null)
{
    /// <summary>The title of the stream (the ingest key) Grably creates once and reuses for every broadcast.</summary>
    public const string StreamTitle = "Grably";

    /// <summary>YouTube's limit for a broadcast title.</summary>
    public const int MaxTitleLength = 100;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Why a broadcast title cannot be used, or null when it is fine.</summary>
    public static string? TitleProblem(string? title)
    {
        title = title?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            return "Give the stream a title.";
        }

        if (title.Length > MaxTitleLength)
        {
            return $"A YouTube title has at most {MaxTitleLength} characters.";
        }

        return title.Contains('<', StringComparison.Ordinal) || title.Contains('>', StringComparison.Ordinal)
            ? "YouTube does not allow < or > in a title."
            : null;
    }

    /// <summary>The channel of the account signed in to.</summary>
    public async Task<YouTubeChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        var json = await SendAsync(HttpMethod.Get, "channels?part=snippet&mine=true", null, "channels.list", cancellationToken);
        if (json["items"]?.AsArray().FirstOrDefault() is not { } channel)
        {
            throw new YouTubeException(
                YouTubeProblem.NoChannel,
                "This Google account has no YouTube channel. Create one on youtube.com, then sign in again.");
        }

        return new YouTubeChannel(Text(channel["id"]), Text(channel["snippet"]?["title"]));
    }

    /// <summary>
    /// A new broadcast that starts by itself when the stream arrives and ends when it stops, bound to Grably's
    /// stream. Nothing is left behind when it fails half way.
    /// </summary>
    public async Task<YouTubeBroadcast> CreateBroadcastAsync(string title, BroadcastPrivacy privacy, bool madeForKids, CancellationToken cancellationToken)
    {
        if (TitleProblem(title) is { } problem)
        {
            throw new YouTubeException(YouTubeProblem.Other, problem);
        }

        var (streamId, server, key) = await FindOrCreateStreamAsync(cancellationToken);
        var body = new JsonObject
        {
            ["snippet"] = new JsonObject
            {
                ["title"] = title.Trim(),
                ["scheduledStartTime"] = _time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            },
            ["status"] = new JsonObject
            {
                ["privacyStatus"] = privacy.ToString().ToLowerInvariant(),
                ["selfDeclaredMadeForKids"] = madeForKids,
            },
            ["contentDetails"] = new JsonObject
            {
                // Live as soon as YouTube receives the stream, over when it stops: no "Go live" click in Studio.
                ["enableAutoStart"] = true,
                ["enableAutoStop"] = true,
            },
        };
        var created = await SendAsync(HttpMethod.Post, "liveBroadcasts?part=snippet,status,contentDetails", body, "liveBroadcasts.insert", cancellationToken);
        var id = Text(created["id"]);
        if (id.Length == 0)
        {
            throw new YouTubeException(YouTubeProblem.Other, "YouTube did not create the broadcast. Try again.");
        }

        try
        {
            await SendAsync(
                HttpMethod.Post,
                $"liveBroadcasts/bind?part=id,contentDetails&id={Uri.EscapeDataString(id)}&streamId={Uri.EscapeDataString(streamId)}",
                null,
                "liveBroadcasts.bind",
                cancellationToken);
        }
        catch
        {
            await DeleteQuietlyAsync(id);
            throw;
        }

        logger.LogInformation("YouTube broadcast {Broadcast} created ({Privacy}) on stream {Stream}", id, privacy, streamId);
        return new YouTubeBroadcast(id, streamId, server, key, title.Trim());
    }

    /// <summary>The broadcast's life-cycle status and, with <paramref name="withStream"/>, whether YouTube is receiving its stream.</summary>
    /// <param name="withStream">Also ask about the stream: one more API unit of the daily quota.</param>
    public async Task<BroadcastStatus> GetStatusAsync(YouTubeBroadcast broadcast, CancellationToken cancellationToken, bool withStream = true)
    {
        var json = await SendAsync(HttpMethod.Get, $"liveBroadcasts?part=status&id={Uri.EscapeDataString(broadcast.Id)}", null, "liveBroadcasts.list", cancellationToken);
        if (json["items"]?.AsArray().FirstOrDefault() is not { } item)
        {
            return new BroadcastStatus("revoked", null); // deleted in Studio
        }

        var lifeCycle = Text(item["status"]?["lifeCycleStatus"]);
        if (!withStream)
        {
            return new BroadcastStatus(lifeCycle, null);
        }

        var streams = await SendAsync(HttpMethod.Get, $"liveStreams?part=status&id={Uri.EscapeDataString(broadcast.StreamId)}", null, "liveStreams.list", cancellationToken);
        var streamStatus = streams["items"]?.AsArray().FirstOrDefault()?["status"]?["streamStatus"]?.GetValue<string>();
        return new BroadcastStatus(lifeCycle, streamStatus);
    }

    /// <summary>
    /// Ends the broadcast. One that never went live is deleted instead, so a failed start leaves nothing in the
    /// channel. Errors are thrown (the caller logs them; the broadcast also ends by itself when the stream stops).
    /// </summary>
    public async Task EndAsync(YouTubeBroadcast broadcast, CancellationToken cancellationToken)
    {
        var status = await GetStatusAsync(broadcast, cancellationToken, withStream: false);
        if (status.IsOver)
        {
            logger.LogInformation("YouTube broadcast {Broadcast} had already ended ({Status})", broadcast.Id, status.LifeCycle);
            return;
        }

        if (status.LifeCycle is "live" or "liveStarting" or "testing")
        {
            try
            {
                await SendAsync(
                    HttpMethod.Post,
                    $"liveBroadcasts/transition?part=status&broadcastStatus=complete&id={Uri.EscapeDataString(broadcast.Id)}",
                    null,
                    "liveBroadcasts.transition",
                    cancellationToken);
                logger.LogInformation("YouTube broadcast {Broadcast} completed", broadcast.Id);
                return;
            }
            catch (YouTubeException ex) when (ex.Problem == YouTubeProblem.Other)
            {
                // Auto-stop may have ended it a moment ago (redundantTransition) or it is between states: check once more.
                if ((await GetStatusAsync(broadcast, cancellationToken, withStream: false)).IsOver)
                {
                    return;
                }

                throw;
            }
        }

        await DeleteAsync(broadcast.Id, cancellationToken);
        logger.LogInformation("YouTube broadcast {Broadcast} never went live and was deleted", broadcast.Id);
    }

    public Task DeleteAsync(string broadcastId, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Delete, $"liveBroadcasts?id={Uri.EscapeDataString(broadcastId)}", null, "liveBroadcasts.delete", cancellationToken);

    private async Task DeleteQuietlyAsync(string broadcastId)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await DeleteAsync(broadcastId, limit.Token);
        }
        catch (Exception ex) when (ex is YouTubeException or OperationCanceledException)
        {
            logger.LogWarning("A half-made YouTube broadcast could not be deleted ({Error})", ex.GetType().Name);
        }
    }

    /// <summary>Grably's own reusable stream, created the first time.</summary>
    private async Task<(string Id, string Server, string Key)> FindOrCreateStreamAsync(CancellationToken cancellationToken)
    {
        var list = await SendAsync(HttpMethod.Get, "liveStreams?part=snippet,cdn,contentDetails&mine=true&maxResults=50", null, "liveStreams.list", cancellationToken);
        var stream = list["items"]?.AsArray().FirstOrDefault(s =>
            s?["snippet"]?["title"]?.GetValue<string>() == StreamTitle
            && s["cdn"]?["ingestionType"]?.GetValue<string>() == "rtmp"
            && s["contentDetails"]?["isReusable"]?.GetValue<bool>() != false
            && Ingest(s) is not null);
        if (stream is null)
        {
            var body = new JsonObject
            {
                ["snippet"] = new JsonObject { ["title"] = StreamTitle, ["description"] = "Created by Grably for going live." },
                ["cdn"] = new JsonObject { ["ingestionType"] = "rtmp", ["resolution"] = "variable", ["frameRate"] = "variable" },
                ["contentDetails"] = new JsonObject { ["isReusable"] = true },
            };
            stream = await SendAsync(HttpMethod.Post, "liveStreams?part=snippet,cdn,contentDetails,status", body, "liveStreams.insert", cancellationToken);
            logger.LogInformation("YouTube stream {Stream} created for Grably", Text(stream["id"]));
        }

        var (server, key) = Ingest(stream) ?? throw new YouTubeException(YouTubeProblem.Other, "YouTube did not give an address to stream to. Try again.");
        return (Text(stream["id"]), server, key);
    }

    /// <summary>The secure ingest address (falling back to plain RTMP) and the stream name, the key.</summary>
    private static (string Server, string Key)? Ingest(JsonNode? stream)
    {
        var info = stream?["cdn"]?["ingestionInfo"];
        var server = info?["rtmpsIngestionAddress"]?.GetValue<string>() is { Length: > 0 } secure ? secure : info?["ingestionAddress"]?.GetValue<string>();
        var key = info?["streamName"]?.GetValue<string>();
        return string.IsNullOrEmpty(server) || string.IsNullOrEmpty(key) ? null : (server, key);
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string relative, JsonNode? body, string operation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await accessToken(attempt > 0, cancellationToken);
            using var request = new HttpRequestMessage(method, new Uri(endpoints.Api, relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
            {
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            }

            HttpStatusCode status;
            string text;
            try
            {
                using var response = await http.SendAsync(request, cancellationToken);
                status = response.StatusCode;
                text = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning("YouTube {Operation} could not be sent ({Error})", operation, ex.GetType().Name);
                throw new YouTubeException(YouTubeProblem.Network, "Grably could not reach YouTube. Check the internet connection and try again.", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("YouTube {Operation} timed out", operation);
                throw new YouTubeException(YouTubeProblem.Network, "YouTube did not answer in time. Try again.", ex);
            }

            logger.LogDebug("YouTube {Operation}: {Status}", operation, (int)status);
            if (status == HttpStatusCode.Unauthorized && attempt == 0)
            {
                continue; // the access token expired early or was revoked: one more try with a fresh one
            }

            if ((int)status is >= 200 and < 300)
            {
                try
                {
                    return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) ?? new JsonObject();
                }
                catch (System.Text.Json.JsonException ex)
                {
                    logger.LogWarning("YouTube {Operation} sent a reply that is not JSON", operation);
                    throw new YouTubeException(YouTubeProblem.Other, "YouTube sent a reply Grably could not read. Try again.", ex);
                }
            }

            throw Failure(status, text, operation);
        }
    }

    private YouTubeException Failure(HttpStatusCode status, string text, string operation)
    {
        string? reason = null;
        string? message = null;
        try
        {
            var error = JsonNode.Parse(text)?["error"];
            reason = error?["errors"]?.AsArray().FirstOrDefault()?["reason"]?.GetValue<string>();
            message = error?["message"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            // Not Google's error format (a proxy page): the status code still says enough.
        }

        logger.LogWarning("YouTube {Operation} failed: {Status} {Reason}", operation, (int)status, reason ?? "(no reason)");
        return reason switch
        {
            "liveStreamingNotEnabled" or "livePermissionBlocked" or "insufficientLivePermissions" => new YouTubeException(
                YouTubeProblem.LiveStreamingNotEnabled,
                "Live streaming is not turned on for this YouTube channel. Turn it on in YouTube Studio (Create > Go live); "
                + "the first time, YouTube can take up to 24 hours."),
            "quotaExceeded" or "rateLimitExceeded" or "userRateLimitExceeded" or "dailyLimitExceeded" => new YouTubeException(
                YouTubeProblem.Quota,
                "YouTube's daily limit for Grably has been reached. Try again later, or use a stream key (Settings > Live streaming)."),
            "insufficientPermissions" or "forbidden" when status == HttpStatusCode.Forbidden && operation == "channels.list" => new YouTubeException(
                YouTubeProblem.SignInNeeded, "Grably needs permission to manage your YouTube live streams. Sign in again and allow it."),
            _ when status == HttpStatusCode.Unauthorized => new YouTubeException(
                YouTubeProblem.SignInNeeded, "The YouTube sign-in has expired or was removed. Sign in again."),
            _ => new YouTubeException(
                YouTubeProblem.Other,
                message is { Length: > 0 } ? $"YouTube refused the request: {message}" : $"YouTube refused the request ({(int)status})."),
        };
    }

    /// <summary>A string value, or empty when it is missing or not a string (YouTube changed its reply).</summary>
    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;
}
