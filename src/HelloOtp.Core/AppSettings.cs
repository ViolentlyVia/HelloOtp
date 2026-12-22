using System.Text.Json;

namespace HelloOtp.Core;

/// <summary>Non-secret preferences: where the icon sits, whether it is minimized to the tray, and where sync files live.</summary>
public sealed class AppSettings
{
    public string? SyncFolder { get; set; }
    public string? SyncFile { get; set; }
    public bool HideFloatingIcon { get; set; }
    public string? IconDevice { get; set; }
    public int IconOffsetX { get; set; }
    public int IconOffsetY { get; set; }

    /// <summary>"light", "dark", or null to follow the desktop. Used by the Linux app.</summary>
    public string? Theme { get; set; }

    private static string PathIn(string directory) => Path.Combine(directory, "settings.json");

    public static AppSettings Load(string directory)
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathIn(directory))) ?? new AppSettings();
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathIn(directory), JsonSerializer.Serialize(this));
    }
}
