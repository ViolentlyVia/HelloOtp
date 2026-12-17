using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using HelloOtp.Core;

namespace HelloOtp.Linux.Ui;

/// <summary>Renames or deletes accounts. Holds the unlocked vault until it closes.</summary>
internal sealed class ManageWindow : Window
{
    private readonly UnlockedVault _vault;
    private readonly Action<byte[]> _save;
    private readonly HashSet<OtpAccount> _kept;
    private readonly StackPanel _list = new() { Spacing = 6 };

    public ManageWindow(UnlockedVault vault, Action<byte[]> save)
    {
        _vault = vault;
        _save = save;
        _kept = new HashSet<OtpAccount>(vault.Accounts);
        Title = "HelloOtp accounts";
        Icon = Look.BadgeIcon();
        Width = 580;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        foreach (var account in vault.Accounts)
            _list.Children.Add(Row(account));

        var layout = new DockPanel { Margin = new Thickness(16) };
        var intro = Look.Text("Rename or delete accounts. Changes apply when you save.");
        intro.Foreground = Look.Secondary;
        intro.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(intro, Dock.Top);
        var buttons = Look.ButtonRow(Look.Button("Cancel", (_, _) => Close()), Look.Button("Save", (_, _) => Save(), primary: true));
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(intro);
        layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer { Content = _list });
        Content = layout;

        Closed += (_, _) => _vault.Dispose();
    }

    private Control Row(OtpAccount account)
    {
        var issuer = new TextBox { Text = account.Issuer };
        var label = new TextBox { Text = account.Label, Margin = new Thickness(6, 0) };
        issuer.TextChanged += (_, _) => account.Issuer = issuer.Text ?? "";
        label.TextChanged += (_, _) => account.Label = label.Text ?? "";

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto") };
        row.Children.Add(issuer);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var delete = Look.Button("Delete", async (_, _) =>
        {
            var name = account.Issuer.Length > 0 ? account.Issuer : account.Label;
            if (await Dialog.ConfirmAsync($"Remove {name} from the vault? After you save, its codes can only come back by importing it again. If sync is on, it is also removed from your other PCs."))
            {
                _kept.Remove(account);
                _list.Children.Remove(row);
            }
        });
        Grid.SetColumn(delete, 2);
        row.Children.Add(delete);
        return row;
    }

    private void Save()
    {
        foreach (var account in _vault.Accounts.Where(account => !_kept.Contains(account)).ToList())
            _vault.Remove(account);
        _save(_vault.ToFileBytes());
        Close();
    }
}

/// <summary>Asks for the recovery code. The check runs while the window is open, so a wrong code can be retyped.</summary>
internal sealed class RecoveryWindow : Window
{
    private readonly Func<byte[], bool> _tryOpen;
    private readonly TaskCompletionSource<bool> _result = new();
    private readonly TextBox _code;
    private readonly TextBlock _error = Look.ErrorText();

    public RecoveryWindow(string reason, Func<byte[], bool> tryOpen, string heading = "Restore your vault", string action = "Restore")
    {
        _tryOpen = tryOpen;
        Title = "HelloOtp recovery";
        Icon = Look.BadgeIcon();
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _code = new TextBox { FontFamily = Look.Mono, FontSize = 15, PlaceholderText = "XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX" };
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                Look.Text(heading, 16, FontWeight.SemiBold),
                Look.Text(reason + " Enter the recovery code you saved at setup."),
                _code,
                _error,
                Look.ButtonRow(Look.Button("Cancel", (_, _) => Close()), Look.Button(action, (_, _) => Restore(), primary: true)),
            },
        };
        Opened += (_, _) => _code.Focus();
        Closed += (_, _) => _result.TrySetResult(false);
    }

    public Task<bool> ShowAsync()
    {
        Show();
        Activate();
        return _result.Task;
    }

    private void Restore()
    {
        byte[] code;
        try
        {
            code = RecoveryCode.Parse(_code.Text ?? "");
        }
        catch (FormatException error)
        {
            ShowError(error.Message);
            return;
        }

        try
        {
            if (_tryOpen(code))
            {
                _result.TrySetResult(true);
                Close();
            }
            else
            {
                ShowError("That code does not open this vault, or the vault file is damaged.");
            }
        }
        finally
        {
            SecretBuffer.Wipe(code);
        }
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }
}

/// <summary>Shows the new recovery code once, and only continues after you confirm you saved it.</summary>
internal sealed class SetupWindow : Window
{
    private readonly TaskCompletionSource<bool> _result = new();

    public SetupWindow(string recoveryCode, Func<string, Task<bool>> copy)
    {
        Title = "HelloOtp recovery code";
        Icon = Look.BadgeIcon();
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var saved = new CheckBox { Content = "I have saved this code", Margin = new Thickness(0, 8, 0, 0) };
        var create = Look.Button("Create vault", (_, _) =>
        {
            _result.TrySetResult(true);
            Close();
        }, primary: true);
        create.IsEnabled = false;
        saved.IsCheckedChanged += (_, _) => create.IsEnabled = saved.IsChecked == true;

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                Look.Text("Save your recovery code", 16, FontWeight.SemiBold),
                Look.Text("If KWallet is reset or this PC is reinstalled, this code is the only way back into your vault, and it is what lets another PC join through sync. It will not be shown again. Write it down and keep it somewhere safe."),
                new TextBox { Text = recoveryCode, IsReadOnly = true, FontFamily = Look.Mono, FontSize = 15, TextAlignment = TextAlignment.Center, Padding = new Thickness(6, 10) },
                new StackPanel { Orientation = Orientation.Horizontal, Children = { Look.Button("Copy", async (_, _) => await copy(recoveryCode)) } },
                saved,
                Look.ButtonRow(Look.Button("Cancel", (_, _) => Close()), create),
            },
        };
        Closed += (_, _) => _result.TrySetResult(false);
    }

    public Task<bool> ShowAsync()
    {
        Show();
        Activate();
        return _result.Task;
    }
}
