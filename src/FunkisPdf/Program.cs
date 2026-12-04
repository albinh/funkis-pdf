using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using FunkisPdf.UI;

namespace FunkisPdf;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Already running: hand the files over to it and exit right away.
        if (SingleInstance.TryForward(args)) return;
        Crash.Start();
        L.Init();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Default; // follow the system's light/dark mode
    }

    public override void OnFrameworkInitializationCompleted()
    {
        MainWindow.InstallErrorHandling();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) => Crash.Stop();
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            var files = desktop.Args?.Where(a => !a.StartsWith('-')).ToArray() ?? [];
            desktop.MainWindow = new MainWindow(files.FirstOrDefault());
            if (files.Length > 1) Avalonia.Threading.Dispatcher.UIThread.Post(() => MainWindow.OpenFromElsewhere(files[1..]));
            SingleInstance.Listen(paths => Avalonia.Threading.Dispatcher.UIThread.Post(() => MainWindow.OpenFromElsewhere(paths)));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
