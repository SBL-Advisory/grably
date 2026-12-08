using Grably.App.Capture;
using Grably.App.Editor;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.App.Text;
using Grably.App.ViewModels;
using Grably.App.Views;
using Grably.Core.Settings;
using Grably.Platform.Capture;
using Grably.Platform.Hotkeys;
using Grably.Platform.Shell;
using Grably.Platform.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Grably.App.Hosting;

internal static class ServiceRegistration
{
    public static IServiceCollection AddGrablyApp(this IServiceCollection services)
    {
        // Core and Platform
        services.AddSingleton<SettingsStore>();
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<StartupRegistration>();
        services.AddSingleton<ForegroundWindowTracker>(); // created on the UI thread at startup (needs its message loop)

        // Shell
        services.AddSingleton<App>();
        services.AddSingleton<ThemeController>();
        services.AddSingleton<UserNotifications>();
        services.AddSingleton<AppCommands>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<TrayIconController>();
        services.AddSingleton<HotkeyController>();

        // Capture and editing
        services.AddSingleton<ScreenshotService>();
        services.AddSingleton<CaptureDelivery>();
        services.AddSingleton<EditorService>();
        services.AddSingleton<LibraryService>();
        services.AddSingleton<AppSources>();
        services.AddSingleton<LibraryActions>();
        services.AddSingleton<OcrService>();
        services.AddSingleton<TextCaptureService>();
        services.AddSingleton<TextIndexer>();
        services.AddSingleton<ScrollingCaptureService>();
        services.AddSingleton<StepCaptureService>();
        services.AddSingleton<ScreenToolsService>();
        services.AddSingleton<PinService>();
        services.AddSingleton<CaptureFileNames>();
        services.AddSingleton<Sharing.UploaderStore>();
        services.AddSingleton<Sharing.ShareService>();
        services.AddSingleton<Recording.RecordingController>();
        services.AddSingleton<Recording.StreamKeyStore>();
        services.AddSingleton<Recording.YouTubeTokenStore>();
        services.AddSingleton<Recording.YouTubeAccount>();
        services.AddSingleton<Trim.TrimService>();
        services.AddSingleton<Captions.CaptionService>();

        // Windows and view models
        services.AddTransient<LibraryWindow>();
        services.AddTransient<LibraryViewModel>();
        services.AddTransient<SettingsWindow>();
        services.AddTransient<SettingsViewModel>();
        return services;
    }
}
