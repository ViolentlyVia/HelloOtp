using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Path = Avalonia.Controls.Shapes.Path;
using CorePixelRect = HelloOtp.Core.PixelRect;

namespace HelloOtp.Linux.Ui;

/// <summary>Colours and small building blocks shared by every window.</summary>
internal static class Look
{
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#2F6FDE"));
    public static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#D9822B"));
    public static readonly IBrush Error = new SolidColorBrush(Color.Parse("#D64545"));
    public static readonly FontFamily Mono = new("monospace");

    private const string LockPath =
        "M12,2 A5,5 0 0 0 7,7 V10 H6 A2,2 0 0 0 4,12 V20 A2,2 0 0 0 6,22 H18 A2,2 0 0 0 20,20 V12 A2,2 0 0 0 18,10 H17 V7 A5,5 0 0 0 12,2 Z M9,7 A3,3 0 0 1 15,7 V10 H9 Z";

    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static IBrush PanelBackground => new SolidColorBrush(Color.Parse(IsDark ? "#202124" : "#FAFAFA"));
    public static IBrush PanelBorder => new SolidColorBrush(Color.Parse(IsDark ? "#3C4043" : "#D0D3D8"));
    public static IBrush Selected => new SolidColorBrush(Color.Parse(IsDark ? "#2D3A55" : "#DCE7FB"));
    public static IBrush Secondary => new SolidColorBrush(Color.Parse(IsDark ? "#A8ADB4" : "#5F6368"));

    /// <summary>The blue circle with a white padlock used for the floating icon and the tray.</summary>
    public static Control LockBadge(double size) => new Grid
    {
        Width = size,
        Height = size,
        Children =
        {
            new Ellipse { Margin = new Thickness(size / 24), Fill = Accent, Stroke = new SolidColorBrush(Color.Parse("#40FFFFFF")), StrokeThickness = 1 },
            new Path
            {
                Width = size * 20 / 48,
                Height = size / 2,
                Stretch = Stretch.Uniform,
                Fill = Brushes.White,
                Data = Geometry.Parse(LockPath),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        },
    };

    /// <summary>The badge drawn into a bitmap, for the tray and window icons.</summary>
    public static WindowIcon BadgeIcon(int pixels = 64)
    {
        using var bitmap = BadgeBitmap(pixels);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return new WindowIcon(stream);
    }

    internal static RenderTargetBitmap BadgeBitmap(int pixels)
    {
        var badge = LockBadge(pixels);
        var size = new Size(pixels, pixels);
        badge.Measure(size);
        badge.Arrange(new Rect(size));
        var bitmap = new RenderTargetBitmap(new PixelSize(pixels, pixels));
        bitmap.Render(badge);
        return bitmap;
    }

    public static Button Button(string text, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click, bool primary = false)
    {
        var button = new Button { Content = text, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (primary)
            button.Classes.Add("accent");
        button.Click += click;
        return button;
    }

    public static StackPanel ButtonRow(params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var button in buttons)
            row.Children.Add(button);
        return row;
    }

    public static TextBlock Text(string text, double size = 13, FontWeight weight = FontWeight.Normal) =>
        new() { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };

    public static TextBlock ErrorText() => new() { Foreground = Error, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };

    /// <summary>A screen's work area in pixels, as the shared placement code expects.</summary>
    public static CorePixelRect Work(Avalonia.Platform.Screen screen) =>
        new(screen.WorkingArea.X, screen.WorkingArea.Y, screen.WorkingArea.Right, screen.WorkingArea.Bottom);

    /// <summary>A stable name for a screen, used to remember which one the icon sits on.</summary>
    public static string ScreenKey(Avalonia.Platform.Screen screen) =>
        string.IsNullOrEmpty(screen.DisplayName) ? $"{screen.Bounds.X},{screen.Bounds.Y}" : screen.DisplayName;

    /// <summary>Copies a bitmap's pixels out as 32-bit blue-green-red-alpha, the layout the QR reader takes.</summary>
    public static byte[] Bgra(Bitmap source, bool forceOpaque, out int width, out int height)
    {
        width = source.PixelSize.Width;
        height = source.PixelSize.Height;
        using var copy = new WriteableBitmap(source.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        var pixels = new byte[width * height * 4];
        using (var frame = copy.Lock())
        {
            source.CopyPixels(frame);
            for (var row = 0; row < height; row++)
                System.Runtime.InteropServices.Marshal.Copy(frame.Address + row * frame.RowBytes, pixels, row * width * 4, width * 4);
        }

        // Screenshots often arrive with an empty alpha channel, which would read as blank.
        if (forceOpaque)
        {
            for (var i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;
        }
        return pixels;
    }
}
