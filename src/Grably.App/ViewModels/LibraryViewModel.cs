using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core.Capture;
using Grably.Core.Hotkeys;
using Grably.Core.Library;
using Grably.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Grably.App.ViewModels;

public enum LibraryFilter
{
    All,
    Screenshots,
    Recordings,
    Gifs,
    Sounds,
}

/// <summary>A choice in the Library's sort menu.</summary>
public sealed record LibrarySortOption(LibrarySort Sort, string Label)
{
    /// <summary>What screen readers say for the choice.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// The Library main window: the captures as a grid or a list, with search, sorting, the type and app filters of
/// the sidebar, and the capture buttons.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly AppCommands _commands;
    private readonly SettingsStore _settings;
    private readonly LibraryService _library;
    private readonly LibraryActions _actions;
    private readonly AppSources _appSources;
    private readonly Recording.StreamKeyStore _streamKeys;
    private readonly Recording.YouTubeAccount _youTube;
    private readonly ILogger<LibraryViewModel> _logger;
    private readonly LibraryFacet _allApps = LibraryFacet.AllApps();
    private bool _loadFailed;
    private int _generation;
    private CancellationTokenSource? _fileCheck;
    private ShownKey? _shown;

    /// <summary>Off while the saved view is loaded (and for UI snapshots), so only the user's own changes are saved.</summary>
    private bool _remember;

    /// <summary>Set while the view model changes a filter itself, so the change does not start a second refresh.</summary>
    private bool _quiet;

    /// <summary>Far beyond normal use; past it the grid says so and search still finds older captures.</summary>
    public const int MaxShown = 20_000;
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public LibraryViewModel(
        AppCommands commands, SettingsStore settings, LibraryService library, LibraryActions actions, Recording.StreamKeyStore streamKeys,
        Recording.YouTubeAccount youTube, AppSources apps, ILogger<LibraryViewModel> logger)
    {
        _commands = commands;
        _appSources = apps;
        _settings = settings;
        _library = library;
        _actions = actions;
        _streamKeys = streamKeys;
        _youTube = youTube;
        _logger = logger;
        CanGoLive = LiveIsSetUp;
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            Refresh();
        };

        Types =
        [
            LibraryFacet.ForType(LibraryFilter.All, "All"),
            LibraryFacet.ForType(LibraryFilter.Screenshots, "Screenshots"),
            LibraryFacet.ForType(LibraryFilter.Recordings, "Recordings"),
            LibraryFacet.ForType(LibraryFilter.Gifs, "GIFs"),
            LibraryFacet.ForType(LibraryFilter.Sounds, "Sound"),
        ];
        Apps = [_allApps];
        _quiet = true;
        SelectedType = Types[0];
        SelectedApp = _allApps;
        var saved = _settings.Current.Library;
        View = saved.View;
        TileSize = saved.TileSize;
        Sort = saved.Sort;
        SortDescending = saved.SortDescending;
        _quiet = false;
        _remember = true;

        _library.Changed += OnLibraryChanged;
        _appSources.IconSaved += OnLibraryChanged; // a new icon is shown by a refresh like any change
        _youTube.Changed += OnYouTubeChanged;
        Refresh();
    }

    /// <summary>Signing in or out shows or hides Go live at once. Raised on any thread.</summary>
    private void OnYouTubeChanged(object? sender, EventArgs e) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => CanGoLive = LiveIsSetUp);

    /// <summary>What the grid was last filled with; a refresh with the same key updates it in place.</summary>
    private sealed record ShownKey(string Search, LibraryFilter Filter, string App, LibrarySort Sort, bool Descending);

    /// <summary>Replaced on a new search, filter or sort; updated in place otherwise, so selection and scrolling survive.</summary>
    [ObservableProperty]
    public partial ObservableCollection<LibraryItemViewModel> Items { get; private set; } = [];

    /// <summary>The sidebar's types, with their counts (among the chosen app's items, when one is chosen).</summary>
    public IReadOnlyList<LibraryFacet> Types { get; }

    /// <summary>"All apps", then each app items came from, most items first, with "Other" for items with no app.</summary>
    public ObservableCollection<LibraryFacet> Apps { get; }

    [ObservableProperty]
    public partial LibraryFacet? SelectedType { get; set; }

    [ObservableProperty]
    public partial LibraryFacet? SelectedApp { get; set; }

    public IReadOnlyList<LibrarySortOption> SortOptions { get; } =
    [
        new(LibrarySort.Date, "Date"),
        new(LibrarySort.Name, "Name"),
        new(LibrarySort.Size, "Size"),
        new(LibrarySort.Type, "Type"),
        new(LibrarySort.App, "App"),
        new(LibrarySort.Length, "Length"),
    ];

    [ObservableProperty]
    public partial LibrarySort Sort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDirectionTip), nameof(SortDirectionSymbol))]
    public partial bool SortDescending { get; set; }

    public string SortDirectionTip => SortDescending ? "Descending (click for ascending)" : "Ascending (click for descending)";

    public Wpf.Ui.Controls.SymbolRegular SortDirectionSymbol =>
        SortDescending ? Wpf.Ui.Controls.SymbolRegular.ArrowSortDown24 : Wpf.Ui.Controls.SymbolRegular.ArrowSortUp24;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGridView), nameof(IsListView))]
    public partial LibraryView View { get; set; }

    public bool IsGridView
    {
        get => View == LibraryView.Grid;
        set
        {
            if (value)
            {
                View = LibraryView.Grid;
            }
        }
    }

    public bool IsListView
    {
        get => View == LibraryView.List;
        set
        {
            if (value)
            {
                View = LibraryView.List;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TileItemSize), nameof(ThumbnailHeight), nameof(IsSmallTiles), nameof(IsMediumTiles), nameof(IsLargeTiles))]
    public partial LibraryTileSize TileSize { get; set; }

    /// <summary>The space each tile takes in the grid, padding and margin included.</summary>
    public Size TileItemSize => TileSize switch
    {
        LibraryTileSize.Small => new Size(188, 178),
        LibraryTileSize.Large => new Size(388, 322),
        _ => new Size(268, 244),
    };

    /// <summary>The height of a tile's picture. Thumbnails are 360x240, enough for the large tiles.</summary>
    public double ThumbnailHeight => TileSize switch
    {
        LibraryTileSize.Small => 100,
        LibraryTileSize.Large => 232,
        _ => 156,
    };

    public bool IsSmallTiles
    {
        get => TileSize == LibraryTileSize.Small;
        set => SetTileSize(value, LibraryTileSize.Small);
    }

    public bool IsMediumTiles
    {
        get => TileSize == LibraryTileSize.Medium;
        set => SetTileSize(value, LibraryTileSize.Medium);
    }

    public bool IsLargeTiles
    {
        get => TileSize == LibraryTileSize.Large;
        set => SetTileSize(value, LibraryTileSize.Large);
    }

    private void SetTileSize(bool chosen, LibraryTileSize size)
    {
        if (chosen)
        {
            TileSize = size;
        }
    }

    /// <summary>The library has more matching items than the grid shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TruncatedText))]
    public partial bool IsTruncated { get; set; }

    public string TruncatedText => Sort == LibrarySort.Date && SortDescending
        ? $"Showing the newest {MaxShown:N0} captures. Search to find older ones."
        : $"Showing the first {MaxShown:N0} captures in this order. Search, or choose a type or an app, to find the others.";

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial LibraryFilter Filter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MissingText))]
    public partial int MissingCount { get; set; }

    public string MissingText => MissingCount == 1
        ? "1 item is no longer on disk. It was moved or deleted outside Grably."
        : $"{MissingCount} items are no longer on disk. They were moved or deleted outside Grably.";

    /// <summary>The heading over the grid: what is shown, such as "Everything", "Screenshots" or "GIFs from Google Chrome".</summary>
    [ObservableProperty]
    public partial string Heading { get; private set; } = "Everything";

    /// <summary>Under the heading: how many items, and in what order ("9 items · newest first").</summary>
    [ObservableProperty]
    public partial string HeadingDetails { get; private set; } = string.Empty;

    public static string HeadingFor(LibraryFacet? type, LibraryFacet app)
    {
        var what = type?.Type is null or LibraryFilter.All ? "Everything" : type.Label;
        return app.Key == LibraryFacet.AllAppsKey ? what
            : app.IsNoApp ? $"{what} without an app"
            : $"{what} from {app.Label}";
    }

    public static string DetailsFor(int count, bool truncated, LibrarySort sort, bool descending, string search)
    {
        var items = count == 1 ? "1 item" : $"{(truncated ? "First " : string.Empty)}{count:N0} items";
        var order = (sort, descending) switch
        {
            (LibrarySort.Date, true) => "newest first",
            (LibrarySort.Date, false) => "oldest first",
            (LibrarySort.Name, false) => "by name, A to Z",
            (LibrarySort.Name, true) => "by name, Z to A",
            (LibrarySort.Size, true) => "largest first",
            (LibrarySort.Size, false) => "smallest first",
            (LibrarySort.Length, true) => "longest first",
            (LibrarySort.Length, false) => "shortest first",
            (LibrarySort.Type, _) => "by type",
            _ => "by app",
        };
        var matching = string.IsNullOrWhiteSpace(search) ? string.Empty : $" matching \"{search.Trim()}\"";
        return $"{items}{matching} · {order}";
    }

    /// <summary>The capture hotkey shown on the dock's Capture button, or nothing when it is off.</summary>
    public string CaptureHotkey =>
        _settings.Current.Hotkeys.TryGetValue(HotkeyAction.CaptureRegion, out var gesture) && !gesture.IsNone ? gesture.ToString() : string.Empty;

    /// <summary>True when the library has nothing at all (not just nothing matching the search).</summary>
    [ObservableProperty]
    public partial bool IsLibraryEmpty { get; set; }

    [ObservableProperty]
    public partial bool HasNoResults { get; set; }

    public string EmptyTitle => _loadFailed ? "The library could not be opened" : "No captures yet";

    public string EmptyHint
    {
        get
        {
            if (_loadFailed)
            {
                return "Your captures are still in their folders. Grably tries again each time this window is opened; details are in the log.";
            }

            var region = Describe(HotkeyAction.CaptureRegion);
            var record = Describe(HotkeyAction.ToggleRecording);
            return $"Press {region} to capture part of the screen, or {record} to start a recording. "
                + "Everything you capture shows up here.";
        }
    }

    /// <summary>Stops listening to the library (the window closed).</summary>
    public void Detach()
    {
        _library.Changed -= OnLibraryChanged;
        _appSources.IconSaved -= OnLibraryChanged;
        _youTube.Changed -= OnYouTubeChanged;
    }

    /// <summary>
    /// Going live is ready (signed in to YouTube when that is the chosen way, otherwise a stream key is saved), so the
    /// Go live button shows. Checked again whenever the window is activated, which follows closing Settings, and when
    /// the YouTube sign-in changes.
    /// </summary>
    [ObservableProperty]
    public partial bool CanGoLive { get; set; }

    /// <summary>The Go live button's tooltip, with its hotkey when one is set.</summary>
    public string GoLiveTip => _settings.Current.Hotkeys.TryGetValue(HotkeyAction.GoLive, out var gesture) && !gesture.IsNone
        ? $"Stream to YouTube ({gesture})"
        : "Stream to YouTube";

    private bool LiveIsSetUp => _youTube.IsReadyToGoLive(_settings.Current.Streaming, _streamKeys);

    /// <summary>Reloads the grid from the library. Safe to call often (the window calls it when activated).</summary>
    public void Refresh()
    {
        CanGoLive = LiveIsSetUp;
        OnPropertyChanged(nameof(GoLiveTip));
        OnPropertyChanged(nameof(CaptureHotkey));
        _ = RefreshAsync();
    }

    private static LibraryItemKind? KindOf(LibraryFilter filter) => filter switch
    {
        LibraryFilter.Screenshots => LibraryItemKind.Screenshot,
        LibraryFilter.Recordings => LibraryItemKind.Recording,
        LibraryFilter.Gifs => LibraryItemKind.Gif,
        LibraryFilter.Sounds => LibraryItemKind.Audio,
        _ => null,
    };

    private async Task RefreshAsync()
    {
        var generation = ++_generation;
        var kind = KindOf(Filter);

        IReadOnlyList<LibraryItem> found;
        try
        {
            var repository = _library.Repository;
            var apps = repository.AppCounts(kind);

            // The chosen app may have no items of this type, or none left at all: show all apps again.
            var app = SelectedApp ?? _allApps;
            if (app != _allApps && !apps.Any(a => LibraryFacet.KeyOf(a.App) == app.Key))
            {
                app = _allApps;
            }

            found = repository.Query(new LibraryQuery(SearchText, kind, Limit: MaxShown)
            {
                SourceApp = app.App,
                NoSourceApp = app.IsNoApp,
                Sort = Sort,
                Descending = SortDescending,
            });
            var kinds = repository.KindCounts(app.App, app.IsNoApp);
            IsLibraryEmpty = repository.Count() == 0;
            _loadFailed = false;
            ShowCounts(kinds, apps, app);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Could not read the library");
            _library.ReportError(ex);
            found = [];
            IsLibraryEmpty = true;
            _loadFailed = true;
        }

        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint)); // the hotkeys it names may have changed in Settings
        OnPropertyChanged(nameof(TruncatedText)); // it names the order

        // Keep the tiles of unchanged items (their selection, thumbnail and place in the scroll).
        var existing = Items.ToDictionary(t => t.Item.Id);
        var tiles = found.Select(item => existing.TryGetValue(item.Id, out var tile) && tile.Item == item ? tile : new LibraryItemViewModel(item)).ToList();

        // Every item of an app goes by the app's sidebar name, which older items (saved without one) do not have.
        var named = Apps.Where(a => a.App is not null).ToDictionary(a => a.Key);
        foreach (var tile in tiles)
        {
            var facet = named.GetValueOrDefault(LibraryFacet.KeyOf(tile.Item.SourceApp));
            tile.SetApp(facet?.Label, facet?.Icon);
        }

        var shown = new ShownKey(SearchText, Filter, (SelectedApp ?? _allApps).Key, Sort, SortDescending);
        if (_shown == shown)
        {
            Sync(Items, tiles);
        }
        else
        {
            Items = new ObservableCollection<LibraryItemViewModel>(tiles);
            _shown = shown;
        }

        IsTruncated = found.Count >= MaxShown;
        HasNoResults = !IsLibraryEmpty && tiles.Count == 0;
        Heading = HeadingFor(SelectedType, SelectedApp ?? _allApps);
        HeadingDetails = DetailsFor(tiles.Count, IsTruncated, Sort, SortDescending, SearchText);

        // Checking files can take seconds (an offline network folder), so it runs off the UI thread, stops when a
        // newer refresh starts, and looks at each folder once: a folder that is gone means all its files are.
        _fileCheck?.Cancel();
        var check = _fileCheck = new CancellationTokenSource();
        (bool Missing, bool Editable)[] states;
        try
        {
            states = await Task.Run(() => CheckFiles(tiles, check.Token), check.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (generation != _generation)
        {
            return; // a newer refresh owns the grid now
        }

        for (var i = 0; i < tiles.Count; i++)
        {
            tiles[i].SetFileState(states[i].Missing, states[i].Editable);
        }

        MissingCount = states.Count(s => s.Missing);
    }

    private static (bool Missing, bool Editable)[] CheckFiles(List<LibraryItemViewModel> tiles, CancellationToken cancel)
    {
        var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Exists(string? path)
        {
            cancel.ThrowIfCancellationRequested();
            if (path is null || Path.GetDirectoryName(path) is not { } folder)
            {
                return false;
            }

            if (!folders.TryGetValue(folder, out var folderExists))
            {
                folders[folder] = folderExists = Directory.Exists(folder);
            }

            return folderExists && File.Exists(path);
        }

        return tiles.Select(t =>
        {
            var file = Exists(t.Item.FilePath);
            var project = Exists(t.Item.ProjectPath);
            return (Missing: t.Item.FilePath is null ? !project : !file && !project, Editable: project);
        }).ToArray();
    }

    /// <summary>
    /// Puts the counts into the sidebar, reusing its entries so the selection stays; <paramref name="app"/> is the
    /// app the items were filtered by, which becomes the selection (it is "All apps" when the chosen one went away).
    /// </summary>
    private void ShowCounts(IReadOnlyDictionary<LibraryItemKind, int> kinds, IReadOnlyList<LibraryAppCount> apps, LibraryFacet app)
    {
        foreach (var type in Types)
        {
            type.Count = KindOf(type.Type!.Value) is { } kind ? kinds.GetValueOrDefault(kind) : kinds.Values.Sum();
        }

        var existing = Apps.ToDictionary(a => a.Key);
        var wanted = new List<LibraryFacet> { _allApps };
        _allApps.Count = apps.Sum(a => a.Count);
        foreach (var count in apps)
        {
            var key = LibraryFacet.KeyOf(count.App);
            if (!existing.TryGetValue(key, out var facet))
            {
                facet = count.App is null ? LibraryFacet.NoApp() : LibraryFacet.ForApp(count.App, count.Label);
            }
            else if (count.Label is { } label)
            {
                facet.Label = label; // named as on its newest item that has a name
            }

            if (count.App is not null)
            {
                facet.Icon = _appSources.Icon(count.App);
            }

            facet.Count = count.Count;
            wanted.Add(facet);
        }

        // The no-app entry reads best last, whatever its count.
        if (wanted.FirstOrDefault(f => f.IsNoApp) is { } none)
        {
            wanted.Remove(none);
            wanted.Add(none);
        }

        _quiet = true;
        try
        {
            SelectedApp = app; // before the old entry can leave the list, which would clear the selection
            Sync(Apps, wanted);
        }
        finally
        {
            _quiet = false;
        }
    }

    /// <summary>Makes <paramref name="target"/> equal <paramref name="wanted"/> with as few changes as possible.</summary>
    private static void Sync<T>(ObservableCollection<T> target, List<T> wanted)
        where T : class
    {
        var keep = new HashSet<T>(wanted);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], wanted[i]))
            {
                continue;
            }

            var at = target.IndexOf(wanted[i]);
            if (at >= 0)
            {
                target.Move(at, i);
            }
            else
            {
                target.Insert(i, wanted[i]);
            }
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    partial void OnFilterChanged(LibraryFilter value)
    {
        _quiet = true;
        SelectedType = Types.First(t => t.Type == value);
        _quiet = false;
        Refresh();
    }

    partial void OnSelectedTypeChanged(LibraryFacet? value)
    {
        if (!_quiet && value?.Type is { } type)
        {
            Filter = type;
        }
    }

    partial void OnSelectedAppChanged(LibraryFacet? value)
    {
        if (!_quiet && value is not null)
        {
            Refresh();
        }
    }

    partial void OnSortChanged(LibrarySort value)
    {
        if (_quiet)
        {
            return;
        }

        // Each sort starts in the direction people expect: newest, biggest and longest first, names from A.
        _quiet = true;
        SortDescending = value is LibrarySort.Date or LibrarySort.Size or LibrarySort.Length;
        _quiet = false;
        Remember();
        Refresh();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        if (!_quiet)
        {
            Remember();
            Refresh();
        }
    }

    partial void OnViewChanged(LibraryView value) => Remember();

    partial void OnTileSizeChanged(LibraryTileSize value) => Remember();

    /// <summary>Sorts by a list column: by it in its usual direction, or the other way when it is already the sort.</summary>
    /// <param name="sort">
    /// Nullable because WPF can ask whether the command can run before the button's parameter is set, and a command
    /// of a non-nullable value type would then answer no and leave the header disabled.
    /// </param>
    [RelayCommand]
    private void SortBy(LibrarySort? sort)
    {
        if (sort is null)
        {
            return;
        }

        if (Sort == sort)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            Sort = sort.Value;
        }
    }

    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    /// <summary>Shows the items as they would look with these choices, without saving them (UI snapshots).</summary>
    internal void ShowForSnapshot(LibraryView view, LibraryTileSize size, string? app = null)
    {
        _remember = false;
        View = view;
        TileSize = size;
        _quiet = true;
        Sort = LibrarySort.Date;
        SortDescending = true;
        if (app is not null && Apps.FirstOrDefault(a => a.Key == LibraryFacet.KeyOf(app)) is { } facet)
        {
            SelectedApp = facet;
        }

        _quiet = false;
        Refresh();
    }

    /// <summary>Saves the view, tile size and sort, so the Library opens the same way next time.</summary>
    private void Remember()
    {
        if (!_remember)
        {
            return;
        }

        var settings = _settings.Current;
        var saved = settings.Library;
        if (saved.View == View && saved.TileSize == TileSize && saved.Sort == Sort && saved.SortDescending == SortDescending)
        {
            return;
        }

        saved.View = View;
        saved.TileSize = TileSize;
        saved.Sort = Sort;
        saved.SortDescending = SortDescending;
        try
        {
            _settings.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not save the Library's view");
        }
    }

    [RelayCommand]
    private Task CaptureRegion() => _commands.CaptureFromLibraryAsync(CaptureKind.Region);

    [RelayCommand]
    private void Record() => _commands.ToggleRecording();

    [RelayCommand]
    private Task ScrollingCapture() => _commands.ScrollingCaptureFromLibraryAsync();

    [RelayCommand]
    private Task CaptureText() => _commands.CaptureTextFromLibraryAsync();

    [RelayCommand]
    private Task PickColour() => _commands.PickColourFromLibraryAsync();

    [RelayCommand]
    private Task Measure() => _commands.MeasureFromLibraryAsync();

    [RelayCommand]
    private void GoLive() => _commands.GoLive();

    /// <summary>The dock's "More captures": count down, then pick an area.</summary>
    public Task CaptureAfterAsync(int seconds) => _commands.CaptureFromLibraryAsync(delaySeconds: seconds);

    public Task RepeatLastAreaAsync() => _commands.CaptureFromLibraryAsync(repeatLastArea: true);

    public Task CaptureAndPinAsync() => _commands.CaptureAndPinFromLibraryAsync();

    public Task StepCaptureAsync() => _commands.StepCaptureFromLibraryAsync();

    /// <summary>The item menu's Pin to screen (screenshots only).</summary>
    public void Pin(LibraryItemViewModel? item)
    {
        if (item is not null)
        {
            _actions.Pin(item.Item);
        }
    }

    public Task CaptureFixedSizeAsync(Core.Geometry.PixelSize size) => _commands.CaptureFromLibraryAsync(fixedSize: size);

    /// <summary>The fixed sizes the dock offers: the built-in ones, then the user's own.</summary>
    public IReadOnlyList<Core.Geometry.PixelSize> FixedSizes()
    {
        var own = _commands.UserFixedSize();
        return [.. Core.Capture.CaptureAreas.Presets.Where(p => p != own), own];
    }

    [RelayCommand]
    private void OpenSettings() => _commands.OpenSettings();

    [RelayCommand]
    private void Open(LibraryItemViewModel? item)
    {
        if (item is not null)
        {
            _actions.Open(item.Item);
        }
    }

    [RelayCommand]
    private void CopyImage(LibraryItemViewModel? item)
    {
        if (item is not null)
        {
            _actions.CopyImage(item.Item);
        }
    }

    /// <summary>Saves the sound of the recordings among <paramref name="items"/> as M4A files (the Library's menu).</summary>
    public Task SaveSoundAsync(IReadOnlyCollection<LibraryItemViewModel> items) => _actions.SaveSoundAsync(items.Select(i => i.Item).ToList());

    public void MakeCaptions(IReadOnlyCollection<LibraryItemViewModel> items) => _actions.MakeCaptions(items.Select(i => i.Item).ToList());

    /// <summary>Combine images is offered when the selection holds two or more screenshots still on disk.</summary>
    public static bool CanCombine(IEnumerable<LibraryItemViewModel> items) => items.Count(i => i.Item.Kind == LibraryItemKind.Screenshot && !i.IsMissing) >= 2;

    /// <summary>Joins the screenshots among <paramref name="items"/> in the order the Library shows them, not the order they were clicked.</summary>
    public Task CombineAsync(IReadOnlyCollection<LibraryItemViewModel> items, Core.Imaging.CombineLayout layout) =>
        _actions.CombineAsync(InListOrder(Items, items).Select(i => i.Item).ToList(), layout);

    /// <summary><paramref name="items"/> sorted as <paramref name="listed"/> shows them; any not listed go last.</summary>
    public static IReadOnlyList<LibraryItemViewModel> InListOrder(IReadOnlyList<LibraryItemViewModel> listed, IEnumerable<LibraryItemViewModel> items)
    {
        var position = new Dictionary<LibraryItemViewModel, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < listed.Count; i++)
        {
            position.TryAdd(listed[i], i);
        }

        return [.. items.OrderBy(i => position.GetValueOrDefault(i, int.MaxValue))];
    }

    public Task ShareAsync(IReadOnlyCollection<LibraryItemViewModel> items) => _actions.ShareAsync(items.Select(i => i.Item).ToList());

    public void CopyLink(LibraryItemViewModel? item)
    {
        if (item is not null)
        {
            _actions.CopyLink(item.Item);
        }
    }

    [RelayCommand]
    private void CopyPath(LibraryItemViewModel? item)
    {
        if (item is not null)
        {
            _actions.CopyPath(item.Item);
        }
    }

    [RelayCommand]
    private void ShowInFolder(LibraryItemViewModel? item)
    {
        if (item is not null)
        {
            _actions.ShowInFolder(item.Item);
        }
    }

    [RelayCommand]
    private void RemoveMissing() => _actions.RemoveMissing(Items.Where(i => i.IsMissing).Select(i => i.Item));

    public bool Rename(LibraryItemViewModel item, string name) => _actions.Rename(item.Item, name);

    /// <param name="owner">The window that owns Windows' "delete permanently?" question, if one is needed.</param>
    public void Delete(IReadOnlyCollection<LibraryItemViewModel> items, nint owner) =>
        _actions.Delete(items.Select(i => i.Item).ToList(), owner);

    private void OnLibraryChanged(object? sender, EventArgs e) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(Refresh);

    private string Describe(HotkeyAction action) =>
        _settings.Current.Hotkeys.TryGetValue(action, out var gesture) && !gesture.IsNone
            ? gesture.ToString()
            : "the tray menu";
}
