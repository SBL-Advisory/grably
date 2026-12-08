using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Grably.App.Sharing;
using Grably.Core.Sharing;
using Microsoft.Extensions.Logging;

namespace Grably.App.ViewModels;

/// <summary>
/// Settings > Sharing: the custom uploader. Header and field values are shown masked; a line left masked keeps its
/// saved value. Nothing here is logged.
/// </summary>
public sealed partial class UploaderSettingsViewModel : ObservableObject
{
    /// <summary>Shown instead of a saved header or field value.</summary>
    public const string Mask = "••••••";

    private readonly UploaderStore _store;
    private readonly ILogger _logger;
    private UploaderConfig _saved;
    private bool _removed;

    public UploaderSettingsViewModel(UploaderStore store, ILogger logger)
    {
        _store = store;
        _logger = logger;
        _saved = store.Load() ?? new UploaderConfig();
        HasUploader = store.HasUploader;
        Show(_saved);
    }

    public IReadOnlyList<string> Methods { get; } = ["POST", "PUT"];

    public IReadOnlyList<Option<UploadBody>> Bodies { get; } =
        [new(UploadBody.MultipartFormData, "Form with the file in a field"), new(UploadBody.Binary, "The file as the whole body")];

    [ObservableProperty]
    public partial bool HasUploader { get; set; }

    [ObservableProperty]
    public partial string RequestUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Method { get; set; } = "POST";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsForm))]
    public partial UploadBody Body { get; set; }

    [ObservableProperty]
    public partial string FileFormName { get; set; } = "file";

    /// <summary>One "Name: value" per line.</summary>
    [ObservableProperty]
    public partial string HeadersText { get; set; } = string.Empty;

    /// <summary>One "name=value" per line.</summary>
    [ObservableProperty]
    public partial string ArgumentsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LinkRule { get; set; } = "{response}";

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    public bool IsForm => Body == UploadBody.MultipartFormData;

    /// <summary>Something was typed or imported since it was shown or saved.</summary>
    public bool IsEdited => !SameAs(Build(), _saved);

    /// <summary>Remove was pressed and nothing new was typed since.</summary>
    private bool RemovesUploader => _removed && string.IsNullOrWhiteSpace(RequestUrl);

    /// <summary>Reads a ShareX .sxcu file into the fields (saved with the other settings).</summary>
    public void Import(string path)
    {
        try
        {
            var config = ShareXConfig.Import(File.ReadAllText(path));
            Show(config, masked: false);
            _removed = false;
            Status = config.Problem() is { } problem
                ? $"Imported \"{config.Name}\", but: {problem}"
                : $"Imported \"{config.Name}\". Test it, then save.";
        }
        catch (UploadException ex)
        {
            Status = ex.Message;
        }
        catch (IOException ex)
        {
            Status = $"The file could not be read: {ex.Message}";
        }
    }

    /// <summary>Uploads a tiny picture with what is in the fields now and shows the link or the problem.</summary>
    public async Task TestAsync()
    {
        var config = Build();
        if (config.Problem() is { } problem)
        {
            Status = problem;
            return;
        }

        IsTesting = true;
        Status = "Uploading a test picture...";
        try
        {
            var link = await ShareService.TestAsync(config, _logger);
            Status = $"It works. The test picture is at {link}";
        }
        catch (UploadException ex)
        {
            Status = ex.Message;
        }
        finally
        {
            IsTesting = false;
        }
    }

    public void Remove()
    {
        _removed = true;
        Show(new UploaderConfig(), masked: false);
        Status = "The uploader will be removed when you save.";
    }

    /// <summary>What is wrong with the fields, when they would be saved; null when fine or unchanged.</summary>
    public string? Problem()
    {
        if (RemovesUploader || !IsEdited)
        {
            return null;
        }

        var config = Build();
        if (config.Headers.Concat(config.Arguments).FirstOrDefault(v => v.Value == Mask) is { Key: { } name })
        {
            // A masked line whose name was changed has no saved value to keep: never save the mask itself.
            return $"Sharing: type the value for {name} again.";
        }

        return config.Problem() is { } problem ? $"Sharing: {problem}" : null;
    }

    /// <summary>Saves (or removes) the uploader when it changed. Returns an error message, or null.</summary>
    public string? Apply()
    {
        try
        {
            if (RemovesUploader)
            {
                _store.Remove();
                _removed = false;
                HasUploader = false;
                _saved = new UploaderConfig();
                return null;
            }

            if (!IsEdited)
            {
                return null;
            }

            var config = Build();
            _store.Save(config);
            _removed = false;
            _saved = config;
            HasUploader = true;
            Show(config);
            return null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError("Could not save the uploader ({Error})", ex.GetType().Name);
            return "Your settings were saved, but the uploader could not be. Try saving again.";
        }
    }

    /// <summary>The configuration the fields describe; masked values take the saved ones.</summary>
    public UploaderConfig Build()
    {
        var config = _saved.Clone();
        config.RequestUrl = RequestUrl.Trim();
        config.Method = Method;
        config.Body = Body;
        config.FileFormName = FileFormName.Trim();
        config.Headers = Parse(HeadersText, ':', _saved.Headers);
        config.Arguments = Parse(ArgumentsText, '=', _saved.Arguments);
        config.Url = LinkRule.Trim();
        return config;
    }

    /// <summary>Lines of name and value; a value left as <see cref="Mask"/> keeps the saved one.</summary>
    public static Dictionary<string, string> Parse(string text, char separator, IReadOnlyDictionary<string, string> saved)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var at = line.IndexOf(separator);
            if (at <= 0)
            {
                continue;
            }

            var name = line[..at].Trim();
            var value = line[(at + 1)..].Trim();
            values[name] = value == Mask && saved.TryGetValue(name, out var kept) ? kept : value;
        }

        return values;
    }

    public static string Format(IReadOnlyDictionary<string, string> values, char separator, bool masked) =>
        string.Join(Environment.NewLine, values.Select(v => $"{v.Key}{separator} {(masked && v.Value.Length > 0 ? Mask : v.Value)}"));

    private void Show(UploaderConfig config, bool masked = true)
    {
        RequestUrl = config.RequestUrl;
        Method = config.Method.ToUpperInvariant() is "PUT" ? "PUT" : "POST";
        Body = config.Body;
        FileFormName = config.FileFormName;
        HeadersText = Format(config.Headers, ':', masked);
        ArgumentsText = Format(config.Arguments, '=', masked);
        LinkRule = config.Url;
        if (!masked)
        {
            // Imported or cleared: the values are all shown, so nothing masked refers back to the saved ones. Keep what
            // the fields do not show (the name, the deletion link and error rules, query parameters).
            _saved = new UploaderConfig { Name = config.Name, DeletionUrl = config.DeletionUrl, ErrorMessage = config.ErrorMessage, Parameters = new(config.Parameters) };
        }
    }

    private static bool SameAs(UploaderConfig a, UploaderConfig b) =>
        a.RequestUrl == b.RequestUrl && a.Method == b.Method && a.Body == b.Body && a.FileFormName == b.FileFormName && a.Url == b.Url
        && a.Headers.Count == b.Headers.Count && !a.Headers.Except(b.Headers).Any()
        && a.Arguments.Count == b.Arguments.Count && !a.Arguments.Except(b.Arguments).Any();
}
