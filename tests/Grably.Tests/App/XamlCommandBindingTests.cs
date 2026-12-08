using System.Reflection;
using System.Text.RegularExpressions;
using Grably.App.ViewModels;

namespace Grably.Tests.App;

/// <summary>
/// WPF ignores a binding to a command that does not exist, so a button bound to one silently does nothing (the dock's
/// Pick a colour and Measure once did). Every command a window binds must be a property of its view model.
/// </summary>
public sealed partial class XamlCommandBindingTests
{
    [Theory]
    [InlineData("src/Grably.App/Views/LibraryWindow.xaml", typeof(LibraryViewModel))]
    [InlineData("src/Grably.App/Views/SettingsWindow.xaml", typeof(SettingsViewModel))]
    public void Every_bound_command_exists_on_the_view_model(string xaml, Type viewModel)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), xaml));
        var bound = CommandBinding().Matches(text).Select(m => m.Groups["name"].Value).Distinct().ToList();
        var properties = viewModel.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToHashSet();

        Assert.NotEmpty(bound);
        Assert.Equal([], bound.Where(name => !properties.Contains(name)).ToArray()); // names the missing ones
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Grably.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("Grably.slnx not found above the test folder");
    }

    /// <summary>A command bound on the window's own data context: <c>{Binding XCommand}</c> or <c>{Binding DataContext.XCommand, ...}</c>.</summary>
    [GeneratedRegex(@"\{Binding (?:Path=)?(?:DataContext\.)?(?<name>[A-Za-z]+Command)\b")]
    private static partial Regex CommandBinding();
}
