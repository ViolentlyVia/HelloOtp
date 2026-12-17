using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace HelloOtp.Linux.Platform;

/// <summary>
/// Copies codes marked as secret, which tells KDE's clipboard history (Klipper) not to keep them,
/// and clears the clipboard after 30 seconds if it still holds the code.
/// </summary>
internal sealed class SafeClipboard
{
    /// <summary>The format KDE password managers use to keep a copy out of Klipper's history.</summary>
    internal const string SecretHintFormat = "x-kde-passwordManagerHint";
    private static readonly TimeSpan ClearAfter = TimeSpan.FromSeconds(30);

    private readonly Func<IClipboard?> _clipboard;
    private readonly DispatcherTimer _timer = new() { Interval = ClearAfter };
    private string? _copied;

    public SafeClipboard(Func<IClipboard?> clipboard)
    {
        _clipboard = clipboard;
        _timer.Tick += async (_, _) => await ClearIfStillOursAsync();
    }

    public async Task<bool> SetTextAsync(string text)
    {
        var clipboard = _clipboard();
        if (clipboard == null)
            return false;

        var item = new DataTransferItem();
        item.SetText(text);
        item.Set(DataFormat.CreateStringPlatformFormat(SecretHintFormat), "secret");
        var data = new DataTransfer();
        data.Add(item);
        try
        {
            await clipboard.SetDataAsync(data);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
            return false;
        }

        _copied = text;
        _timer.Stop();
        _timer.Start();
        return true;
    }

    public async Task ClearIfStillOursAsync()
    {
        _timer.Stop();
        var copied = _copied;
        _copied = null;
        var clipboard = _clipboard();
        if (copied == null || clipboard == null)
            return;
        try
        {
            if (await clipboard.TryGetTextAsync() == copied)
                await clipboard.ClearAsync();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
        }
    }
}
