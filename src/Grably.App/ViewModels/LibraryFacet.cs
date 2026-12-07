using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Grably.App.ViewModels;

/// <summary>
/// One entry in the Library's sidebar: a type (all, screenshots, recordings, GIFs) or an app the captures came from,
/// with how many items it has. Entries are kept across refreshes and only their count changes, so the sidebar's
/// selection stays put.
/// </summary>
public sealed partial class LibraryFacet : ObservableObject
{
    /// <summary>The key of the "All apps" entry.</summary>
    public const string AllAppsKey = "*";

    /// <summary>The key of the entry for items with no app.</summary>
    public const string NoAppKey = "";

    private LibraryFacet(string key, string label, LibraryFilter? type, string? app)
    {
        Key = key;
        Label = label;
        Type = type;
        App = app;
    }

    /// <summary>Identifies the entry between refreshes: the type's name, or the app's process name in upper case.</summary>
    public string Key { get; }

    /// <summary>The type an entry of the type list stands for; null in the app list.</summary>
    public LibraryFilter? Type { get; }

    /// <summary>The app's process name; null for "All apps" and for the items with no app.</summary>
    public string? App { get; }

    /// <summary>The entry for items with no app (a whole screen, or a file found on disk).</summary>
    public bool IsNoApp => Type is null && Key == NoAppKey;

    [ObservableProperty]
    public partial string Label { get; set; }

    [ObservableProperty]
    public partial int Count { get; set; }

    /// <summary>The app's icon, once one was saved; null shows a generic one (and nothing for types).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    public partial ImageSource? Icon { get; set; }

    public bool HasIcon => Icon is not null;

    public static LibraryFacet ForType(LibraryFilter type, string label) => new(type.ToString(), label, type, null);

    public static LibraryFacet AllApps() => new(AllAppsKey, "All apps", null, null);

    public static LibraryFacet NoApp() => new(NoAppKey, "Other", null, null);

    public static LibraryFacet ForApp(string app, string? label = null) => new(KeyOf(app), label ?? app, null, app);

    /// <summary>What screen readers say for the entry: "Google Chrome, 3".</summary>
    public override string ToString() => $"{Label}, {Count}";

    /// <summary>The key of an app's entry: apps whose names differ only in case are one app, as in the library.</summary>
    public static string KeyOf(string? app) => string.IsNullOrEmpty(app) ? NoAppKey : app.ToUpperInvariant();
}
