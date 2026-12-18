using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;
using AmbientBrightness.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace AmbientBrightness;

public sealed class App : Application
{
    private TrayApp? _trayApp;

    public static void ApplyTheme(string? theme)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = AppSettings.Load();
            Strings.SetLanguage(settings.Language);
            ApplyTheme(settings.Theme);
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _trayApp = new TrayApp(desktop, settings);
            desktop.Exit += (_, _) => _trayApp.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
