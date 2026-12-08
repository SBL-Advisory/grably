using System.Net;
using System.Net.Http;
using System.Text;
using Grably.Core.Sharing;

namespace Grably.Tests.Core;

public sealed class SharingTests
{
    private const string Reply = """{ "status": 200, "data": { "files": [ { "url": "https://i.example.com/a.png", "delete": "https://example.com/d/1" } ], "id": 42 } }""";

    [Theory]
    [InlineData("{json:data.files[0].url}", "https://i.example.com/a.png")]
    [InlineData("{json:$.data.files[0].url}", "https://i.example.com/a.png")]
    [InlineData("$json:data.files[0].url$", "https://i.example.com/a.png")] // ShareX before 13
    [InlineData("https://example.com/v/{json:data.id}", "https://example.com/v/42")]
    [InlineData("{regex:https://i\\.example\\.com/\\S+?png}", "https://i.example.com/a.png")]
    [InlineData("{regex:/d/(\\d+)|1}", "1")]
    [InlineData("{regex:\"id\": (?<id>\\d+)|id}", "42")]
    [InlineData("{regex:\\d{2}}", "20")] // a brace inside the pattern
    [InlineData("plain {unknown} text", "plain {unknown} text")]
    public void Templates_read_the_reply(string template, string expected) =>
        Assert.Equal(expected, ResponseTemplate.Evaluate(template, Reply));

    [Fact]
    public void Response_and_file_name_tokens()
    {
        Assert.Equal("https://x.example/a", ResponseTemplate.Evaluate("{response}", "  https://x.example/a\n"));
        Assert.Equal("name=shot.png", ResponseTemplate.Evaluate("name={filename}", string.Empty, "shot.png"));
    }

    [Theory]
    [InlineData("{json:data.missing}")]
    [InlineData("{json:data.files[3].url}")]
    [InlineData("{regex:ftp://\\S+}")]
    [InlineData("{regex:(unclosed}")]
    [InlineData("{regex:/d/(\\d+)|5}")]
    public void A_rule_that_does_not_match_says_so(string template) =>
        Assert.Throws<UploadException>(() => ResponseTemplate.Evaluate(template, Reply));

    [Fact]
    public void A_reply_that_is_not_json_has_no_json_values() => Assert.Null(ResponseTemplate.Json("<html>", "a.b"));

    [Theory]
    [InlineData("https://example.com/upload", "POST", null)]
    [InlineData("http://localhost:8080/up", "PUT", null)]
    [InlineData("http://127.0.0.1/up", "post", null)]
    [InlineData("http://[::1]/up", "POST", null)]
    [InlineData("http://example.com/upload", "POST", "https://")]
    [InlineData("ftp://example.com/upload", "POST", "full web address")]
    [InlineData("example.com/upload", "POST", "full web address")]
    [InlineData("https://example.com/upload", "GET", "POST or PUT")]
    public void Addresses_must_be_https_unless_on_this_pc(string url, string method, string? problem)
    {
        var found = new UploaderConfig { RequestUrl = url, Method = method }.Problem();

        if (problem is null)
        {
            Assert.Null(found);
        }
        else
        {
            Assert.Contains(problem, found);
        }
    }

    [Fact]
    public void Header_names_are_checked()
    {
        var config = new UploaderConfig { RequestUrl = "https://example.com", Headers = { ["Bad Name"] = "x" } };

        Assert.Contains("not a valid header name", config.Problem());
    }

    [Fact]
    public void A_sharex_file_is_imported()
    {
        const string sxcu = """
            {
              "Version": "15.0.0",
              "Name": "My host",
              "DestinationType": "ImageUploader, FileUploader",
              "RequestMethod": "POST",
              "RequestURL": "https://example.com/api/upload",
              "Parameters": { "expiry": "7d" },
              "Headers": { "Authorization": "Bearer secret" },
              "Body": "MultipartFormData",
              "Arguments": { "album": "grably" },
              "FileFormName": "image",
              "URL": "{json:data.link}",
              "DeletionURL": "{json:data.delete}",
              "ErrorMessage": "{json:error}",
            }
            """;

        var config = ShareXConfig.Import(sxcu);

        Assert.Equal(("My host", "https://example.com/api/upload", "POST", UploadBody.MultipartFormData, "image"),
            (config.Name, config.RequestUrl, config.Method, config.Body, config.FileFormName));
        Assert.Equal("7d", config.Parameters["expiry"]);
        Assert.Equal("Bearer secret", config.Headers["Authorization"]);
        Assert.Equal("grably", config.Arguments["album"]);
        Assert.Equal(("{json:data.link}", "{json:data.delete}", "{json:error}"), (config.Url, config.DeletionUrl, config.ErrorMessage));
        Assert.Null(config.Problem());
    }

    [Fact]
    public void A_sharex_file_without_a_body_sends_the_file_as_the_body()
    {
        var config = ShareXConfig.Import("""{ "RequestURL": "https://example.com/put", "RequestType": "put" }""");

        Assert.Equal((UploadBody.Binary, "PUT", "{response}"), (config.Body, config.Method, config.Url));
    }

    [Theory]
    [InlineData("not json", "valid JSON")]
    [InlineData("""{ "RequestURL": "https://x", "DestinationType": "TextUploader" }""", "not for images")]
    [InlineData("""{ "RequestURL": "https://x", "Body": "FormURLEncoded" }""", "FormURLEncoded")]
    public void Unusable_sharex_files_are_refused(string json, string message) =>
        Assert.Contains(message, Assert.Throws<UploadException>(() => ShareXConfig.Import(json)).Message);

    private static UploaderConfig Config(UploadBody body = UploadBody.MultipartFormData) => new()
    {
        RequestUrl = "https://up.example.com/files?team=1",
        Body = body,
        FileFormName = "upload",
        Parameters = { ["name"] = "{filename}" },
        Headers = { ["Authorization"] = "Bearer t0ken", ["X-Name"] = "{filename}" },
        Arguments = { ["album"] = "a1" },
        Url = "{json:data.files[0].url}",
        DeletionUrl = "{json:data.files[0].delete}",
        ErrorMessage = "{json:error.message}",
    };

    private static MemoryStream File() => new(Encoding.ASCII.GetBytes("PNGDATA"));

    [Fact]
    public async Task A_form_upload_sends_the_fields_headers_and_file_and_reads_the_link()
    {
        HttpRequestMessage? sent = null;
        var handler = new StubHttpHandler((request, _) =>
        {
            sent = request;
            return (HttpStatusCode.OK, Reply);
        });

        var result = await new CustomUploader(new HttpClient(handler), Config()).UploadAsync(File(), "shot 1.png", "image/png", TestContext.Current.CancellationToken);

        Assert.Equal(new UploadResult("https://i.example.com/a.png", "https://example.com/d/1"), result);
        var (method, pathAndQuery, body, authorization) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("/files?team=1&name=shot%201.png", pathAndQuery);
        Assert.Equal("t0ken", authorization);
        Assert.Equal("shot 1.png", Assert.Single(sent!.Headers.GetValues("X-Name")));
        Assert.Contains("name=upload; filename=\"shot 1.png\"", body);
        Assert.Contains("Content-Type: image/png", body);
        Assert.Contains("PNGDATA", body);
        Assert.Contains("name=album", body);
        Assert.Contains("a1", body);
    }

    [Fact]
    public async Task A_binary_upload_sends_the_file_as_the_body_with_its_content_type()
    {
        string? contentType = null;
        var config = Config(UploadBody.Binary);
        config.Method = "put";
        config.Headers["Content-Type"] = "application/octet-stream";
        config.Url = "{response}";
        var handler = new StubHttpHandler((request, _) =>
        {
            contentType = request.Content!.Headers.ContentType?.MediaType;
            return (HttpStatusCode.Created, "https://up.example.com/f/abc\n");
        });

        var result = await new CustomUploader(new HttpClient(handler), config).UploadAsync(File(), "a.png", "image/png", TestContext.Current.CancellationToken);

        Assert.Equal("https://up.example.com/f/abc", result.Url);
        Assert.Null(result.DeletionUrl); // the reply is no JSON: no deletion link, and no failure for it
        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Put, "PNGDATA"), (request.Method, request.Body));
        Assert.Equal("application/octet-stream", contentType); // the header set in the uploader wins
    }

    [Fact]
    public async Task A_failed_upload_says_the_status_and_the_servers_reason()
    {
        var handler = new StubHttpHandler((_, _) => (HttpStatusCode.Unauthorized, """{ "error": { "message": "Bad token" } }"""));

        var ex = await Assert.ThrowsAsync<UploadException>(() =>
            new CustomUploader(new HttpClient(handler), Config()).UploadAsync(File(), "a.png", "image/png", TestContext.Current.CancellationToken));

        Assert.Equal(401, ex.Status);
        Assert.Equal("The upload failed: the server answered 401. Bad token", ex.Message);
    }

    [Theory]
    [InlineData("""{ "data": { "files": [ { "url": "not a link" } ] } }""")]
    [InlineData("""{ "data": { "files": [ { "url": "javascript:alert(1)" } ] } }""")]
    [InlineData("""{ "data": { } }""")]
    public async Task A_reply_without_a_web_link_is_a_failure(string reply)
    {
        var handler = new StubHttpHandler((_, _) => (HttpStatusCode.OK, reply));

        await Assert.ThrowsAsync<UploadException>(() =>
            new CustomUploader(new HttpClient(handler), Config()).UploadAsync(File(), "a.png", "image/png", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_unsafe_configuration_sends_nothing()
    {
        var handler = new StubHttpHandler((_, _) => (HttpStatusCode.OK, Reply));
        var config = Config();
        config.RequestUrl = "http://example.com/up";

        await Assert.ThrowsAsync<UploadException>(() =>
            new CustomUploader(new HttpClient(handler), config).UploadAsync(File(), "a.png", "image/png", TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task An_unreachable_server_is_reported_without_the_address()
    {
        var handler = new StubHttpHandler((_, _) => throw new HttpRequestException(HttpRequestError.NameResolutionError, "up.example.com:443 not found"));

        var ex = await Assert.ThrowsAsync<UploadException>(() =>
            new CustomUploader(new HttpClient(handler), Config()).UploadAsync(File(), "a.png", "image/png", TestContext.Current.CancellationToken));

        Assert.DoesNotContain("example", ex.Message);
    }
}
