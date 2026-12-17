using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

internal enum GateStatus
{
    Allowed,
    Cancelled,
    Unavailable,
}

/// <summary>
/// Asks the desktop's own authentication prompt (fingerprint or password, through PAM) before codes
/// are shown. The action is installed by the package and never remembers a past answer.
/// </summary>
internal static class Polkit
{
    public const string ActionId = "io.github.violentlyvia.hellootp.unlock";
    private const uint AllowUserInteraction = 1;

    public static async Task<(GateStatus Status, string? Error)> AuthorizeAsync()
    {
        try
        {
            var bus = await Bus.SystemAsync();
            var startTime = LinuxNative.ProcessStartTime();
            var userId = (int)LinuxNative.UserId();
            var allowed = await Bus.CallAsync(bus, "org.freedesktop.PolicyKit1", "/org/freedesktop/PolicyKit1/Authority",
                "org.freedesktop.PolicyKit1.Authority", "CheckAuthorization", "(sa{sv})sa{ss}us",
                (ref MessageWriter writer) =>
                {
                    // Subject: this process, named by pid and start time so a reused pid cannot stand in for it.
                    writer.WriteStructureStart();
                    writer.WriteString("unix-process");
                    var subject = writer.WriteDictionaryStart();
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("pid");
                    writer.WriteVariantUInt32((uint)Environment.ProcessId);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("start-time");
                    writer.WriteVariantUInt64(startTime);
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("uid");
                    writer.WriteVariantInt32(userId);
                    writer.WriteDictionaryEnd(subject);

                    writer.WriteString(ActionId);
                    var details = writer.WriteDictionaryStart();
                    writer.WriteDictionaryEnd(details);
                    writer.WriteUInt32(AllowUserInteraction);
                    writer.WriteString("");
                },
                reply =>
                {
                    var reader = reply.GetBodyReader();
                    reader.AlignStruct();
                    return reader.ReadBool();
                });
            return (allowed ? GateStatus.Allowed : GateStatus.Cancelled, null);
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == "org.freedesktop.PolicyKit1.Error.Cancelled")
        {
            return (GateStatus.Cancelled, null);
        }
        catch (DBusErrorReplyException e)
        {
            return (GateStatus.Unavailable, e.ErrorMessage);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or DBusExceptionBase or UnauthorizedAccessException or FormatException)
        {
            return (GateStatus.Unavailable, e.Message);
        }
    }
}
