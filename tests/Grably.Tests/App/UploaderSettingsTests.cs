using Grably.App.Sharing;
using Grably.App.ViewModels;
using Grably.Core;
using Grably.Core.Sharing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.App;

public sealed class UploaderSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public UploaderSettingsTests() => _paths = new AppPaths(
        Path.Combine(_folder, "roaming"), Path.Combine(_folder, "local"), Path.Combine(_folder, "Pictures"), Path.Combine(_folder, "Videos"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private UploaderStore Store() => new(_paths, NullLogger<UploaderStore>.Instance);

    private static UploaderConfig Saved() => new()
    {
        Name = "Host",
        RequestUrl = "https://example.com/up",
        Headers = { ["Authorization"] = "Bearer secret" },
        Arguments = { ["key"] = "abc123" },
        Url = "{json:link}",
        DeletionUrl = "{json:delete}",
    };

    [Fact]
    public void A_masked_value_keeps_the_saved_one_and_a_typed_value_replaces_it()
    {
        var saved = new Dictionary<string, string> { ["Authorization"] = "Bearer secret", ["X-Key"] = "k" };

        var parsed = UploaderSettingsViewModel.Parse(
            $"Authorization: {UploaderSettingsViewModel.Mask}\r\nX-Key: new\r\nX-New: {UploaderSettingsViewModel.Mask}\r\nno separator\r\n: empty name",
            ':', saved);

        Assert.Equal(new Dictionary<string, string> { ["Authorization"] = "Bearer secret", ["X-Key"] = "new", ["X-New"] = UploaderSettingsViewModel.Mask }, parsed);
    }

    [Fact]
    public void A_saved_uploader_is_encrypted_shown_masked_and_kept_when_only_the_address_changes()
    {
        Store().Save(Saved());
        Assert.DoesNotContain("secret", File.ReadAllText(_paths.UploaderFile)); // DPAPI, not plain JSON

        var view = new UploaderSettingsViewModel(Store(), NullLogger.Instance);
        Assert.True(view.HasUploader);
        Assert.DoesNotContain("secret", view.HeadersText);
        Assert.DoesNotContain("abc123", view.ArgumentsText);
        Assert.False(view.IsEdited);

        view.RequestUrl = "https://example.com/v2/up";
        Assert.Null(view.Problem());
        Assert.Null(view.Apply());

        var stored = Store().Load()!;
        Assert.Equal(("https://example.com/v2/up", "Bearer secret", "abc123", "{json:delete}"),
            (stored.RequestUrl, stored.Headers["Authorization"], stored.Arguments["key"], stored.DeletionUrl));
    }

    [Fact]
    public void An_unsafe_address_is_not_saved_and_remove_deletes_the_file()
    {
        Store().Save(Saved());
        var view = new UploaderSettingsViewModel(Store(), NullLogger.Instance) { RequestUrl = "http://example.com/up" };

        Assert.Contains("https://", view.Problem());

        view.Remove();
        Assert.Null(view.Problem());
        Assert.Null(view.Apply());
        Assert.False(Store().HasUploader);
        Assert.False(view.HasUploader);
    }

    [Fact]
    public void A_masked_line_whose_name_changed_is_not_saved_as_the_mask()
    {
        Store().Save(Saved());
        var view = new UploaderSettingsViewModel(Store(), NullLogger.Instance);

        view.HeadersText = $"X-Authorization: {UploaderSettingsViewModel.Mask}";

        Assert.Equal("Sharing: type the value for X-Authorization again.", view.Problem());
        Assert.Equal("Bearer secret", Store().Load()!.Headers["Authorization"]);
    }

    [Fact]
    public void Nothing_set_up_is_nothing_to_save()
    {
        var view = new UploaderSettingsViewModel(Store(), NullLogger.Instance);

        Assert.False(view.IsEdited);
        Assert.Null(view.Problem());
        Assert.Null(view.Apply());
        Assert.False(Store().HasUploader);
    }
}
