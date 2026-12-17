using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

/// <summary>Raises Locked when the screen locks, this login session is locked, or the PC is about to sleep.</summary>
internal sealed class SessionWatcher : IDisposable
{
    private readonly List<IDisposable> _subscriptions = new();

    public event Action? Locked;

    /// <summary>Subscribes on the calling (UI) thread, so Locked is raised there too.</summary>
    public async Task StartAsync()
    {
        try
        {
            var session = await Bus.SessionAsync();
            // KDE's screen locker reports through the freedesktop screensaver interface.
            _subscriptions.Add(await Bus.WatchAsync(session,
                new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.ScreenSaver", Member = "ActiveChanged" },
                message => message.GetBodyReader().ReadBool(),
                active => { if (active) Locked?.Invoke(); }));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or DBusExceptionBase)
        {
        }

        try
        {
            var system = await Bus.SystemAsync();
            _subscriptions.Add(await Bus.WatchAsync(system,
                new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.login1.Manager", Member = "PrepareForSleep", Path = "/org/freedesktop/login1" },
                message => message.GetBodyReader().ReadBool(),
                sleeping => { if (sleeping) Locked?.Invoke(); }));

            var sessionPath = await OwnLoginSessionAsync(system);
            if (sessionPath != null)
            {
                _subscriptions.Add(await Bus.WatchAsync(system,
                    new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.login1.Session", Member = "Lock", Path = sessionPath },
                    _ => true,
                    _ => Locked?.Invoke()));
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or DBusExceptionBase)
        {
        }
    }

    private static async Task<string?> OwnLoginSessionAsync(DBusConnection system)
    {
        try
        {
            var pid = (uint)Environment.ProcessId;
            return await Bus.CallAsync(system, "org.freedesktop.login1", "/org/freedesktop/login1",
                "org.freedesktop.login1.Manager", "GetSessionByPID", "u",
                (ref MessageWriter writer) => writer.WriteUInt32(pid),
                reply => reply.GetBodyReader().ReadObjectPathAsString());
        }
        catch (DBusErrorReplyException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
    }
}
