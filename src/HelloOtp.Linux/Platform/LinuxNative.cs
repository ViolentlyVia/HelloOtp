using System.Globalization;
using System.Runtime.InteropServices;
using HelloOtp.Core;

namespace HelloOtp.Linux.Platform;

/// <summary>The few libc calls HelloOtp needs. Each one is best effort, so a missing call never stops the app.</summary>
internal static partial class LinuxNative
{
    private const int PR_GET_DUMPABLE = 3;
    private const int PR_SET_DUMPABLE = 4;

    [LibraryImport("libc", SetLastError = true)] private static partial int prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);
    [LibraryImport("libc", SetLastError = true)] private static partial int mlock(IntPtr address, nuint length);
    [LibraryImport("libc", SetLastError = true)] private static partial int munlock(IntPtr address, nuint length);
    [LibraryImport("libc")] private static partial uint getuid();

    /// <summary>Stops core dumps and stops other programs running as you from attaching a debugger.</summary>
    public static bool MakeUndumpable() => SetDumpable(false);

    /// <summary>
    /// Not dumpable also hides /proc/[pid] from the desktop portal, which then refuses the app.
    /// Portal.CheckInAsync turns it off for one call; nothing else should.
    /// </summary>
    public static bool SetDumpable(bool dumpable) => Try(() => prctl(PR_SET_DUMPABLE, dumpable ? 1u : 0u, 0, 0, 0) == 0);

    /// <summary>True when the process is dumpable, and on systems without prctl.</summary>
    public static bool IsDumpable()
    {
        var result = 1;
        Try(() => (result = prctl(PR_GET_DUMPABLE, 0, 0, 0, 0)) >= 0);
        return result != 0;
    }

    /// <summary>Keeps a pinned buffer out of swap.</summary>
    public static unsafe bool Lock(byte[] pinned)
    {
        fixed (byte* address = pinned)
        {
            var pointer = (IntPtr)address;
            return Try(() => mlock(pointer, (nuint)pinned.Length) == 0);
        }
    }

    public static unsafe void Unlock(byte[] pinned)
    {
        fixed (byte* address = pinned)
        {
            var pointer = (IntPtr)address;
            Try(() => munlock(pointer, (nuint)pinned.Length) == 0);
        }
    }

    public static uint UserId() => OperatingSystem.IsLinux() ? getuid() : 0;

    /// <summary>This process's start time in clock ticks since boot, which polkit uses to tell processes apart.</summary>
    public static ulong ProcessStartTime() => ParseStartTime(File.ReadAllText("/proc/self/stat"));

    /// <summary>Field 22 of /proc/[pid]/stat. The command name in field 2 can hold spaces and brackets, so counting starts after its last ')'.</summary>
    internal static ulong ParseStartTime(string stat)
    {
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        // fields[0] is field 3 (state), so field 22 is fields[19].
        return ulong.Parse(fields[19], CultureInfo.InvariantCulture);
    }

    private static bool Try(Func<bool> call)
    {
        if (!OperatingSystem.IsLinux())
            return false;
        try
        {
            return call();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}

/// <summary>
/// Linux has no CryptProtectMemory. The held key is kept out of swap and masked with a random pad
/// that lives in a separate buffer, so the key never sits in memory in plain form.
/// </summary>
internal sealed class LinuxKeyProtector : IKeyProtector
{
    private readonly byte[] _pad = SecretBuffer.Allocate(32);

    public LinuxKeyProtector()
    {
        System.Security.Cryptography.RandomNumberGenerator.Fill(_pad);
        LinuxNative.Lock(_pad);
    }

    public int BlockSize => _pad.Length;

    public bool Protect(byte[] data)
    {
        LinuxNative.Lock(data);
        Mask(data);
        return true;
    }

    public bool Unprotect(byte[] data)
    {
        Mask(data);
        return true;
    }

    private void Mask(byte[] data)
    {
        for (var i = 0; i < data.Length; i++)
            data[i] ^= _pad[i % _pad.Length];
    }
}
