using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using HelloOtp.Linux.Platform;

namespace HelloOtp.Linux;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // No core dumps, and no debugger attach from other programs running as you.
        LinuxNative.MakeUndumpable();

        using var instance = SingleInstance.TryAcquire();
        if (instance == null)
        {
            Console.Error.WriteLine("HelloOtp is already running. Use its icon or the tray.");
            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect();
}

internal sealed class App : Application
{
    private Controller? _controller;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Default;
        Name = "HelloOtp";
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        _controller = new Controller(desktop);
        desktop.ShutdownRequested += async (_, _) =>
        {
            if (_controller != null)
                await _controller.StopAsync();
        };
        await _controller.StartAsync();
    }
}

/// <summary>One copy per login. The lock is released by the kernel if the process ends.</summary>
internal static class SingleInstance
{
    public static FileStream? TryAcquire()
    {
        try
        {
            Directory.CreateDirectory(Paths.RuntimeDirectory);
            // On Linux, FileShare.None takes an exclusive advisory lock on the file.
            return new FileStream(Path.Combine(Paths.RuntimeDirectory, "hellootp.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
