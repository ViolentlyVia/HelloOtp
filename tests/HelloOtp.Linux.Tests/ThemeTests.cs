using Avalonia.Media;
using Avalonia.Styling;
using HelloOtp.Linux.Ui;
using Xunit;

namespace HelloOtp.Linux.Tests;

public class ThemeTests
{
    [Theory]
    // Breeze Dark and Breeze, as KDE writes them.
    [InlineData("[General]\nColorScheme=BreezeDark\n\n[Colors:Window]\nBackgroundNormal=32,35,38\nForegroundNormal=252,252,252\n", true)]
    [InlineData("[Colors:Window]\nBackgroundAlternate=227,229,231\nBackgroundNormal=239,240,241\n\n[General]\nColorScheme=BreezeLight\n", false)]
    // The window colour decides, even if the name says otherwise.
    [InlineData("[General]\nColorScheme=MyDarkish\n[Colors:Window]\nBackgroundNormal=250,250,250\n", false)]
    // Without colours, the scheme's name decides.
    [InlineData("[General]\r\nColorScheme=BreezeDark\r\n", true)]
    [InlineData("[General]\nColorScheme=Breeze\n", false)]
    // A key with the same name in another section is not the window colour.
    [InlineData("[Colors:View]\nBackgroundNormal=20,20,20\n", null)]
    [InlineData("", null)]
    public void ReadsKdeColourScheme(string kdeglobals, bool? dark) =>
        Assert.Equal(dark, AppTheme.ParseKdeGlobals(kdeglobals));

    [Theory]
    [InlineData("dark", false, "Dark")]
    [InlineData("light", true, "Light")]
    [InlineData("system", true, "Dark")]
    [InlineData("system", false, "Light")]
    [InlineData("system", null, "Default")]
    public void ChoosesTheVariant(string choice, bool? desktopIsDark, string expected) =>
        Assert.Equal(expected, AppTheme.Resolve(choice, desktopIsDark).Key.ToString());

    [Theory]
    [InlineData(null, "system")]
    [InlineData("nonsense", "system")]
    [InlineData("dark", "dark")]
    [InlineData("light", "light")]
    public void UnknownChoicesFollowTheSystem(string? stored, string expected) =>
        Assert.Equal(expected, AppTheme.Normalize(stored));

    [Fact]
    public void SwitchingChangesTheAppAndItsColours() => WindowTests.Session.Dispatch(() =>
    {
        try
        {
            AppTheme.Apply(AppTheme.Dark);
            Assert.Equal(ThemeVariant.Dark, Avalonia.Application.Current!.ActualThemeVariant);
            Assert.True(Look.IsDark);
            Assert.Equal(Color.Parse("#202124"), ((ISolidColorBrush)Look.PanelBackground).Color);

            AppTheme.Apply(AppTheme.Light);
            Assert.Equal(ThemeVariant.Light, Avalonia.Application.Current!.ActualThemeVariant);
            Assert.False(Look.IsDark);
            Assert.Equal(Color.Parse("#FAFAFA"), ((ISolidColorBrush)Look.PanelBackground).Color);
        }
        finally
        {
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }, CancellationToken.None).GetAwaiter().GetResult();
}
