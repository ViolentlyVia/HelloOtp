using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

/// <summary>
/// Takes a screenshot through the desktop portal. On Wayland this is the only way an app may see
/// the screen, and KDE shows its own screenshot dialog so you choose what is captured.
/// </summary>
internal static class ScreenshotPortal
{
    /// <summary>The path of the saved screenshot, which the caller must delete, or null if cancelled.</summary>
    public static async Task<(string? Path, string? Error)> TakeAsync()
    {
        try
        {
            var (code, uri) = await Portal.RequestAsync("org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}",
                (ref MessageWriter writer, string token) =>
                {
                    writer.WriteString("");
                    var options = writer.WriteDictionaryStart();
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("handle_token");
                    writer.WriteVariantString(token);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("interactive");
                    writer.WriteVariantBool(true);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("modal");
                    writer.WriteVariantBool(true);
                    writer.WriteDictionaryEnd(options);
                },
                results => results.TryGetValue("uri", out var value) ? value.GetString() : null);

            if (code != 0 || uri == null)
                return (null, null);
            return (new Uri(uri).LocalPath, null);
        }
        catch (DBusErrorReplyException e)
        {
            return (null, $"The desktop screenshot service refused the request: {e.ErrorMessage}");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or DBusExceptionBase or UriFormatException)
        {
            return (null, e.Message);
        }
    }
}
