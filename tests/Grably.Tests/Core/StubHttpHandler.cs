using System.Net;
using System.Net.Http;
using System.Text;

namespace Grably.Tests.Core;

/// <summary>Answers HTTP requests with a function instead of the network, and keeps what was asked.</summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, string, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
{
    public List<(HttpMethod Method, string PathAndQuery, string Body, string? Authorization)> Requests { get; } = [];

    /// <summary>"METHOD path" of every request, in order, without the query.</summary>
    public IEnumerable<string> Calls => Requests.Select(r => $"{r.Method} {r.PathAndQuery.Split('?')[0]}");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method, request.RequestUri!.PathAndQuery, body, request.Headers.Authorization?.Parameter));
        var (status, text) = answer(request, body);
        return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}
