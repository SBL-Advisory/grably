using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Core.Sharing;

/// <summary>
/// Sends a file to the user's own endpoint and reads the link from the reply. Only the status code and the size are
/// logged: never the address's query, a header, a form field or the reply, which can all hold tokens or the link.
/// </summary>
public sealed class CustomUploader(HttpClient http, UploaderConfig config, ILogger? logger = null)
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <exception cref="UploadException">The upload did not give a link; the message says why, for the user.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public async Task<UploadResult> UploadAsync(Stream file, string fileName, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (config.Problem() is { } problem)
        {
            throw new UploadException(problem);
        }

        using var request = new HttpRequestMessage(new HttpMethod(config.Method.Trim().ToUpperInvariant()), AddressWithParameters(fileName));
        var contentHeaders = new List<(string Name, string Value)>();
        foreach (var (name, value) in config.Headers)
        {
            var text = ResponseTemplate.Evaluate(value, string.Empty, fileName);
            if (!request.Headers.TryAddWithoutValidation(name, text))
            {
                contentHeaders.Add((name, text)); // Content-Type and the like belong to the body
            }
        }

        var size = file.CanSeek ? file.Length : -1;
        var fileContent = new StreamContent(file);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (config.Body == UploadBody.Binary)
        {
            request.Content = fileContent;
        }
        else
        {
            var form = new MultipartFormDataContent();
            foreach (var (name, value) in config.Arguments)
            {
                form.Add(new StringContent(ResponseTemplate.Evaluate(value, string.Empty, fileName)), name);
            }

            form.Add(fileContent, config.FileFormName.Trim(), fileName);
            request.Content = form;
        }

        foreach (var (name, value) in contentHeaders)
        {
            request.Content.Headers.Remove(name);
            request.Content.Headers.TryAddWithoutValidation(name, value);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("Upload could not reach the server ({Error})", ex.HttpRequestError);
            throw new UploadException("The upload could not reach the server. Check the address and the connection.", inner: ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Upload timed out");
            throw new UploadException("The upload took too long and was stopped.", inner: ex);
        }

        using (response)
        {
            var reply = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;
            _logger.LogInformation("Upload of {Size} bytes answered {Status}", size, status);
            if (!response.IsSuccessStatusCode)
            {
                throw new UploadException(ErrorText(reply, status), status);
            }

            var url = ResponseTemplate.Evaluate(config.Url, reply, fileName).Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var link) || link.Scheme is not ("https" or "http"))
            {
                throw new UploadException("The upload worked, but no link was found in the reply. Check where the link is in Settings > Sharing.", status);
            }

            string? deletion = null;
            if (!string.IsNullOrWhiteSpace(config.DeletionUrl))
            {
                try
                {
                    deletion = ResponseTemplate.Evaluate(config.DeletionUrl, reply, fileName).Trim();
                }
                catch (UploadException)
                {
                    deletion = null; // the link is what matters; a missing deletion link is not a failure
                }
            }

            return new UploadResult(link.AbsoluteUri, string.IsNullOrEmpty(deletion) ? null : deletion);
        }
    }

    private Uri AddressWithParameters(string fileName)
    {
        var builder = new UriBuilder(config.RequestUrl.Trim());
        if (config.Parameters.Count > 0)
        {
            var extra = string.Join('&', config.Parameters.Select(p =>
                Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(ResponseTemplate.Evaluate(p.Value, string.Empty, fileName))));
            builder.Query = string.IsNullOrEmpty(builder.Query) ? extra : builder.Query.TrimStart('?') + "&" + extra;
        }

        return builder.Uri;
    }

    private string ErrorText(string reply, int status)
    {
        var plain = $"The upload failed: the server answered {status}.";
        if (string.IsNullOrWhiteSpace(config.ErrorMessage))
        {
            return plain;
        }

        try
        {
            var detail = ResponseTemplate.Evaluate(config.ErrorMessage, reply).Trim();
            return detail.Length is > 0 and <= 300 ? $"{plain} {detail}" : plain;
        }
        catch (UploadException)
        {
            return plain;
        }
    }
}
