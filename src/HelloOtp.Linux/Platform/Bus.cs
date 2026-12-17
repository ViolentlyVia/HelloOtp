using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

/// <summary>One connection to each D-Bus bus, opened when first needed. These are local Unix sockets, never the network.</summary>
internal static class Bus
{
    // The session connection checks in with the desktop portal before it is used; see Portal.
    private static readonly Opener Session = new(() => DBusAddress.Session, Portal.CheckInAsync);
    private static readonly Opener System = new(() => DBusAddress.System);

    public static Task<DBusConnection> SessionAsync() => Session.GetAsync();

    public static Task<DBusConnection> SystemAsync() => System.GetAsync();

    /// <summary>Writes a method call's arguments. The writer is passed by reference, because a copy would write into nothing.</summary>
    public delegate void ArgumentWriter(ref MessageWriter writer);

    /// <summary>Calls a method and reads its reply. The message is built before any await, as the writer requires.</summary>
    public static Task<T> CallAsync<T>(DBusConnection bus, string destination, string path, string @interface, string member,
        string? signature, ArgumentWriter? write, Func<Message, T> read)
    {
        var message = Build(bus, destination, path, @interface, member, signature, write);
        return bus.CallMethodAsync(message, (reply, _) => read(reply));
    }

    public static Task CallAsync(DBusConnection bus, string destination, string path, string @interface, string member,
        string? signature, ArgumentWriter? write) =>
        bus.CallMethodAsync(Build(bus, destination, path, @interface, member, signature, write));

    private static MessageBuffer Build(DBusConnection bus, string destination, string path, string @interface, string member,
        string? signature, ArgumentWriter? write)
    {
        var writer = bus.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination, path, @interface, member, string.IsNullOrEmpty(signature) ? null : signature);
            write?.Invoke(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>Calls onValue for each matching signal, on the UI thread when subscribed from it. Failures end the watch quietly.</summary>
    public static async Task<IDisposable> WatchAsync<T>(DBusConnection bus, MatchRule rule, Func<Message, T> read, Action<T> onValue,
        Action<Exception>? onError = null)
    {
        return await bus.AddMatchAsync(rule, (message, _) => read(message), (Notification<T> notification) =>
        {
            if (notification.HasValue)
                onValue(notification.Value);
            else if (notification.Exception != null)
                onError?.Invoke(notification.Exception);
        });
    }

    private sealed class Opener
    {
        private readonly Func<string?> _address;
        private readonly Func<DBusConnection, Task>? _opened;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DBusConnection? _connection;

        public Opener(Func<string?> address, Func<DBusConnection, Task>? opened = null)
        {
            _address = address;
            _opened = opened;
        }

        public async Task<DBusConnection> GetAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_connection != null)
                    return _connection;

                var address = _address();
                if (string.IsNullOrEmpty(address))
                    throw new InvalidOperationException("This desktop session has no D-Bus address.");
                var connection = new DBusConnection(address);
                await connection.ConnectAsync();
                if (_opened != null)
                    await _opened(connection);
                _connection = connection;
                // A dropped bus is reopened on the next call.
                _ = connection.DisconnectedAsync().ContinueWith(_ =>
                {
                    if (ReferenceEquals(_connection, connection))
                        _connection = null;
                }, TaskScheduler.Default);
                return connection;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
