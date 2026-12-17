using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using HelloOtp.Linux.Platform;
using HelloOtp.Core;

namespace HelloOtp.Linux.Ui;

/// <summary>Collects accounts from export QR images, pasted links or a typed secret, then saves them in one unlock.</summary>
internal sealed class ImportWindow : Window
{
    private readonly Controller _controller;
    private readonly List<OtpAccount> _staged = new();
    private readonly List<string> _warnings = new();
    private readonly Dictionary<int, (int Size, HashSet<int> Seen)> _batches = new();
    private readonly TextBox _links;
    private readonly TextBox _issuer;
    private readonly TextBox _label;
    private readonly TextBox _secret;
    private readonly TextBlock _summary;
    private readonly TextBlock _detail;
    private readonly TextBlock _error;
    private readonly Button _save;

    public ImportWindow(Controller controller, bool manualFocus)
    {
        _controller = controller;
        Title = "Add two-factor accounts";
        Icon = Look.BadgeIcon();
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _links = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80, PlaceholderText = "otpauth-migration://... or otpauth://..." };
        _issuer = new TextBox { PlaceholderText = "Site" };
        _label = new TextBox { PlaceholderText = "Account", Margin = new Thickness(6, 0) };
        _secret = new TextBox { PlaceholderText = "Secret key", PasswordChar = '•' };
        _summary = Look.Text("Nothing ready to save yet.", weight: FontWeight.SemiBold);
        _detail = new TextBlock { Foreground = Look.Secondary, TextWrapping = TextWrapping.Wrap };
        _error = Look.ErrorText();
        _save = Look.Button("Save", async (_, _) => await SaveAsync(), primary: true);
        _save.IsEnabled = false;

        var manual = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,Auto") };
        manual.Children.Add(_issuer);
        Grid.SetColumn(_label, 1);
        manual.Children.Add(_label);
        Grid.SetColumn(_secret, 2);
        manual.Children.Add(_secret);
        var addManual = Look.Button("Add", (_, _) => AddManual());
        addManual.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(addManual, 3);
        manual.Children.Add(addManual);

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 8,
                Children =
                {
                    Look.Text("From Google Authenticator", 15, FontWeight.SemiBold),
                    Look.Text("In Google Authenticator choose Transfer accounts, then Export. Use screenshots of the QR codes, or paste the links, one per line."),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            Look.Button("Choose images...", async (_, _) => await ChooseImagesAsync()),
                            Look.Button("Paste image", async (_, _) => await PasteImageAsync()),
                        },
                    },
                    _links,
                    new StackPanel { Orientation = Orientation.Horizontal, Children = { Look.Button("Add links", (_, _) => AddLinks()) } },
                    Look.Text("Or add one by hand", 15, FontWeight.SemiBold),
                    manual,
                    _error,
                    new Border { Height = 1, Background = Look.PanelBorder, Margin = new Thickness(0, 8) },
                    _summary,
                    _detail,
                    Look.ButtonRow(Look.Button("Cancel", (_, _) => Close()), _save),
                },
            },
        };

        Opened += (_, _) => (manualFocus ? _issuer : _links).Focus();
        Closed += (_, _) => WipeStaged();
    }

    private async Task ChooseImagesAsync()
    {
        // The desktop's own dialog, through the portal connection HelloOtp can use; see Platform/Portal.
        var (files, error) = await Portal.OpenAsync(this, "Choose Google Authenticator QR images", multiple: true,
            filterName: "Images", patterns: new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" });
        ClearError();
        if (error != null)
        {
            ShowError($"The file dialog could not be opened. {error}");
            return;
        }
        foreach (var file in files)
        {
            var name = Path.GetFileName(file.LocalPath);
            if (!file.IsFile)
            {
                ShowError($"{name} is not on a mounted drive, so it could not be opened.");
                continue;
            }
            try
            {
                await using var stream = File.OpenRead(file.LocalPath);
                using var bitmap = new Bitmap(stream);
                ProcessBitmap(bitmap, forceOpaque: false, name);
            }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                ShowError($"{name} could not be read as an image.");
            }
        }
        Refresh();
    }

    private async Task PasteImageAsync()
    {
        ClearError();
        var bitmap = Clipboard == null ? null : await Clipboard.TryGetBitmapAsync();
        if (bitmap == null)
        {
            ShowError("The clipboard has no image.");
            return;
        }
        using (bitmap)
            ProcessBitmap(bitmap, forceOpaque: true, "The clipboard image");
        Refresh();
    }

    private void ProcessBitmap(Bitmap bitmap, bool forceOpaque, string name)
    {
        var pixels = Look.Bgra(bitmap, forceOpaque, out var width, out var height);
        try
        {
            var links = QrDecoder.DecodeBgra32(pixels, width, height);
            if (links.Count == 0)
            {
                ShowError($"{name} has no readable QR code.");
                return;
            }
            foreach (var link in links)
                ProcessLink(link, name);
        }
        finally
        {
            SecretBuffer.Wipe(pixels);
        }
    }

    private void AddLinks()
    {
        ClearError();
        foreach (var line in (_links.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            ProcessLink(line, "A pasted line");
        _links.Text = "";
        Refresh();
    }

    private void ProcessLink(string link, string source)
    {
        try
        {
            if (MigrationPayload.IsMatch(link))
            {
                var batch = MigrationPayload.Parse(link);
                AccountMerge.Merge(_staged, batch.Accounts);
                _warnings.AddRange(batch.Skipped);
                if (!_batches.TryGetValue(batch.BatchId, out var seen))
                    _batches[batch.BatchId] = seen = (batch.BatchSize, new HashSet<int>());
                seen.Seen.Add(batch.BatchIndex);
            }
            else if (OtpAuthUri.IsMatch(link))
            {
                AccountMerge.Merge(_staged, new[] { OtpAuthUri.Parse(link) });
            }
            else
            {
                ShowError($"{source} is not a two-factor link.");
            }
        }
        catch (FormatException error)
        {
            ShowError($"{source}: {error.Message}");
        }
    }

    private void AddManual()
    {
        ClearError();
        var issuer = (_issuer.Text ?? "").Trim();
        var label = (_label.Text ?? "").Trim();
        if (issuer.Length == 0 && label.Length == 0)
        {
            ShowError("Enter a site or account name.");
            return;
        }
        try
        {
            AccountMerge.Merge(_staged, new[] { new OtpAccount(issuer, label, Base32.Decode(_secret.Text ?? "")) });
        }
        catch (FormatException error)
        {
            ShowError(error.Message);
            return;
        }
        _issuer.Text = "";
        _label.Text = "";
        _secret.Text = "";
        Refresh();
    }

    private void Refresh()
    {
        _summary.Text = _staged.Count switch
        {
            0 => "Nothing ready to save yet.",
            1 => "1 account ready to save.",
            _ => $"{_staged.Count} accounts ready to save.",
        };
        _save.IsEnabled = _staged.Count > 0;

        var detail = new StringBuilder();
        foreach (var account in _staged)
            detail.AppendLine(account.Issuer.Length > 0 ? $"{account.Issuer} ({account.Label})" : account.Label);
        foreach (var (size, seen) in _batches.Values)
        {
            var missing = Enumerable.Range(1, size).Where(number => !seen.Contains(number - 1)).ToList();
            if (missing.Count > 0)
                detail.AppendLine($"Google split this export into {size} QR codes. Still missing: {string.Join(", ", missing)}.");
        }
        foreach (var warning in _warnings)
            detail.AppendLine("Skipped " + warning);
        _detail.Text = detail.ToString().TrimEnd();
    }

    private async Task SaveAsync()
    {
        ClearError();
        _save.IsEnabled = false;
        var added = await _controller.AddAccountsAsync(_staged);
        if (added == null)
        {
            _save.IsEnabled = _staged.Count > 0;
            return;
        }

        // The merge moved or wiped every staged account.
        var duplicates = _staged.Count - added.Value;
        _staged.Clear();
        Close();
        await Dialog.InfoAsync(duplicates > 0 ? $"Added {added}. Skipped {duplicates} already in your vault." : $"Added {added}.");
    }

    private void WipeStaged()
    {
        foreach (var account in _staged)
            account.Dispose();
        _staged.Clear();
    }

    private void ShowError(string message)
    {
        _error.Text = _error.IsVisible ? _error.Text + "\n" + message : message;
        _error.IsVisible = true;
    }

    private void ClearError()
    {
        _error.Text = "";
        _error.IsVisible = false;
    }
}
