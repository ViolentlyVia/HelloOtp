namespace HelloOtp.Linux.Platform;

/// <summary>Where HelloOtp keeps its files, following the XDG base directory rules.</summary>
internal static class Paths
{
    /// <summary>The installed program, as the package and the AppArmor profile name it.</summary>
    public const string InstalledExecutable = "/usr/lib/hellootp/hellootp";
    public const string Launcher = "/usr/bin/hellootp";
    public const string DesktopFileName = "io.github.violentlyvia.hellootp.desktop";

    public static string DataDirectory => Resolve("XDG_DATA_HOME", ".local/share", "hellootp");

    public static string ConfigDirectory => Resolve("XDG_CONFIG_HOME", ".config", "hellootp");

    public static string AutostartFile => Path.Combine(Resolve("XDG_CONFIG_HOME", ".config", "autostart"), DesktopFileName);

    /// <summary>A private per-login folder for the single-instance lock, or the data folder if there is none.</summary>
    public static string RuntimeDirectory
    {
        get
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return !string.IsNullOrEmpty(runtime) && Path.IsPathRooted(runtime) ? runtime : DataDirectory;
        }
    }

    internal static string Resolve(string variable, string fallback, string leaf, Func<string, string?>? environment = null, string? home = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = environment(variable);
        // The XDG rules say a relative value is invalid and must be ignored.
        if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root))
            root = Path.Combine(home, fallback);
        return Path.Combine(root, leaf);
    }
}

/// <summary>Starts HelloOtp at login through the desktop's autostart folder.</summary>
internal static class Autostart
{
    internal const string Entry = """
        [Desktop Entry]
        Type=Application
        Name=HelloOtp
        Comment=Two-factor codes behind your fingerprint or password
        Exec=/usr/bin/hellootp
        Icon=hellootp
        Terminal=false
        X-GNOME-Autostart-enabled=true
        """;

    public static bool IsEnabled
    {
        get => File.Exists(Paths.AutostartFile);
        set
        {
            if (value)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Paths.AutostartFile)!);
                File.WriteAllText(Paths.AutostartFile, Entry + "\n");
            }
            else
            {
                File.Delete(Paths.AutostartFile);
            }
        }
    }
}
