using System.Security.Cryptography;
using Avalonia.Controls;
using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

/// <summary>
/// The desktop portal, reached only through HelloOtp's own session bus connection.
/// </summary>
/// <remarks>
/// HelloOtp is not dumpable, so its /proc/[pid] entries belong to root. Before answering a new
/// connection, xdg-desktop-portal opens /proc/[pid]/root to learn what kind of app is calling, and
/// refuses with AccessDenied when it cannot. It remembers the answer for the life of the connection.
/// So the connection checks in once, as it opens, during a moment of being dumpable; every later
/// portal call on it then works. Avalonia's own pickers use a separate connection that cannot check
/// in, which is why HelloOtp asks for file dialogs here instead.
/// </remarks>
internal static class Portal
{
    private const string Desktop = "org.freedesktop.portal.Desktop";
    private const string DesktopPath = "/org/freedesktop/portal/desktop";

    /// <summary>
    /// Introduces a new session connection to the portal. Bus calls this before the connection is
    /// handed out. Any failure is ignored: a desktop without a portal reports that on first use.
    /// </summary>
    public static async Task CheckInAsync(DBusConnection bus)
    {
        // Dumpable for one local round trip. Other programs still cannot attach a debugger: Ubuntu's
        // Yama setting keeps that to HelloOtp's parent processes, as it does for any app.
        var wasUndumpable = !LinuxNative.IsDumpable();
        if (wasUndumpable)
            LinuxNative.SetDumpable(true);
        try
        {
            // A harmless read that, like every portal method, makes the portal identify the caller.
            await Bus.CallAsync(bus, Desktop, DesktopPath, "org.freedesktop.portal.Settings", "ReadOne", "ss",
                (ref MessageWriter writer) =>
                {
                    writer.WriteString("org.freedesktop.appearance");
                    writer.WriteString("color-scheme");
                });
        }
        catch (Exception e) when (e is DBusExceptionBase or IOException or InvalidOperationException)
        {
        }
        finally
        {
            if (wasUndumpable)
                LinuxNative.SetDumpable(false);
        }
    }

    /// <summary>Writes a request's arguments. The token goes in the options as handle_token.</summary>
    public delegate void RequestWriter(ref MessageWriter writer, string token);

    /// <summary>
    /// Makes a portal request and waits for its Response. The code is 0 when the user went ahead,
    /// 1 when they cancelled and 2 otherwise; the value is read from the results only when it is 0.
    /// </summary>
    public static async Task<(uint Code, T? Value)> RequestAsync<T>(string @interface, string member, string signature,
        RequestWriter write, Func<Dictionary<string, VariantValue>, T> readResults)
    {
        var bus = await Bus.SessionAsync();
        var token = "hellootp" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var requestPath = RequestPath(bus.UniqueName ?? "", token);

        // Listen before asking, or a fast reply could arrive before anyone is listening.
        var reply = new TaskCompletionSource<(uint, T?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = await Bus.WatchAsync(bus,
            new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.portal.Request", Member = "Response", Path = requestPath },
            message =>
            {
                var reader = message.GetBodyReader();
                var code = reader.ReadUInt32();
                var results = reader.ReadDictionaryOfStringToVariantValue();
                return (code, code == 0 ? readResults(results) : default);
            },
            value => reply.TrySetResult(value),
            error => reply.TrySetException(error));

        await Bus.CallAsync(bus, Desktop, DesktopPath, @interface, member, signature,
            (ref MessageWriter writer) => write(ref writer, token));

        return await reply.Task;
    }

    /// <summary>Where the portal publishes its answer: the caller's unique name without ':' and with '.' as '_'.</summary>
    internal static string RequestPath(string uniqueName, string token) =>
        $"{DesktopPath}/request/{uniqueName.TrimStart(':').Replace('.', '_')}/{token}";

    /// <summary>The portal's name for a window, so its dialog opens over that window. Empty when unknown.</summary>
    public static string ParentOf(TopLevel? window)
    {
        var handle = window?.TryGetPlatformHandle();
        return handle?.HandleDescriptor == "XID" ? $"x11:{handle.Handle:x}" : "";
    }

    /// <summary>
    /// Shows the desktop's own Open dialog. Returns what was chosen (none if cancelled), or an
    /// error message if the portal could not be reached.
    /// </summary>
    public static async Task<(IReadOnlyList<Uri> Chosen, string? Error)> OpenAsync(TopLevel? parent, string title,
        bool folder = false, bool multiple = false, string? filterName = null, IReadOnlyList<string>? patterns = null)
    {
        var parentWindow = ParentOf(parent);
        try
        {
            var (code, uris) = await RequestAsync("org.freedesktop.portal.FileChooser", "OpenFile", "ssa{sv}",
                (ref MessageWriter writer, string token) =>
                {
                    writer.WriteString(parentWindow);
                    writer.WriteString(title);
                    var options = writer.WriteDictionaryStart();
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("handle_token");
                    writer.WriteVariantString(token);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("modal");
                    writer.WriteVariantBool(true);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("multiple");
                    writer.WriteVariantBool(multiple);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("directory");
                    writer.WriteVariantBool(folder);
                    if (filterName != null && patterns is { Count: > 0 })
                    {
                        writer.WriteDictionaryEntryStart();
                        writer.WriteString("filters");
                        WriteFilters(ref writer, filterName, patterns);
                    }
                    writer.WriteDictionaryEnd(options);
                },
                results => results.TryGetValue("uris", out var value) ? value.GetArray<string>() : Array.Empty<string>());

            if (code != 0 || uris == null)
                return (Array.Empty<Uri>(), null);
            return (uris.Select(uri => new Uri(uri)).ToList(), null);
        }
        catch (DBusErrorReplyException e)
        {
            return (Array.Empty<Uri>(), $"The desktop file dialog refused the request: {e.ErrorMessage}");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or DBusExceptionBase or UriFormatException)
        {
            return (Array.Empty<Uri>(), e.Message);
        }
    }

    /// <summary>One filter, as the variant a(sa(us)): its name and its glob patterns (kind 0).</summary>
    private static void WriteFilters(ref MessageWriter writer, string name, IReadOnlyList<string> patterns)
    {
        writer.WriteSignature("a(sa(us))");
        var filters = writer.WriteArrayStart(DBusType.Struct);
        writer.WriteStructureStart();
        writer.WriteString(name);
        var globs = writer.WriteArrayStart(DBusType.Struct);
        foreach (var pattern in patterns)
        {
            writer.WriteStructureStart();
            writer.WriteUInt32(0);
            writer.WriteString(pattern);
        }
        writer.WriteArrayEnd(globs);
        writer.WriteArrayEnd(filters);
    }
}
