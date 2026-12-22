using Avalonia;
using Avalonia.Controls;
using HelloOtp.Linux.Platform;

namespace HelloOtp.Linux.Ui;

/// <summary>The system tray icon, shown by Plasma's status notifier area.</summary>
internal static class TrayMenu
{
    public static TrayIcon Create(Controller controller)
    {
        var tray = new TrayIcon
        {
            Icon = Look.BadgeIcon(),
            ToolTipText = "HelloOtp",
            IsVisible = true,
        };
        tray.Clicked += (_, _) => controller.TrayClicked();
        Refresh(controller, tray);
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });
        return tray;
    }

    /// <summary>Rebuilds the menu so its check marks and wording match the current settings.</summary>
    public static void Refresh(Controller controller, TrayIcon? tray)
    {
        if (tray == null)
            return;

        var startup = new NativeMenuItem("Start at login") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = Autostart.IsEnabled };
        startup.Click += (_, _) =>
        {
            Autostart.IsEnabled = !Autostart.IsEnabled;
            startup.IsChecked = Autostart.IsEnabled;
        };

        tray.Menu = new NativeMenu
        {
            Item("Show codes", controller.TrayClicked),
            Item(controller.FloatingIconVisible ? "Minimize to tray" : "Show floating icon",
                () => controller.SetFloatingIconVisible(!controller.FloatingIconVisible)),
            new NativeMenuItemSeparator(),
            Item("Import from Google Authenticator...", () => controller.OpenImport(manualFocus: false)),
            Item("Add account...", () => controller.OpenImport(manualFocus: true)),
            Item("Manage accounts...", controller.OpenManage),
            Item("Sync between PCs...", controller.OpenSync),
            new NativeMenuItemSeparator(),
            new NativeMenuItem("Theme")
            {
                Menu = new NativeMenu
                {
                    ThemeItem(controller, AppTheme.System, "Follow system"),
                    ThemeItem(controller, AppTheme.Light, "Light"),
                    ThemeItem(controller, AppTheme.Dark, "Dark"),
                },
            },
            startup,
            Item("Lock now", controller.LockAll),
            new NativeMenuItemSeparator(),
            Item("Quit", controller.Quit),
        };
    }

    private static NativeMenuItem ThemeItem(Controller controller, string choice, string header)
    {
        var item = new NativeMenuItem(header) { ToggleType = MenuItemToggleType.Radio, IsChecked = controller.ThemeChoice == choice };
        item.Click += (_, _) => controller.SetTheme(choice);
        return item;
    }

    private static NativeMenuItem Item(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }
}
