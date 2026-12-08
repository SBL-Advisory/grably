using System.Runtime.CompilerServices;
using Grably.App.Library;
using Grably.App.Recording;
using Grably.App.Shell;
using Grably.App.ViewModels;
using Grably.Core;
using Grably.Core.Library;
using Grably.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.App;

public sealed class LibraryViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public LibraryViewModelTests()
    {
        _paths = new AppPaths(
            Path.Combine(_folder, "roaming"), Path.Combine(_folder, "local"), Path.Combine(_folder, "Pictures"), Path.Combine(_folder, "Videos"));
        Directory.CreateDirectory(_paths.DefaultScreenshotsFolder);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>A library with: two chrome screenshots, a chrome recording, a Code screenshot and a whole-screen one.</summary>
    private LibraryService Library()
    {
        var library = new LibraryService(_paths, NullLogger<LibraryService>.Instance);
        var now = DateTime.UtcNow;
        (string Title, LibraryItemKind Kind, string? App, int MinutesAgo, long Bytes)[] samples =
        [
            ("zebra", LibraryItemKind.Screenshot, "chrome", 1, 300),
            ("apple", LibraryItemKind.Screenshot, "chrome", 2, 100),
            ("demo", LibraryItemKind.Recording, "chrome", 3, 900),
            ("editor", LibraryItemKind.Screenshot, "Code", 4, 200),
            ("desktop", LibraryItemKind.Screenshot, null, 5, 400),
        ];
        foreach (var s in samples)
        {
            library.Repository.Add(new LibraryItem
            {
                Kind = s.Kind,
                FilePath = Path.Combine(_paths.DefaultScreenshotsFolder, s.Title + ".png"),
                Title = s.Title,
                SourceApp = s.App,
                CreatedUtc = now.AddMinutes(-s.MinutesAgo),
                Bytes = s.Bytes,
            });
        }

        return library;
    }

    private SettingsStore Settings() => new(_paths);

    /// <summary>
    /// The view model over a library. Its commands and item actions are not used here, so those two services are
    /// stand-ins that were never constructed.
    /// </summary>
    private LibraryViewModel ViewModel(LibraryService library, SettingsStore settings, AppSources? apps = null) => new(
        (AppCommands)RuntimeHelpers.GetUninitializedObject(typeof(AppCommands)),
        settings,
        library,
        (LibraryActions)RuntimeHelpers.GetUninitializedObject(typeof(LibraryActions)),
        new StreamKeyStore(_paths, NullLogger<StreamKeyStore>.Instance),
        new YouTubeAccount(new YouTubeTokenStore(_paths, NullLogger<YouTubeTokenStore>.Instance), NullLogger<YouTubeAccount>.Instance),
        apps ?? new AppSources(_paths, NullLogger<AppSources>.Instance),
        NullLogger<LibraryViewModel>.Instance);

    private static string Titles(LibraryViewModel vm) => string.Join(' ', vm.Items.Select(i => i.Title));

    private static Dictionary<string, int> Counts(IEnumerable<LibraryFacet> facets) => facets.ToDictionary(f => f.Label, f => f.Count);

    [Fact]
    public void The_sidebar_counts_types_and_apps_and_choosing_an_app_shows_only_its_items() => StaRunner.Run(() =>
    {
        var vm = ViewModel(Library(), Settings());

        Assert.Equal("zebra apple demo editor desktop", Titles(vm));
        Assert.Equal(["All apps", "chrome", "Code", "Other"], vm.Apps.Select(a => a.Label));
        Assert.Equal(new Dictionary<string, int> { ["All apps"] = 5, ["chrome"] = 3, ["Code"] = 1, ["Other"] = 1 }, Counts(vm.Apps));
        Assert.Equal(new Dictionary<string, int> { ["All"] = 5, ["Screenshots"] = 4, ["Recordings"] = 1, ["GIFs"] = 0, ["Sound"] = 0 }, Counts(vm.Types));

        vm.SelectedApp = vm.Apps.Single(a => a.Label == "chrome");

        Assert.Equal("zebra apple demo", Titles(vm));
        Assert.Equal(new Dictionary<string, int> { ["All"] = 3, ["Screenshots"] = 2, ["Recordings"] = 1, ["GIFs"] = 0, ["Sound"] = 0 }, Counts(vm.Types));

        vm.SelectedType = vm.Types.Single(t => t.Type == LibraryFilter.Screenshots);

        Assert.Equal(LibraryFilter.Screenshots, vm.Filter);
        Assert.Equal("zebra apple", Titles(vm));
        Assert.Equal(new Dictionary<string, int> { ["All apps"] = 4, ["chrome"] = 2, ["Code"] = 1, ["Other"] = 1 }, Counts(vm.Apps));
        Assert.Equal("chrome", vm.SelectedApp?.Label); // the same entry, still chosen

        vm.SelectedApp = vm.Apps.Single(a => a.IsNoApp);
        Assert.Equal("desktop", Titles(vm));
    });

    [Fact]
    public void Apps_go_by_their_name_and_icon_older_items_included() => StaRunner.Run(() =>
    {
        var library = Library();
        var apps = new AppSources(_paths, NullLogger<AppSources>.Instance);
        Directory.CreateDirectory(_paths.AppIconsFolder);
        var icon = System.Windows.Media.Imaging.BitmapSource.Create(
            2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(icon));
        using (var file = File.Create(apps.IconPath("chrome")))
        {
            encoder.Save(file);
        }

        library.Repository.Add(new LibraryItem
        {
            Kind = LibraryItemKind.Screenshot,
            FilePath = Path.Combine(_paths.DefaultScreenshotsFolder, "named.png"),
            Title = "named",
            SourceApp = "Chrome",
            SourceAppName = "Google Chrome",
            CreatedUtc = DateTime.UtcNow.AddHours(-1), // older than the rest: the name still covers them
        });
        var vm = ViewModel(library, Settings(), apps);

        var chrome = vm.Apps.Single(a => a.Label == "Google Chrome");
        Assert.Equal(4, chrome.Count);
        Assert.True(chrome.HasIcon);
        Assert.False(vm.Apps.Single(a => a.Label == "Code").HasIcon); // none saved: a generic icon shows
        var zebra = vm.Items.Single(i => i.Title == "zebra"); // saved before names were
        Assert.Equal("Google Chrome", zebra.AppName);
        Assert.True(zebra.HasAppIcon);
        Assert.EndsWith("Google Chrome", zebra.Details);
        Assert.Equal("Code", vm.Items.Single(i => i.Title == "editor").AppName);
        Assert.Equal("", vm.Items.Single(i => i.Title == "desktop").AppName);
    });

    [Fact]
    public void An_app_with_nothing_left_to_show_falls_back_to_all_apps() => StaRunner.Run(() =>
    {
        var library = Library();
        var vm = ViewModel(library, Settings());
        vm.SelectedApp = vm.Apps.Single(a => a.Label == "Code");

        vm.Filter = LibraryFilter.Recordings; // Code has no recordings

        Assert.Same(vm.Apps[0], vm.SelectedApp);
        Assert.Equal("demo", Titles(vm));

        vm.Filter = LibraryFilter.All;
        vm.SelectedApp = vm.Apps.Single(a => a.Label == "Code");
        library.Repository.Delete(library.Repository.Query(new LibraryQuery("editor")).Single().Id); // deleted elsewhere
        vm.Refresh();

        Assert.Same(vm.Apps[0], vm.SelectedApp);
        Assert.DoesNotContain(vm.Apps, a => a.Label == "Code");
        Assert.Equal(4, vm.Items.Count);
    });

    [Fact]
    public void Sorting_reorders_starting_in_the_usual_direction_and_a_column_click_turns_it_around() => StaRunner.Run(() =>
    {
        var vm = ViewModel(Library(), Settings());

        vm.Sort = LibrarySort.Name;
        Assert.False(vm.SortDescending); // names from A
        Assert.Equal("apple demo desktop editor zebra", Titles(vm));

        vm.SortByCommand.Execute(LibrarySort.Name);
        Assert.True(vm.SortDescending);
        Assert.Equal("zebra editor desktop demo apple", Titles(vm));

        vm.SortByCommand.Execute(LibrarySort.Size);
        Assert.Equal((LibrarySort.Size, true), (vm.Sort, vm.SortDescending)); // biggest first
        Assert.Equal("demo desktop zebra editor apple", Titles(vm));

        vm.ToggleSortDirectionCommand.Execute(null);
        Assert.Equal("apple editor zebra desktop demo", Titles(vm));
    });

    [Fact]
    public void View_size_and_sort_are_remembered_and_changing_the_view_keeps_the_items() => StaRunner.Run(() =>
    {
        var library = Library();
        var vm = ViewModel(library, Settings());
        var items = vm.Items;

        vm.IsListView = true;
        vm.IsLargeTiles = true;

        Assert.Same(items, vm.Items); // only the look changed: no reload, selection and scrolling stay
        Assert.Equal(LibraryView.List, vm.View);
        Assert.Equal(232, vm.ThumbnailHeight);

        vm.Sort = LibrarySort.App;

        var saved = Settings().Current.Library; // a fresh store reads the file
        Assert.Equal((LibraryView.List, LibraryTileSize.Large, LibrarySort.App, false), (saved.View, saved.TileSize, saved.Sort, saved.SortDescending));

        var reopened = ViewModel(library, Settings());
        Assert.True(reopened.IsListView);
        Assert.True(reopened.IsLargeTiles);
        Assert.Equal(LibrarySort.App, reopened.Sort);
        Assert.Equal("desktop", reopened.Items.Last().Title); // no app sorts last
    });

    [Fact]
    public void Opening_the_library_does_not_write_the_settings() => StaRunner.Run(() =>
    {
        ViewModel(Library(), Settings());

        Assert.False(File.Exists(_paths.SettingsFile));
    });

    [Fact]
    public void Heading_names_the_type_and_the_app()
    {
        var all = LibraryFacet.ForType(LibraryFilter.All, "All");
        var gifs = LibraryFacet.ForType(LibraryFilter.Gifs, "GIFs");

        Assert.Equal("Everything", LibraryViewModel.HeadingFor(all, LibraryFacet.AllApps()));
        Assert.Equal("Everything", LibraryViewModel.HeadingFor(null, LibraryFacet.AllApps()));
        Assert.Equal("GIFs from Google Chrome", LibraryViewModel.HeadingFor(gifs, LibraryFacet.ForApp("chrome", "Google Chrome")));
        Assert.Equal("Everything without an app", LibraryViewModel.HeadingFor(all, LibraryFacet.NoApp()));
    }

    [Theory]
    [InlineData(1, false, LibrarySort.Date, true, "", "1 item · newest first")]
    [InlineData(9, false, LibrarySort.Name, false, "", "9 items · by name, A to Z")]
    [InlineData(2000, true, LibrarySort.Date, true, "", "First 2,000 items · newest first")]
    [InlineData(3, false, LibrarySort.Size, true, " invoice ", "3 items matching \"invoice\" · largest first")]
    public void Heading_details_say_how_many_and_in_what_order(int count, bool truncated, LibrarySort sort, bool descending, string search, string expected) =>
        Assert.Equal(expected, LibraryViewModel.DetailsFor(count, truncated, sort, descending, search));
}
