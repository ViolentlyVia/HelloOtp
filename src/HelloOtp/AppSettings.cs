using Microsoft.Win32;

namespace HelloOtp;

/// <summary>The per-user entry that starts the app at sign-in.</summary>
internal static class StartWithWindows
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "HelloOtp";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>Windows memory protection: CryptProtectMemory, readable only by this process.</summary>
internal sealed class WindowsKeyProtector : HelloOtp.Core.IKeyProtector
{
    public int BlockSize => Native.MemoryProtectionBlockSize;
    public bool Protect(byte[] data) => Native.ProtectMemory(data);
    public bool Unprotect(byte[] data) => Native.UnprotectMemory(data);
}
