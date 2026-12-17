using System.Security.Cryptography;
using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

/// <summary>
/// Takes a screenshot through the desktop portal. On Wayland this is the only way an app may see
/// the screen, and KDE shows its own screenshot dialog so you choose what is captured.
/// </summary>
internal static class ScreenshotPortal
{
    private const string Desktop = "org.freedesktop.portal.Desktop";
    private const string DesktopPath = "/org/freedesktop/portal/desktop";

    /// <summary>The path of the saved screenshot, which the caller must delete, or null if cancelled.</summary>
    public static async Task<(string? Path, string? Error)> TakeAsync()
    {
        try
        {
            var bus = await Bus.SessionAsync();
            var token = "hellootp" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            var requestPath = RequestPath(bus.UniqueName ?? "", token);

            // Listen before asking, or a fast reply could arrive before anyone is listening.
            var reply = new TaskCompletionSource<(uint Code, string? Uri)>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = await Bus.WatchAsync(bus,
                new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.portal.Request", Member = "Response", Path = requestPath },
                message =>
                {
                    var reader = message.GetBodyReader();
                    var code = reader.ReadUInt32();
                    var results = reader.ReadDictionaryOfStringToVariantValue();
                    return (code, results.TryGetValue("uri", out var uri) ? uri.GetString() : null);
                },
                value => reply.TrySetResult(value),
                error => reply.TrySetException(error));

            await Bus.CallAsync(bus, Desktop, DesktopPath, "org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}",
                (ref MessageWriter writer) =>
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
                });

            var (code, uri) = await reply.Task;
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

    /// <summary>Where the portal publishes its answer: the caller's unique name without ':' and with '.' as '_'.</summary>
    internal static string RequestPath(string uniqueName, string token) =>
        $"{DesktopPath}/request/{uniqueName.TrimStart(':').Replace('.', '_')}/{token}";
}
