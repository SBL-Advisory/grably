using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Grably.Core.YouTube;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.Core;

public sealed class YouTubeLiveClientTests
{
    private const string GrablyStream = """
        { "items": [ { "id": "stream-1", "snippet": { "title": "Grably" }, "contentDetails": { "isReusable": true },
          "cdn": { "ingestionType": "rtmp", "ingestionInfo": {
            "ingestionAddress": "rtmp://a.rtmp.youtube.com/live2", "rtmpsIngestionAddress": "rtmps://a.rtmps.youtube.com/live2",
            "streamName": "abcd-efgh-ijkl-mnop" } } } ] }
        """;

    private static readonly GoogleEndpoints Endpoints = GoogleEndpoints.At(new Uri("http://google.test/"));

    private readonly List<bool> _tokenRequests = [];

    private YouTubeLiveClient Client(StubHttpHandler api) =>
        new(new HttpClient(api), Endpoints, (fresh, _) =>
        {
            _tokenRequests.Add(fresh);
            return Task.FromResult(fresh ? "fresh-token" : "token");
        }, NullLogger.Instance);

    [Theory]
    [InlineData("Live with Grably", null)]
    [InlineData("  ", "Give the stream a title.")]
    [InlineData("a < b", "YouTube does not allow < or > in a title.")]
    public void Titles_youtube_refuses_are_caught_before_asking(string title, string? problem) =>
        Assert.Equal(problem, YouTubeLiveClient.TitleProblem(title));

    [Fact]
    public void A_title_over_100_characters_is_refused() =>
        Assert.NotNull(YouTubeLiveClient.TitleProblem(new string('a', 101)));

    [Fact]
    public async Task A_broadcast_reuses_grablys_stream_and_is_bound_to_it()
    {
        var api = new StubHttpHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/youtube/v3/liveStreams" => (HttpStatusCode.OK, GrablyStream),
            "/youtube/v3/liveBroadcasts" => (HttpStatusCode.OK, """{ "id": "broadcast-1" }"""),
            "/youtube/v3/liveBroadcasts/bind" => (HttpStatusCode.OK, """{ "id": "broadcast-1" }"""),
            _ => (HttpStatusCode.NotFound, "{}"),
        });

        var broadcast = await Client(api).CreateBroadcastAsync(" My stream ", BroadcastPrivacy.Private, madeForKids: false, TestContext.Current.CancellationToken);

        Assert.Equal(new YouTubeBroadcast("broadcast-1", "stream-1", "rtmps://a.rtmps.youtube.com/live2", "abcd-efgh-ijkl-mnop", "My stream"), broadcast);
        Assert.Equal(["GET /youtube/v3/liveStreams", "POST /youtube/v3/liveBroadcasts", "POST /youtube/v3/liveBroadcasts/bind"], api.Calls);
        var insert = JsonNode.Parse(api.Requests[1].Body)!;
        Assert.Equal("My stream", insert["snippet"]!["title"]!.GetValue<string>());
        Assert.Equal("private", insert["status"]!["privacyStatus"]!.GetValue<string>());
        Assert.False(insert["status"]!["selfDeclaredMadeForKids"]!.GetValue<bool>());
        Assert.True(insert["contentDetails"]!["enableAutoStart"]!.GetValue<bool>());
        Assert.True(insert["contentDetails"]!["enableAutoStop"]!.GetValue<bool>());
        Assert.Contains("id=broadcast-1", api.Requests[2].PathAndQuery, StringComparison.Ordinal);
        Assert.Contains("streamId=stream-1", api.Requests[2].PathAndQuery, StringComparison.Ordinal);
        Assert.All(api.Requests, r => Assert.Equal("token", r.Authorization));
        Assert.DoesNotContain("abcd-efgh", broadcast.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Grablys_stream_is_created_the_first_time()
    {
        var api = new StubHttpHandler((request, _) => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/youtube/v3/liveStreams") => (HttpStatusCode.OK, """{ "items": [] }"""),
            ("POST", "/youtube/v3/liveStreams") => (HttpStatusCode.OK, JsonNode.Parse(GrablyStream)!["items"]![0]!.ToJsonString()),
            _ => (HttpStatusCode.OK, """{ "id": "broadcast-1" }"""),
        });

        var broadcast = await Client(api).CreateBroadcastAsync("Title", BroadcastPrivacy.Public, madeForKids: true, TestContext.Current.CancellationToken);

        Assert.Equal("stream-1", broadcast.StreamId);
        var created = JsonNode.Parse(api.Requests[1].Body)!;
        Assert.Equal(YouTubeLiveClient.StreamTitle, created["snippet"]!["title"]!.GetValue<string>());
        Assert.Equal("rtmp", created["cdn"]!["ingestionType"]!.GetValue<string>());
        Assert.True(created["contentDetails"]!["isReusable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_broadcast_that_cannot_be_bound_is_deleted()
    {
        var api = new StubHttpHandler((request, _) => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/youtube/v3/liveStreams") => (HttpStatusCode.OK, GrablyStream),
            ("POST", "/youtube/v3/liveBroadcasts") => (HttpStatusCode.OK, """{ "id": "broadcast-1" }"""),
            ("DELETE", "/youtube/v3/liveBroadcasts") => (HttpStatusCode.NoContent, string.Empty),
            _ => (HttpStatusCode.BadRequest, """{ "error": { "code": 400, "message": "Bad stream.", "errors": [ { "reason": "invalidStream" } ] } }"""),
        });

        var error = await Assert.ThrowsAsync<YouTubeException>(() =>
            Client(api).CreateBroadcastAsync("Title", BroadcastPrivacy.Unlisted, false, TestContext.Current.CancellationToken));

        Assert.Equal("YouTube refused the request: Bad stream.", error.Message);
        Assert.Equal("DELETE /youtube/v3/liveBroadcasts", api.Calls.Last());
        Assert.Contains("id=broadcast-1", api.Requests[^1].PathAndQuery, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "liveStreamingNotEnabled", YouTubeProblem.LiveStreamingNotEnabled)]
    [InlineData(HttpStatusCode.Forbidden, "quotaExceeded", YouTubeProblem.Quota)]
    [InlineData(HttpStatusCode.Unauthorized, "authError", YouTubeProblem.SignInNeeded)]
    [InlineData(HttpStatusCode.InternalServerError, "backendError", YouTubeProblem.Other)]
    public async Task Youtube_errors_become_problems_the_app_can_explain(HttpStatusCode status, string reason, YouTubeProblem expected)
    {
        var api = new StubHttpHandler((_, _) =>
            (status, $$"""{ "error": { "code": {{(int)status}}, "message": "m", "errors": [ { "reason": "{{reason}}" } ] } }"""));

        var error = await Assert.ThrowsAsync<YouTubeException>(() =>
            Client(api).CreateBroadcastAsync("Title", BroadcastPrivacy.Unlisted, false, TestContext.Current.CancellationToken));

        Assert.Equal(expected, error.Problem);
    }

    [Fact]
    public async Task A_refused_access_token_is_replaced_once()
    {
        var api = new StubHttpHandler((request, _) => request.Headers.Authorization?.Parameter == "fresh-token"
            ? (HttpStatusCode.OK, """{ "items": [ { "id": "UC1", "snippet": { "title": "Channel" } } ] }""")
            : (HttpStatusCode.Unauthorized, """{ "error": { "code": 401, "message": "Invalid Credentials" } }"""));

        var channel = await Client(api).GetChannelAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new YouTubeChannel("UC1", "Channel"), channel);
        Assert.Equal([false, true], _tokenRequests);
    }

    [Fact]
    public async Task An_account_without_a_channel_is_explained()
    {
        var api = new StubHttpHandler((_, _) => (HttpStatusCode.OK, """{ "items": [] }"""));

        var error = await Assert.ThrowsAsync<YouTubeException>(() => Client(api).GetChannelAsync(TestContext.Current.CancellationToken));

        Assert.Equal(YouTubeProblem.NoChannel, error.Problem);
    }

    [Theory]
    [InlineData("live", "POST /youtube/v3/liveBroadcasts/transition")]
    [InlineData("ready", "DELETE /youtube/v3/liveBroadcasts")]
    [InlineData("complete", "GET /youtube/v3/liveBroadcasts")]
    public async Task Ending_completes_a_live_broadcast_deletes_one_that_never_went_live_and_leaves_an_ended_one(string lifeCycle, string lastCall)
    {
        var api = new StubHttpHandler((request, _) => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/youtube/v3/liveBroadcasts") => (HttpStatusCode.OK, $$"""{ "items": [ { "id": "b", "status": { "lifeCycleStatus": "{{lifeCycle}}" } } ] }"""),
            ("GET", "/youtube/v3/liveStreams") => (HttpStatusCode.OK, """{ "items": [ { "id": "s", "status": { "streamStatus": "active" } } ] }"""),
            _ => (HttpStatusCode.OK, "{}"),
        });

        await Client(api).EndAsync(new YouTubeBroadcast("b", "s", "rtmps://x/live2", "key", "Title"), TestContext.Current.CancellationToken);

        Assert.Equal(lastCall, api.Calls.Last());
    }

    [Fact]
    public async Task The_status_says_whether_youtube_is_live_and_receiving()
    {
        var api = new StubHttpHandler((request, _) => request.RequestUri!.AbsolutePath == "/youtube/v3/liveBroadcasts"
            ? (HttpStatusCode.OK, """{ "items": [ { "status": { "lifeCycleStatus": "live" } } ] }""")
            : (HttpStatusCode.OK, """{ "items": [ { "status": { "streamStatus": "active" } } ] }"""));

        var status = await Client(api).GetStatusAsync(new YouTubeBroadcast("b", "s", "rtmps://x/live2", "key", "Title"), TestContext.Current.CancellationToken);

        Assert.True(status.IsLive);
        Assert.True(status.IsReceiving);
        Assert.False(status.IsOver);
    }
}
