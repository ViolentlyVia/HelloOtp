using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using HelloOtp.Core;
using HelloOtp.Linux.Platform;

namespace HelloOtp.Linux.Ui;

/// <summary>The small always-on-top lock. Click for codes, drag to move, right-click for more.</summary>
internal sealed class FloatingIcon : Window
{
    private const double Size = 48;
    private const double DragThreshold = 4;

    private readonly Controller _controller;
    private readonly MenuItem _startupItem;
    private PixelPoint _pressScreen;
    private PixelPoint _pressPosition;
    private bool _pressed;
    private bool _dragging;

    public FloatingIcon(Controller controller)
    {
        _controller = controller;
        Title = "HelloOtp";
        Icon = Look.BadgeIcon();
        Width = Size;
        Height = Size;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        WindowStartupLocation = WindowStartupLocation.Manual;

        _startupItem = new MenuItem { Header = "Start at login", ToggleType = MenuItemToggleType.CheckBox };
        _startupItem.Click += (_, _) => Autostart.IsEnabled = !Autostart.IsEnabled;

        var badge = Look.LockBadge(Size);
        badge.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(badge, "Click for codes, drag to move, right-click for more");
        var menu = new ContextMenu
        {
            Items =
            {
                Item("Minimize to tray", () => _controller.SetFloatingIconVisible(false)),
                new Separator(),
                Item("Import from Google Authenticator...", () => _controller.OpenImport(manualFocus: false)),
                Item("Add account...", () => _controller.OpenImport(manualFocus: true)),
                Item("Manage accounts...", _controller.OpenManage),
                Item("Sync between PCs...", _controller.OpenSync),
                new Separator(),
                ThemeMenu(),
                _startupItem,
                new Separator(),
                Item("Quit", _controller.Quit),
            },
        };
        menu.Opening += (_, _) => _startupItem.IsChecked = Autostart.IsEnabled;
        badge.ContextMenu = menu;
        Content = badge;

        badge.PointerPressed += OnPointerPressed;
        badge.PointerMoved += OnPointerMoved;
        badge.PointerReleased += OnPointerReleased;
    }

    private MenuItem ThemeMenu()
    {
        var theme = new MenuItem { Header = "Theme" };
        foreach (var (choice, header) in new[] { (AppTheme.System, "Follow system"), (AppTheme.Light, "Light"), (AppTheme.Dark, "Dark") })
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "theme" };
            item.Click += (_, _) => _controller.SetTheme(choice);
            theme.Items.Add(item);
        }
        // Marks the current choice each time the menu opens.
        theme.SubmenuOpened += (_, _) =>
        {
            var current = _controller.ThemeChoice;
            var choices = new[] { AppTheme.System, AppTheme.Light, AppTheme.Dark };
            for (var i = 0; i < choices.Length; i++)
                ((MenuItem)theme.Items[i]!).IsChecked = choices[i] == current;
        };
        return theme;
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Puts the icon back where it was, or on the primary screen if that screen is gone.</summary>
    public void Restore(AppSettings settings)
    {
        var monitors = Screens.All.Select(screen => new MonitorArea(Look.ScreenKey(screen), Look.Work(screen), screen.IsPrimary)).ToList();
        if (monitors.Count == 0)
            return;
        var pixels = (int)Math.Ceiling(Size * (Screens.Primary?.Scaling ?? 1));
        var (x, y) = Placement.RestoreIcon(settings.IconDevice, settings.IconOffsetX, settings.IconOffsetY, pixels, monitors);
        Position = new PixelPoint(x, y);
    }

    /// <summary>The icon's area in pixels and the work area of its screen, to place the panel beside it.</summary>
    public (Core.PixelRect Icon, Core.PixelRect Work) Area()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var pixels = (int)Math.Ceiling(Size * RenderScaling);
        var icon = new Core.PixelRect(Position.X, Position.Y, Position.X + pixels, Position.Y + pixels);
        return (icon, screen != null ? Look.Work(screen) : icon);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _pressed = true;
        _dragging = false;
        _pressScreen = this.PointToScreen(e.GetPosition(this));
        _pressPosition = Position;
        e.Pointer.Capture((IInputElement?)sender);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed)
            return;
        var now = this.PointToScreen(e.GetPosition(this));
        var dx = now.X - _pressScreen.X;
        var dy = now.Y - _pressScreen.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < DragThreshold * RenderScaling)
            return;
        _dragging = true;
        Position = new PixelPoint(_pressPosition.X + dx, _pressPosition.Y + dy);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pressed || e.InitialPressMouseButton != MouseButton.Left)
            return;
        _pressed = false;
        e.Pointer.Capture(null);
        if (_dragging)
            SavePosition();
        else
            _controller.IconClicked();
    }

    private void SavePosition()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null)
            return;
        var settings = _controller.Settings;
        settings.IconDevice = Look.ScreenKey(screen);
        settings.IconOffsetX = Position.X - screen.WorkingArea.X;
        settings.IconOffsetY = Position.Y - screen.WorkingArea.Y;
        _controller.SaveSettings();
    }
}
