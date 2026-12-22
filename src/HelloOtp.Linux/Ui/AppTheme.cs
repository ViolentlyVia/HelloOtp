using System.Globalization;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using HelloOtp.Linux.Platform;

namespace HelloOtp.Linux.Ui;

/// <summary>
/// Light, dark, or following the desktop. Following the desktop reads KDE's own colour scheme from
/// kdeglobals and watches it, so a change in System Settings applies straight away.
/// </summary>
internal static class AppTheme
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    private static string _choice = System;
    private static FileSystemWatcher? _watcher;

    public static string Normalize(string? choice) => choice is Light or Dark ? choice : System;

    public static string KdeGlobalsPath => Paths.Resolve("XDG_CONFIG_HOME", ".config", "kdeglobals");

    public static void Apply(string? choice)
    {
        _choice = Normalize(choice);
        if (Application.Current is { } app)
            app.RequestedThemeVariant = Resolve(_choice, _choice == System ? ReadKdeIsDark(KdeGlobalsPath) : null);
        if (_choice == System)
            Watch();
    }

    internal static ThemeVariant Resolve(string choice, bool? desktopIsDark) => choice switch
    {
        Dark => ThemeVariant.Dark,
        Light => ThemeVariant.Light,
        // Not a KDE desktop: let Avalonia ask the desktop portal.
        _ => desktopIsDark switch
        {
            true => ThemeVariant.Dark,
            false => ThemeVariant.Light,
            null => ThemeVariant.Default,
        },
    };

    private static bool? ReadKdeIsDark(string path)
    {
        try
        {
            return File.Exists(path) ? ParseKdeGlobals(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Dark when the window background of the KDE colour scheme is dark, or failing that when the scheme's name says so.</summary>
    internal static bool? ParseKdeGlobals(string text)
    {
        var section = "";
        string? background = null;
        string? schemeName = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                continue;
            }
            var equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (section == "Colors:Window" && key == "BackgroundNormal")
                background = value;
            else if (section == "General" && key == "ColorScheme")
                schemeName = value;
        }

        if (background != null)
        {
            var parts = background.Split(',');
            if (parts.Length >= 3
                && byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var red)
                && byte.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var green)
                && byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var blue))
            {
                var luminance = (0.2126 * red + 0.7152 * green + 0.0722 * blue) / 255;
                return luminance < 0.5;
            }
        }
        return schemeName == null ? null : schemeName.Contains("Dark", StringComparison.OrdinalIgnoreCase);
    }

    private static void Watch()
    {
        if (_watcher != null)
            return;
        var directory = Path.GetDirectoryName(KdeGlobalsPath);
        if (directory == null || !Directory.Exists(directory))
            return;
        try
        {
            _watcher = new FileSystemWatcher(directory, "kdeglobals")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            // KDE saves by writing a new file and renaming it over the old one.
            FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(Refresh);
            _watcher.Changed += changed;
            _watcher.Created += changed;
            _watcher.Renamed += (_, _) => Dispatcher.UIThread.Post(Refresh);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException)
        {
            _watcher = null;
        }
    }

    private static void Refresh()
    {
        if (_choice == System)
            Apply(System);
    }
}
