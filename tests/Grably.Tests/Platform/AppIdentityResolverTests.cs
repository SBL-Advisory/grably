using System.Diagnostics;
using Grably.Platform.Capture;

namespace Grably.Tests.Platform;

/// <summary>Needs a real desktop session with some windows open.</summary>
[Trait("Category", "Desktop")]
public class AppIdentityResolverTests
{
    [Fact]
    public void Every_visible_window_resolves_to_a_named_app()
    {
        var windows = WindowEnumerator.GetVisibleWindows();
        Assert.NotEmpty(windows);

        var apps = windows.Select(AppIdentityResolver.Resolve).OfType<AppIdentity>().ToList();

        Assert.NotEmpty(apps);
        Assert.All(apps, app =>
        {
            Assert.False(string.IsNullOrWhiteSpace(app.ProcessName));
            Assert.False(string.IsNullOrWhiteSpace(app.DisplayName));
        });

        // A Store app is named after itself, never after the frame that hosts it, whenever it can be found.
        Assert.DoesNotContain(apps, app => app.AppUserModelId is not null && app.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(apps, app => app.ExecutablePath is not null);
    }

    [Fact]
    public void An_executable_gives_its_icon_and_a_missing_file_none()
    {
        using var self = Process.GetCurrentProcess();
        var path = self.MainModule!.FileName;

        Assert.True(AppIdentityResolver.WithExecutableIcon(path, icon => icon != 0));
        Assert.Equal(0, AppIdentityResolver.WithExecutableIcon(Path.Combine(Path.GetTempPath(), "no such file.exe"), icon => icon));
    }
}
