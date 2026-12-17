using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace HelloOtp.Linux.Ui;

/// <summary>Simple message and question windows. Avalonia has no message box of its own.</summary>
internal static class Dialog
{
    public static Task InfoAsync(string message, string title = "HelloOtp") => ShowAsync(title, message, "OK");

    public static async Task<bool> ConfirmAsync(string message, string yes = "Yes", string no = "No", string title = "HelloOtp") =>
        await ShowAsync(title, message, no, yes) == 1;

    /// <summary>Shows the message and returns the index of the button pressed, or 0 if the window was closed.</summary>
    public static Task<int> ShowAsync(string title, string message, params string[] buttons)
    {
        var result = new TaskCompletionSource<int>();
        var window = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = Look.BadgeIcon(),
        };

        var row = Look.ButtonRow();
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            row.Children.Add(Look.Button(buttons[i], (_, _) =>
            {
                result.TrySetResult(index);
                window.Close();
            }, primary: i == buttons.Length - 1));
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children = { new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, row },
        };
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                window.Close();
        };
        window.Closed += (_, _) => result.TrySetResult(0);
        window.Show();
        window.Activate();
        return result.Task;
    }
}
