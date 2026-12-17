namespace HelloOtp.Core;

/// <summary>Keeps a key unreadable in memory while it is held. Each platform supplies its own.</summary>
public interface IKeyProtector
{
    /// <summary>Keys must be a whole number of blocks.</summary>
    int BlockSize { get; }

    /// <summary>Protects the buffer in place. Returns false if it could not.</summary>
    bool Protect(byte[] data);

    /// <summary>Reverses Protect in place. Returns false if it could not.</summary>
    bool Unprotect(byte[] data);
}

/// <summary>
/// Remembers a passed unlock check (Windows Hello, or the system prompt on Linux) by holding the
/// vault key in protected form. Lasts until the session is locked or the lifetime runs out. Using it
/// does not extend it.
/// </summary>
public sealed class HelloSession
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private readonly IKeyProtector _protector;
    private readonly Func<long> _nowMilliseconds;
    private byte[]? _protectedKey;
    private long _startedMilliseconds;

    public HelloSession(IKeyProtector protector, Func<long>? nowMilliseconds = null)
    {
        _protector = protector;
        // A tick count, so changing the clock cannot extend the session.
        _nowMilliseconds = nowMilliseconds ?? (() => Environment.TickCount64);
    }

    public bool IsActive => _protectedKey != null;

    /// <summary>Takes ownership of the key. If it cannot be protected, nothing is kept.</summary>
    public void Begin(byte[] key)
    {
        End();
        if (key.Length == 0 || key.Length % _protector.BlockSize != 0 || !_protector.Protect(key))
        {
            SecretBuffer.Wipe(key);
            return;
        }
        _protectedKey = key;
        _startedMilliseconds = _nowMilliseconds();
    }

    /// <summary>A plain copy of the key for the caller to wipe, or null if a new check is needed.</summary>
    public byte[]? TryCopyKey()
    {
        if (_protectedKey == null)
            return null;
        if (_nowMilliseconds() - _startedMilliseconds >= (long)Lifetime.TotalMilliseconds)
        {
            End();
            return null;
        }

        var copy = SecretBuffer.CopyOf(_protectedKey);
        if (_protector.Unprotect(copy))
            return copy;

        SecretBuffer.Wipe(copy);
        End();
        return null;
    }

    public void End()
    {
        SecretBuffer.Wipe(_protectedKey);
        _protectedKey = null;
    }
}
