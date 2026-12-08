using System.Text.Json;

namespace Grably.Core.Sharing;

/// <summary>Reads a ShareX custom uploader file (.sxcu), the format most upload services publish.</summary>
public static class ShareXConfig
{
    /// <exception cref="UploadException">The file is not a ShareX uploader Grably can use; the message says why.</exception>
    public static UploaderConfig Import(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new UploadException("This is not a ShareX uploader file (it is not valid JSON).", inner: ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new UploadException("This is not a ShareX uploader file.");
            }

            var body = Text(root, "Body") ?? (Text(root, "FileFormName") is null ? "Binary" : "MultipartFormData");
            var config = new UploaderConfig
            {
                Name = Text(root, "Name") ?? "Custom uploader",
                RequestUrl = Text(root, "RequestURL") ?? string.Empty,
                Method = (Text(root, "RequestMethod") ?? Text(root, "RequestType") ?? "POST").ToUpperInvariant(),
                Body = body.Equals("Binary", StringComparison.OrdinalIgnoreCase) ? UploadBody.Binary
                    : body.Equals("MultipartFormData", StringComparison.OrdinalIgnoreCase) ? UploadBody.MultipartFormData
                    : throw new UploadException($"Grably can send files as a form or as the whole body, not as \"{body}\"."),
                FileFormName = Text(root, "FileFormName") ?? "file",
                Parameters = Map(root, "Parameters"),
                Headers = Map(root, "Headers"),
                Arguments = Map(root, "Arguments"),
                Url = Text(root, "URL") ?? "{response}",
                DeletionUrl = Text(root, "DeletionURL"),
                ErrorMessage = Text(root, "ErrorMessage"),
            };

            if (Text(root, "DestinationType") is { } destination
                && !destination.Contains("ImageUploader", StringComparison.OrdinalIgnoreCase)
                && !destination.Contains("FileUploader", StringComparison.OrdinalIgnoreCase))
            {
                throw new UploadException("This uploader is not for images or files (it is for text or links).");
            }

            return config;
        }
    }

    private static string? Text(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString();
            }
        }

        return null;
    }

    private static Dictionary<string, string> Map(JsonElement root, string name)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in property.Value.EnumerateObject())
                {
                    values[entry.Name] = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() ?? string.Empty : entry.Value.ToString();
                }
            }
        }

        return values;
    }
}
