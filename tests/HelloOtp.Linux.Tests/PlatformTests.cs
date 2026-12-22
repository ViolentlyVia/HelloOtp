using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using HelloOtp.Core;
using HelloOtp.Linux.Platform;
using Xunit;

namespace HelloOtp.Linux.Tests;

public class PlatformTests
{
    [Theory]
    [InlineData("1234 (hellootp) S 1 1234 1234 0 -1 4194560 100 0 0 0 5 3 0 0 20 0 9 0 987654 1000 200", 987654UL)]
    // A program name can hold spaces and brackets, so fields are counted after the last ')'.
    [InlineData("1234 (a) b (c)) S 1 1234 1234 0 -1 4194560 100 0 0 0 5 3 0 0 20 0 9 0 42 1000 200", 42UL)]
    public void StartTimeIsField22(string stat, ulong expected) =>
        Assert.Equal(expected, LinuxNative.ParseStartTime(stat));

    [Fact]
    public void DumpableCanBeTurnedOffAndBackOn()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var before = LinuxNative.IsDumpable();
        try
        {
            Assert.True(LinuxNative.SetDumpable(false));
            Assert.False(LinuxNative.IsDumpable());
            Assert.True(LinuxNative.SetDumpable(true));
            Assert.True(LinuxNative.IsDumpable());
        }
        finally
        {
            LinuxNative.SetDumpable(before);
        }
    }

    [Fact]
    public void PortalRequestPathFollowsTheSpecification() =>
        Assert.Equal("/org/freedesktop/portal/desktop/request/1_234/hellootpab12",
            Portal.RequestPath(":1.234", "hellootpab12"));

    [Theory]
    [InlineData("/custom/data", "/custom/data/hellootp")]
    [InlineData("relative/data", "/home/someone/.local/share/hellootp")]
    [InlineData("", "/home/someone/.local/share/hellootp")]
    public void DataFolderFollowsXdgRules(string variable, string expected) =>
        Assert.Equal(expected, Paths.Resolve("XDG_DATA_HOME", ".local/share", "hellootp", _ => variable, "/home/someone").Replace('\\', '/'));

    [Theory]
    [InlineData("/usr/bin/plasmashell", true)]
    [InlineData("/usr/bin/plasmawindowed", false)]
    [InlineData("/usr/bin/python3", false)]
    [InlineData("/tmp/usr/bin/plasmashell", false)]
    [InlineData(null, false)]
    public void OnlyPlasmashellMayAskForCodes(string? executable, bool trusted) =>
        Assert.Equal(trusted, WidgetService.IsTrustedExecutable(executable));

    [Fact]
    public void KeyProtectorMasksAndRestores()
    {
        var protector = new LinuxKeyProtector();
        var key = SecretBuffer.Allocate(64);
        RandomNumberGenerator.Fill(key);
        var original = key.ToArray();

        Assert.True(protector.Protect(key));
        Assert.NotEqual(original, key);
        Assert.True(protector.Unprotect(key));
        Assert.Equal(original, key);
    }

    [Fact]
    public void SessionHoldsKeyThroughTheLinuxProtector()
    {
        var session = new HelloSession(new LinuxKeyProtector());
        var key = SecretBuffer.Allocate(32);
        RandomNumberGenerator.Fill(key);
        var original = key.ToArray();

        session.Begin(key);
        Assert.True(session.IsActive);
        Assert.Equal(original, session.TryCopyKey());
        session.End();
        Assert.Null(session.TryCopyKey());
    }

    [Fact]
    public void DeviceKeyVaultSyncsToAnotherPc()
    {
        // This PC: a vault bound to a random device key, as KWallet would hold it.
        var deviceKey = RandomNumberGenerator.GetBytes(KWallet.KeySize);
        var recovery = RecoveryCode.Generate();
        byte[] synced;
        using (var vault = Vault.Create(deviceKey, recovery))
        {
            vault.Accounts.Add(new OtpAccount("Example", "someone@example.test", Base32.Decode("JBSWY3DPEHPK3PXP")));
            synced = vault.ToSyncBytes();
            using var reopened = Vault.OpenWithHello(vault.ToFileBytes(), deviceKey);
            Assert.Single(reopened.Accounts);
        }

        // The other PC joins with the recovery code and binds its own key, a Hello signature on Windows.
        var otherKey = RandomNumberGenerator.GetBytes(64);
        using var joined = VaultSync.OpenWithRecovery(new[] { new SyncFile("pc.hotp", synced) }, recovery);
        Assert.NotNull(joined);
        joined!.RewrapHello(otherKey);
        using var other = Vault.OpenWithHello(joined.ToFileBytes(), otherKey);
        Assert.Equal("Example", Assert.Single(other.Accounts).Issuer);
        Assert.Throws<VaultException>(() => Vault.OpenWithHello(joined.ToFileBytes(), deviceKey));
    }
}

/// <summary>Fails if HelloOtp's own Linux code references a networking type. D-Bus and the display use local sockets inside their libraries.</summary>
public class NoNetworkTests
{
    private static readonly string[] Forbidden = { "System.Net", "Microsoft.AspNetCore" };

    private static List<string> NetworkReferences(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var found = new List<string>();
        foreach (var handle in metadata.AssemblyReferences)
        {
            var name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
            if (IsForbidden(name))
                found.Add("assembly " + name);
        }
        foreach (var handle in metadata.TypeReferences)
        {
            var type = metadata.GetTypeReference(handle);
            var ns = metadata.GetString(type.Namespace);
            if (IsForbidden(ns))
                found.Add($"type {ns}.{metadata.GetString(type.Name)}");
        }
        return found;
    }

    private static bool IsForbidden(string name) =>
        Forbidden.Any(prefix => name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal));

    [Fact]
    public void ScannerDetectsNetworkCode() =>
        Assert.NotEmpty(NetworkReferences(typeof(System.Net.Http.HttpClient).Assembly.Location));

    [Fact]
    public void LinuxAppHasNoNetworkReferences() =>
        Assert.Empty(NetworkReferences(typeof(Controller).Assembly.Location));
}
