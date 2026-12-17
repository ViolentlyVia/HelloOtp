using System.Security.Cryptography;
using HelloOtp.Core;
using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

internal enum WalletStatus
{
    Success,
    Missing,
    Unavailable,
}

internal sealed record WalletResult(WalletStatus Status, byte[] Key, string? Error = null);

/// <summary>
/// Keeps this PC's device key in KWallet, which unlocks at login. The device key does the job of
/// the Windows Hello signature: the vault key is wrapped with it.
/// </summary>
internal static class KWallet
{
    public const int KeySize = 32;
    private const string AppId = "HelloOtp";
    private const string Folder = "HelloOtp";
    private const string Entry = "vault-device-key";
    private const string Interface = "org.kde.KWallet";

    // Plasma 5 and Plasma 6 run the same interface under different names.
    private static readonly (string Service, string Path)[] Daemons =
    {
        ("org.kde.kwalletd5", "/modules/kwalletd5"),
        ("org.kde.kwalletd6", "/modules/kwalletd6"),
    };

    public static async Task<WalletResult> ReadAsync()
    {
        try
        {
            await using var wallet = await Wallet.OpenAsync();
            if (!await wallet.CallBoolAsync("hasEntry", Folder, Entry))
                return new WalletResult(WalletStatus.Missing, Array.Empty<byte>());

            var key = await wallet.ReadEntryAsync(Folder, Entry);
            if (key.Length != KeySize)
            {
                SecretBuffer.Wipe(key);
                return new WalletResult(WalletStatus.Missing, Array.Empty<byte>());
            }
            return new WalletResult(WalletStatus.Success, key);
        }
        catch (WalletException e)
        {
            return new WalletResult(WalletStatus.Unavailable, Array.Empty<byte>(), e.Message);
        }
    }

    /// <summary>Stores a new random device key, replacing any old one, and returns it for the caller to wipe.</summary>
    public static async Task<WalletResult> ReplaceAsync()
    {
        var key = SecretBuffer.Allocate(KeySize);
        RandomNumberGenerator.Fill(key);
        try
        {
            await using var wallet = await Wallet.OpenAsync();
            if (!await wallet.CallBoolAsync("hasFolder", Folder) && !await wallet.CallBoolAsync("createFolder", Folder))
                throw new WalletException("KWallet would not create a folder for HelloOtp.");
            await wallet.WriteEntryAsync(Folder, Entry, key);

            // Read back, so a vault is never bound to a key KWallet did not really keep.
            var stored = await wallet.ReadEntryAsync(Folder, Entry);
            var same = CryptographicOperations.FixedTimeEquals(stored, key);
            SecretBuffer.Wipe(stored);
            if (!same)
                throw new WalletException("KWallet did not keep the key it was given.");
            return new WalletResult(WalletStatus.Success, key);
        }
        catch (WalletException e)
        {
            SecretBuffer.Wipe(key);
            return new WalletResult(WalletStatus.Unavailable, Array.Empty<byte>(), e.Message);
        }
    }

    /// <summary>The existing key, or a new one if there is none yet.</summary>
    public static async Task<WalletResult> ReadOrCreateAsync()
    {
        var existing = await ReadAsync();
        return existing.Status == WalletStatus.Missing ? await ReplaceAsync() : existing;
    }

    private sealed class WalletException : Exception
    {
        public WalletException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>An open handle to the user's default wallet.</summary>
    private sealed class Wallet : IAsyncDisposable
    {
        private readonly DBusConnection _bus;
        private readonly string _service;
        private readonly string _path;
        private readonly int _handle;

        private Wallet(DBusConnection bus, string service, string path, int handle)
        {
            _bus = bus;
            _service = service;
            _path = path;
            _handle = handle;
        }

        public static async Task<Wallet> OpenAsync()
        {
            DBusConnection bus;
            try
            {
                bus = await Bus.SessionAsync();
            }
            catch (Exception e)
            {
                throw new WalletException("The desktop session bus is not available.", e);
            }

            Exception? last = null;
            foreach (var (service, path) in Daemons)
            {
                try
                {
                    if (!await CallAsync(bus, service, path, "isEnabled", "", null, ReadBool))
                        throw new WalletException("KWallet is turned off. Turn it on in System Settings, KDE Wallet.");

                    var name = await CallAsync(bus, service, path, "networkWallet", "", null, ReadString);
                    // Opening can show KWallet's own prompt, the first time to allow HelloOtp.
                    var handle = await CallAsync(bus, service, path, "open", "sxs", (ref MessageWriter writer) =>
                    {
                        writer.WriteString(name);
                        writer.WriteInt64(0);
                        writer.WriteString(AppId);
                    }, ReadInt32);
                    if (handle < 0)
                        throw new WalletException("KWallet did not allow HelloOtp to open the wallet.");
                    return new Wallet(bus, service, path, handle);
                }
                catch (DBusErrorReplyException e) when (e.ErrorName is "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.NameHasNoOwner")
                {
                    last = e;
                }
                catch (DBusErrorReplyException e)
                {
                    throw new WalletException($"KWallet refused the request: {e.ErrorMessage}", e);
                }
            }
            throw new WalletException("KWallet is not installed or not running.", last);
        }

        public Task<bool> CallBoolAsync(string member, params string[] arguments) =>
            Guard(() => CallAsync(_bus, _service, _path, member, "i" + new string('s', arguments.Length + 1), (ref MessageWriter writer) =>
            {
                writer.WriteInt32(_handle);
                foreach (var argument in arguments)
                    writer.WriteString(argument);
                writer.WriteString(AppId);
            }, ReadBool));

        public Task<byte[]> ReadEntryAsync(string folder, string key) =>
            Guard(() => CallAsync(_bus, _service, _path, "readEntry", "isss", (ref MessageWriter writer) =>
            {
                writer.WriteInt32(_handle);
                writer.WriteString(folder);
                writer.WriteString(key);
                writer.WriteString(AppId);
            }, message =>
            {
                var raw = message.GetBodyReader().ReadArrayOfByte();
                var pinned = SecretBuffer.CopyOf(raw);
                SecretBuffer.Wipe(raw);
                return pinned;
            }));

        public async Task WriteEntryAsync(string folder, string key, byte[] value)
        {
            var result = await Guard(() => CallAsync(_bus, _service, _path, "writeEntry", "issays", (ref MessageWriter writer) =>
            {
                writer.WriteInt32(_handle);
                writer.WriteString(folder);
                writer.WriteString(key);
                writer.WriteArray(value);
                writer.WriteString(AppId);
            }, ReadInt32));
            if (result != 0)
                throw new WalletException("KWallet would not save HelloOtp's key.");
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await CallAsync(_bus, _service, _path, "close", "ibs", (ref MessageWriter writer) =>
                {
                    writer.WriteInt32(_handle);
                    writer.WriteBool(false);
                    writer.WriteString(AppId);
                }, ReadInt32);
            }
            catch (DBusErrorReplyException)
            {
            }
        }

        private static async Task<T> Guard<T>(Func<Task<T>> call)
        {
            try
            {
                return await call();
            }
            catch (DBusErrorReplyException e)
            {
                throw new WalletException($"KWallet refused the request: {e.ErrorMessage}", e);
            }
        }

        private static Task<T> CallAsync<T>(DBusConnection bus, string service, string path, string member, string signature, Bus.ArgumentWriter? write, Func<Message, T> read) =>
            Bus.CallAsync(bus, service, path, Interface, member, signature, write, read);

        private static bool ReadBool(Message message) => message.GetBodyReader().ReadBool();
        private static int ReadInt32(Message message) => message.GetBodyReader().ReadInt32();
        private static string ReadString(Message message) => message.GetBodyReader().ReadString();
    }
}
