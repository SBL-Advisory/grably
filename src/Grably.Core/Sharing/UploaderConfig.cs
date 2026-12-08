using System.Net;

namespace Grably.Core.Sharing;

/// <summary>How the file is sent.</summary>
public enum UploadBody
{
    /// <summary>A multipart/form-data form with the file in one field, plus any other fields.</summary>
    MultipartFormData,

    /// <summary>The file's bytes as the whole request body.</summary>
    Binary,
}

/// <summary>
/// The user's own upload endpoint, ShareX style. Headers and fields often carry tokens, so the whole configuration is
/// kept encrypted and never logged.
/// </summary>
public sealed class UploaderConfig
{
    public string Name { get; set; } = "Custom uploader";

    /// <summary>Where the file goes; https, or http only to this PC (localhost, 127.0.0.1, ::1).</summary>
    public string RequestUrl { get; set; } = string.Empty;

    /// <summary>POST or PUT.</summary>
    public string Method { get; set; } = "POST";

    public UploadBody Body { get; set; } = UploadBody.MultipartFormData;

    /// <summary>The form field that carries the file (multipart only).</summary>
    public string FileFormName { get; set; } = "file";

    /// <summary>Query parameters added to <see cref="RequestUrl"/>.</summary>
    public Dictionary<string, string> Parameters { get; set; } = [];

    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>Other form fields (multipart only).</summary>
    public Dictionary<string, string> Arguments { get; set; } = [];

    /// <summary>
    /// Where the link is in the reply: <c>{json:data.link}</c>, <c>{regex:https://\S+}</c>, <c>{response}</c> for the
    /// whole reply, mixed with plain text. See <see cref="ResponseTemplate"/>.
    /// </summary>
    public string Url { get; set; } = "{response}";

    /// <summary>Where a link to delete the upload is in the reply, if the service gives one.</summary>
    public string? DeletionUrl { get; set; }

    /// <summary>What to show when the upload fails, read from the error reply (for example <c>{json:error.message}</c>).</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>What is wrong with this configuration, in words for the user, or null when it can be used.</summary>
    public string? Problem()
    {
        if (!Uri.TryCreate(RequestUrl?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            return "The upload address must be a full web address, such as https://example.com/upload.";
        }

        if (uri.Scheme == "http" && !IsLoopback(uri))
        {
            return "The upload address must start with https:// so the file and any tokens are encrypted on the way (http is only allowed to this PC).";
        }

        if (Method?.Trim().ToUpperInvariant() is not ("POST" or "PUT"))
        {
            return "The method must be POST or PUT.";
        }

        if (Body == UploadBody.MultipartFormData && string.IsNullOrWhiteSpace(FileFormName))
        {
            return "Name the form field that carries the file (often \"file\").";
        }

        if (string.IsNullOrWhiteSpace(Url))
        {
            return "Say where the link is in the reply, such as {json:data.link} or {response}.";
        }

        foreach (var name in Headers.Keys)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Any(c => c <= ' ' || c == ':' || c > '~'))
            {
                return $"\"{name}\" is not a valid header name.";
            }
        }

        return null;
    }

    public static bool IsLoopback(Uri uri) =>
        uri.IsLoopback || (IPAddress.TryParse(uri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address));

    public UploaderConfig Clone() => new()
    {
        Name = Name,
        RequestUrl = RequestUrl,
        Method = Method,
        Body = Body,
        FileFormName = FileFormName,
        Parameters = new(Parameters),
        Headers = new(Headers),
        Arguments = new(Arguments),
        Url = Url,
        DeletionUrl = DeletionUrl,
        ErrorMessage = ErrorMessage,
    };
}

/// <summary>An upload that did not give a link; the message is for the user and never contains a header.</summary>
public sealed class UploadException(string message, int? status = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The HTTP status, when the server answered.</summary>
    public int? Status { get; } = status;
}

/// <summary>What an upload gave back.</summary>
public sealed record UploadResult(string Url, string? DeletionUrl);
