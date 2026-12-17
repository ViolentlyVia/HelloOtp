using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HelloOtp.Core;

namespace HelloOtp.Linux.Ui;

/// <summary>The unlocked list of codes. Holds decrypted secrets only while it is open.</summary>
internal sealed class CodePanel : Window
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(60);

    private readonly UnlockedVault _vault;
    private readonly Func<string, Task<bool>> _copy;
    private readonly Action _add;
    private readonly List<CodeRowView> _rows;
    private readonly TextBox _search;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Core.PixelRect _anchor;
    private Core.PixelRect _work;
    private DateTime _lastActivity = DateTime.UtcNow;
    private int _selected;
    private bool _closing;
    private bool _placed;

    public CodePanel(UnlockedVault vault, Func<string, Task<bool>> copy, Action add)
    {
        _vault = vault;
        _copy = copy;
        _add = add;

        Title = "HelloOtp";
        Icon = Look.BadgeIcon();
        Width = 340;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 560;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Opacity = 0;

        _rows = vault.Accounts
            .OrderBy(account => account.Issuer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(account => account.Label, StringComparer.OrdinalIgnoreCase)
            .Select(account => new CodeRowView(account))
            .ToList();
        foreach (var row in _rows)
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                _ = CopyAndCloseAsync(row);
            };

        _search = new TextBox { PlaceholderText = "Search", FontSize = 14 };
        _search.TextChanged += (_, _) => ApplyFilter();
        var addButton = new Button { Content = "+", FontSize = 17, Padding = new Thickness(11, 0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
        ToolTip.SetTip(addButton, "Add an account from a QR code on screen");
        addButton.Click += (_, _) =>
        {
            RequestClose();
            _add();
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(_search);
        Grid.SetColumn(addButton, 1);
        header.Children.Add(addButton);

        var list = new StackPanel { Spacing = 2 };
        foreach (var row in _rows)
            list.Children.Add(row);

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        if (_rows.Count == 0)
            body.Children.Add(new TextBlock { Text = "No accounts yet. Press + or use Import in the menu.", Foreground = Look.Secondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8) });
        else
            body.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

        Content = new Border
        {
            Background = Look.PanelBackground,
            BorderBrush = Look.PanelBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = body,
        };

        UpdateRows();
        Select(0);
        _timer.Tick += OnTick;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, _) => _lastActivity = DateTime.UtcNow, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Deactivated += (_, _) => RequestClose();
        Closed += OnClosed;
        LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>Shows the panel next to the anchor, inside the work area of the anchor's screen.</summary>
    public void ShowBeside(Core.PixelRect anchor, Core.PixelRect work)
    {
        _anchor = anchor;
        _work = work;
        var (x, y) = Placement.Clamp(anchor.Left, anchor.Top, 1, 1, work);
        Position = new PixelPoint(x, y);
        Show();
        Activate();
        _search.Focus();
        _timer.Start();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        // The size is known only after the first layout. Move once, then reveal.
        if (_placed || Bounds.Width <= 0)
            return;
        _placed = true;
        var width = (int)Math.Ceiling(Bounds.Width * RenderScaling);
        var height = (int)Math.Ceiling(Bounds.Height * RenderScaling);
        var (x, y) = Placement.BesideIcon(_anchor, width, height, _work);
        Position = new PixelPoint(x, y);
        // Fix the height so filtering does not make the panel jump.
        SizeToContent = SizeToContent.Manual;
        Height = Bounds.Height;
        Opacity = 1;
    }

    private void UpdateRows()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var row in _rows)
            row.Update(now);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (DateTime.UtcNow - _lastActivity >= IdleLimit)
        {
            RequestClose();
            return;
        }
        UpdateRows();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        _lastActivity = DateTime.UtcNow;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                RequestClose();
                break;
            case Key.Enter:
                e.Handled = true;
                var visible = Visible();
                if (_selected >= 0 && _selected < visible.Count)
                    _ = CopyAndCloseAsync(visible[_selected]);
                break;
            case Key.Down:
                e.Handled = true;
                Select(_selected + 1);
                break;
            case Key.Up:
                e.Handled = true;
                Select(_selected - 1);
                break;
        }
    }

    private List<CodeRowView> Visible() => _rows.Where(row => row.IsVisible).ToList();

    private void ApplyFilter()
    {
        var filter = (_search.Text ?? "").Trim();
        foreach (var row in _rows)
            row.IsVisible = filter.Length == 0 || row.Matches(filter);
        Select(0);
    }

    private void Select(int index)
    {
        var visible = Visible();
        _selected = visible.Count == 0 ? -1 : Math.Clamp(index, 0, visible.Count - 1);
        foreach (var row in _rows)
            row.IsSelected = false;
        if (_selected >= 0)
        {
            visible[_selected].IsSelected = true;
            visible[_selected].BringIntoView();
        }
    }

    private async Task CopyAndCloseAsync(CodeRowView row)
    {
        // Recompute in case the code rolled over since the last tick.
        row.Update(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (!await _copy(row.Code))
        {
            await Dialog.InfoAsync("The clipboard is busy, so the code was not copied.");
            return;
        }
        RequestClose();
    }

    private void RequestClose()
    {
        if (_closing)
            return;
        _closing = true;
        _timer.Stop();
        Hide();
        Dispatcher.UIThread.Post(Close);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _rows.Clear();
        _vault.Dispose();
    }
}

/// <summary>One account in the panel: names, current code and a countdown ring.</summary>
internal sealed class CodeRowView : Border
{
    private const int ExpiringSeconds = 5;

    private readonly OtpAccount _account;
    private readonly string _title;
    private readonly string _subtitle;
    private readonly TextBlock _code;
    private readonly Ring _ring;
    private long _step = -1;
    private bool _selected;

    public CodeRowView(OtpAccount account)
    {
        _account = account;
        _title = account.Issuer.Length > 0 ? account.Issuer : account.Label;
        _subtitle = account.Issuer.Length > 0 ? account.Label : "";

        _code = new TextBlock { FontFamily = Look.Mono, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        _ring = new Ring { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };

        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = _title, FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (_subtitle.Length > 0)
            names.Children.Add(new TextBlock { Text = _subtitle, FontSize = 11, Foreground = Look.Secondary, TextTrimming = TextTrimming.CharacterEllipsis });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        grid.Children.Add(names);
        Grid.SetColumn(_code, 1);
        grid.Children.Add(_code);
        Grid.SetColumn(_ring, 2);
        grid.Children.Add(_ring);

        Child = grid;
        Padding = new Thickness(8, 6);
        CornerRadius = new CornerRadius(6);
        Cursor = new Cursor(StandardCursorType.Hand);
        Background = Brushes.Transparent;
    }

    public string Code { get; private set; } = "";

    public bool IsSelected
    {
        get => _selected;
        set
        {
            _selected = value;
            Background = value ? Look.Selected : Brushes.Transparent;
        }
    }

    public bool Matches(string filter) =>
        _title.Contains(filter, StringComparison.OrdinalIgnoreCase) || _subtitle.Contains(filter, StringComparison.OrdinalIgnoreCase);

    public void Update(long unixMilliseconds)
    {
        var seconds = unixMilliseconds / 1000;
        var step = Totp.Step(seconds, _account.Period);
        if (step != _step)
        {
            _step = step;
            Code = _account.CodeAt(seconds);
            _code.Text = Code.Length == 8 ? Code[..4] + " " + Code[4..] : Code[..3] + " " + Code[3..];
        }

        var periodMs = _account.Period * 1000L;
        _ring.Fraction = (periodMs - unixMilliseconds % periodMs) / (double)periodMs;
        var expiring = Totp.SecondsRemaining(seconds, _account.Period) <= ExpiringSeconds;
        _code.Foreground = expiring ? Look.Warning : null;
        _ring.Stroke = expiring ? Look.Warning : Look.Accent;
    }
}

/// <summary>A small countdown circle.</summary>
internal sealed class Ring : Control
{
    private double _fraction;
    private IBrush _stroke = Look.Accent;

    public double Fraction
    {
        get => _fraction;
        set
        {
            _fraction = value;
            InvalidateVisual();
        }
    }

    public IBrush Stroke
    {
        get => _stroke;
        set
        {
            _stroke = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        const double thickness = 2.5;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Math.Min(Bounds.Width, Bounds.Height) / 2 - thickness / 2;
        if (radius <= 0)
            return;

        var pen = new Pen(Stroke, thickness, lineCap: PenLineCap.Round);
        if (Fraction >= 0.999)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var angle = Fraction * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
        {
            stream.BeginFigure(start, isFilled: false);
            stream.ArcTo(end, new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, isStroked: true);
            stream.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
