using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Grably.Core.Geometry;

namespace Grably.Core.Annotations;

/// <summary>A screenshot's annotations: everything needed to re-render or keep editing it over the original image.</summary>
public sealed class AnnotationDocument
{
    /// <summary>
    /// The newest format this build reads. 2 added the frame (Beautify) and the spotlight, magnifier and stamp items;
    /// a document that uses none of them is still written as 1, so older Grably builds keep opening it.
    /// </summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = 1;

    /// <summary>Size of the original image in pixels.</summary>
    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>Non-destructive crop in image pixels; null shows the whole image.</summary>
    public PixelRect? Crop { get; set; }

    /// <summary>Beautify: a background around the picture, or null for none.</summary>
    public FrameStyle? Frame { get; set; }

    /// <summary>Bottom to top.</summary>
    public List<AnnotationItem> Items { get; set; } = [];

    /// <summary>Items of kinds this build does not know, left out when the document was read (from a newer Grably).</summary>
    [JsonIgnore]
    public int SkippedItems { get; set; }

    /// <summary>The part of the image that is shown and exported.</summary>
    [JsonIgnore]
    public PixelRect ViewArea => Crop is { IsEmpty: false } crop ? crop : new PixelRect(0, 0, Width, Height);

    /// <summary>
    /// What is exported: the view area, plus the frame's padding on every side. Its position is in image pixels, so
    /// with a frame it starts left of and above the picture.
    /// </summary>
    [JsonIgnore]
    public PixelRect OutputArea
    {
        get
        {
            var view = ViewArea;
            var padding = Frame?.Normalized().Padding ?? 0;
            return new PixelRect(view.X - padding, view.Y - padding, view.Width + (2 * padding), view.Height + (2 * padding));
        }
    }

    /// <summary>The oldest format that can hold this document: 2 if it uses anything 2 added, otherwise 1.</summary>
    public int RequiredVersion() =>
        Frame is not null || Items.Any(i => i is SpotlightItem or MagnifierItem or StampItem) ? 2 : 1;

    public static AnnotationDocument ForImage(int width, int height) => new() { Width = width, Height = height };

    /// <summary>The number the next step badge should show.</summary>
    public int NextStepNumber() => Items.OfType<StepItem>().Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;

    public AnnotationItem? Find(string id) => Items.FirstOrDefault(i => i.Id == id);
}

/// <summary>JSON for documents and items: camelCase, enums as names, colours as hex.</summary>
public static class AnnotationJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The "type" names of the item kinds this build knows.</summary>
    private static readonly HashSet<string> KnownKinds = typeof(AnnotationItem)
        .GetCustomAttributes(typeof(JsonDerivedTypeAttribute), inherit: false)
        .Cast<JsonDerivedTypeAttribute>()
        .Select(a => (string)a.TypeDiscriminator!)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Writes the document with the oldest format version that can hold it.</summary>
    public static string Serialize(AnnotationDocument document)
    {
        document.Version = document.RequiredVersion();
        return JsonSerializer.Serialize(document, Options);
    }

    /// <summary>
    /// Reads a document. A newer format is refused with a message to update; items a newer build added to a document
    /// of a known format (an unknown kind, or a value this build does not know) are left out and counted in
    /// <see cref="AnnotationDocument.SkippedItems"/>, and a frame this build cannot read is dropped.
    /// </summary>
    public static AnnotationDocument Deserialize(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("The annotation document is empty.");
        var versionNode = root["version"];
        if (versionNode is not null && versionNode.GetValueKind() != JsonValueKind.Number)
        {
            throw new JsonException("The annotation document's version is not a number.");
        }

        var version = versionNode is null ? 1 : versionNode.AsValue().TryGetValue<int>(out var v) ? v
            : throw new JsonException("The annotation document's version is not a whole number.");
        if (version > AnnotationDocument.CurrentVersion)
        {
            throw new NotSupportedException(
                $"This document was saved by a newer Grably (format {version}); update Grably to open it.");
        }

        var skipped = 0;
        if (root["items"] is JsonArray items)
        {
            for (var i = items.Count - 1; i >= 0; i--)
            {
                if (items[i] is null)
                {
                    items.RemoveAt(i); // nothing was there to show
                }
                else if (items[i] is not JsonObject item || item["type"]?.GetValueKind() != JsonValueKind.String
                    || !KnownKinds.Contains(item["type"]!.GetValue<string>()) || !Readable<AnnotationItem>(item))
                {
                    items.RemoveAt(i);
                    skipped++;
                }
            }
        }

        if (root["frame"] is JsonObject frame && !Readable<FrameStyle>(frame))
        {
            root.Remove("frame");
        }

        var document = root.Deserialize<AnnotationDocument>(Options) ?? throw new JsonException("The annotation document is empty.");
        document.SkippedItems = skipped;
        return document;
    }

    private static bool Readable<T>(JsonObject node)
    {
        try
        {
            node.Deserialize<T>(Options);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string Serialize(AnnotationItem item) => JsonSerializer.Serialize(item, Options);

    public static AnnotationItem DeserializeItem(string json) =>
        JsonSerializer.Deserialize<AnnotationItem>(json, Options) ?? throw new JsonException("The annotation is empty.");

    /// <summary>A deep copy with a new id (for duplicate and paste).</summary>
    public static AnnotationItem Clone(AnnotationItem item)
    {
        var copy = DeserializeItem(Serialize(item));
        copy.Id = Guid.NewGuid().ToString("N");
        return copy;
    }
}
