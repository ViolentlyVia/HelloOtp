using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using HelloOtp.Core;
using HelloOtp.Linux.Ui;
using Xunit;

namespace HelloOtp.Linux.Tests;

/// <summary>Builds the Linux windows without a display, with real drawing, to catch layout and runtime errors.</summary>
public class WindowTests
{
    internal static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    private static UnlockedVault SampleVault()
    {
        var vault = Vault.Create(new byte[32], RecoveryCode.Generate());
        vault.Accounts.Add(new OtpAccount("Zeta", "z@example.test", Base32.Decode("JBSWY3DPEHPK3PXP")));
        vault.Accounts.Add(new OtpAccount("alpha", "a@example.test", Base32.Decode("GEZDGNBVGY3TQOJQ"), digits: 8));
        vault.Accounts.Add(new OtpAccount("", "label only", Base32.Decode("MFRGGZDFMZTWQ2LK")));
        return vault;
    }

    [Fact]
    public void BadgeRendersBlueWithAWhiteLock() => Session.Dispatch(() =>
    {
        using var badge = Look.BadgeBitmap(64);
        var pixels = Look.Bgra(badge, forceOpaque: false, out var width, out _);
        byte[] At(int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();

        Assert.Equal(new byte[] { 0, 0, 0, 0 }, At(0, 0));          // Corner: outside the circle.
        Assert.Equal(new byte[] { 0xDE, 0x6F, 0x2F, 0xFF }, At(8, 32)); // Inside the circle, left of the lock.
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, At(32, 38)); // The lock's body.
        Assert.NotNull(Look.BadgeIcon());
    }, CancellationToken.None).GetAwaiter().GetResult();

    [Fact]
    public void CodePanelShowsSortedRowsAndWipesOnClose() => Session.Dispatch(() =>
    {
        var vault = SampleVault();
        var copied = new List<string>();
        var panel = new CodePanel(vault, code => { copied.Add(code); return Task.FromResult(true); }, () => { });
        panel.ShowBeside(new Core.PixelRect(100, 100, 148, 148), new Core.PixelRect(0, 0, 1920, 1040));

        var rows = panel.GetLogicalDescendants().OfType<CodeRowView>().ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Matches(@"^\d{6}(\d{2})?$", row.Code));
        // As on Windows: by site, ignoring case, so an account with no site comes first.
        Assert.Equal(8, rows[1].Code.Length);
        Assert.True(rows[0].IsSelected);

        panel.Close();
        Assert.All(vault.Accounts, account => Assert.All(account.Secret, value => Assert.Equal(0, value)));
    }, CancellationToken.None).GetAwaiter().GetResult();

    [Fact]
    public void OtherWindowsOpen() => Session.Dispatch(() =>
    {
        var manage = new ManageWindow(SampleVault(), _ => { });
        manage.Show();
        manage.Close();

        var recovery = new RecoveryWindow("Test reason.", _ => false);
        recovery.Show();
        recovery.Close();

        var setup = new SetupWindow(RecoveryCode.Format(RecoveryCode.Generate()), _ => Task.FromResult(true));
        setup.Show();
        setup.Close();
    }, CancellationToken.None).GetAwaiter().GetResult();

    [Fact]
    public void ScreenshotPixelsComeOutAsBlueGreenRedAlpha() => Session.Dispatch(() =>
    {
        // One red pixel stored as red-green-blue-alpha must come out with blue first.
        var source = new byte[] { 255, 0, 0, 0 };
        unsafe
        {
            fixed (byte* pointer = source)
            {
                using var bitmap = new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (IntPtr)pointer, new PixelSize(1, 1), new Vector(96, 96), 4);
                var pixels = Look.Bgra(bitmap, forceOpaque: true, out var width, out var height);
                Assert.Equal((1, 1), (width, height));
                Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels);
            }
        }
    }, CancellationToken.None).GetAwaiter().GetResult();
}

public sealed class HeadlessApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
