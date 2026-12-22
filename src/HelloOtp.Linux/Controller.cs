using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using HelloOtp.Core;
using HelloOtp.Linux.Platform;
using HelloOtp.Linux.Ui;

namespace HelloOtp.Linux;

/// <summary>
/// Coordinates the system prompt, KWallet, the vault and the windows. Every unlock goes through here.
/// The flows match the Windows app's AppController, with the KWallet device key in place of the
/// Windows Hello signature, so vault files and sync stay compatible between the two.
/// </summary>
internal sealed class Controller
{
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(3);
    private const long SyncRetryMilliseconds = 60_000;
    private const long TrayToggleMilliseconds = 800;
    private static readonly TimeSpan WidgetIdleLimit = TimeSpan.FromSeconds(60);

    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly VaultStore _store = new(Paths.DataDirectory);
    private readonly HelloSession _session = new(new LinuxKeyProtector());
    private readonly DispatcherTimer _sessionTimer = new() { Interval = HelloSession.Lifetime };
    private readonly SessionWatcher _watcher = new();
    private readonly SafeClipboard _clipboard;
    private FloatingIcon? _icon;
    private TrayIcon? _tray;
    private CodePanel? _panel;
    private long _panelClosedAt = long.MinValue / 2;
    private bool _busy;
    private int _lockCount;
    private long _syncRetryAt;
    private string _syncStatus = "It has not synced since HelloOtp started. It syncs each time you open your codes.";
    private readonly DispatcherTimer _widgetTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private UnlockedVault? _widgetVault;
    private List<OtpAccount> _widgetAccounts = new();
    private DateTime _widgetUntil;
    private int _widgetGeneration;
    private bool _widgetUnlocking;
    private string? _widgetMessage;
    private DateTime _widgetMessageUntil;

    public Controller(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
        _clipboard = new SafeClipboard(() => _icon?.Clipboard);
        // Wipes the key at the deadline instead of leaving it in memory until the next click.
        _sessionTimer.Tick += (_, _) => EndHelloSession();
        _watcher.Locked += () => Dispatcher.UIThread.Post(LockAll);
        _widgetTimer.Tick += (_, _) =>
        {
            if (DateTime.UtcNow >= _widgetUntil)
                WidgetHide();
        };
    }

    public AppSettings Settings { get; } = AppSettings.Load(Paths.ConfigDirectory);

    public bool FloatingIconVisible => !Settings.HideFloatingIcon;

    public string ThemeChoice => AppTheme.Normalize(Settings.Theme);

    /// <summary>Switches between light, dark and following the desktop. The choice survives restarts.</summary>
    public void SetTheme(string choice)
    {
        choice = AppTheme.Normalize(choice);
        Settings.Theme = choice == AppTheme.System ? null : choice;
        SaveSettings();
        AppTheme.Apply(Settings.Theme);
        TrayMenu.Refresh(this, _tray);
    }

    public async Task StartAsync()
    {
        AppTheme.Apply(Settings.Theme);
        _icon = new FloatingIcon(this);
        _icon.Restore(Settings);
        // The icon window always exists, because the clipboard and dialogs need a window. Hidden, it is just not shown.
        _icon.Show();
        if (!FloatingIconVisible)
            _icon.Hide();
        _tray = TrayMenu.Create(this);
        await _watcher.StartAsync();
        try
        {
            await WidgetService.StartAsync(this);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Tmds.DBus.Protocol.DBusExceptionBase)
        {
            // The app works without the widget.
        }
    }

    public async Task StopAsync()
    {
        _watcher.Dispose();
        LockAll();
        await _clipboard.ClearIfStillOursAsync();
        if (_tray != null)
            _tray.IsVisible = false;
    }

    public void Quit() => _lifetime.Shutdown();

    /// <summary>Shows the floating lock icon or minimizes it to the tray. The choice survives restarts.</summary>
    public void SetFloatingIconVisible(bool visible)
    {
        Settings.HideFloatingIcon = !visible;
        SaveSettings();
        if (visible)
        {
            _icon?.Show();
            _icon?.Restore(Settings);
        }
        else
        {
            _icon?.Hide();
        }
        TrayMenu.Refresh(this, _tray);
    }

    public void SaveSettings()
    {
        try
        {
            Settings.Save(Paths.ConfigDirectory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void BeginHelloSession(UnlockedVault vault)
    {
        _session.Begin(vault.CopyKey());
        _sessionTimer.Stop();
        if (_session.IsActive)
            _sessionTimer.Start();
    }

    private void EndHelloSession()
    {
        _sessionTimer.Stop();
        _session.End();
    }

    /// <summary>Forgets the unlock and closes every window that can hold secrets. Each one wipes what it holds on close.</summary>
    public void LockAll()
    {
        _lockCount++;
        EndHelloSession();
        WidgetHide();
        foreach (var window in _lifetime.Windows.ToList())
        {
            if (window != _icon)
                window.Close();
        }
    }

    /// <summary>What the Plasma widget shows, as JSON. Codes are included only while the widget's view is open.</summary>
    public string WidgetState()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            var state = _widgetVault != null ? "open" : _widgetUnlocking ? "unlocking" : _store.Exists ? "locked" : "setup";
            json.WriteString("state", state);
            if (_widgetMessage != null && DateTime.UtcNow < _widgetMessageUntil)
                json.WriteString("message", _widgetMessage);
            if (_widgetVault != null)
            {
                var seconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                json.WriteNumber("locksIn", Math.Max(0, (int)Math.Ceiling((_widgetUntil - DateTime.UtcNow).TotalSeconds)));
                json.WriteStartArray("codes");
                for (var i = 0; i < _widgetAccounts.Count; i++)
                {
                    var account = _widgetAccounts[i];
                    json.WriteStartObject();
                    // Ids name a place in this view only, so nothing about an account leaks through them.
                    json.WriteString("id", $"{_widgetGeneration}:{i}");
                    json.WriteString("title", account.Issuer.Length > 0 ? account.Issuer : account.Label);
                    json.WriteString("subtitle", account.Issuer.Length > 0 ? account.Label : "");
                    json.WriteString("code", account.CodeAt(seconds));
                    json.WriteNumber("period", account.Period);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Opens the widget's view of the codes, asking for authentication as the panel would.</summary>
    public async void WidgetReveal()
    {
        if (_widgetVault != null)
        {
            _widgetUntil = DateTime.UtcNow + WidgetIdleLimit;
            return;
        }
        if (_busy || _widgetUnlocking)
            return;
        if (!_store.Exists)
        {
            // First run: the normal setup, then the import window.
            TrayClicked();
            return;
        }

        _busy = true;
        _widgetUnlocking = true;
        _widgetMessage = null;
        try
        {
            var vault = await UnlockAsync();
            if (vault == null)
            {
                SetWidgetMessage("Not unlocked.");
                return;
            }
            vault.ForgetKey();
            _widgetVault = vault;
            _widgetAccounts = vault.Accounts
                .OrderBy(account => account.Issuer, StringComparer.OrdinalIgnoreCase)
                .ThenBy(account => account.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _widgetGeneration++;
            _widgetUntil = DateTime.UtcNow + WidgetIdleLimit;
            _widgetTimer.Start();
        }
        finally
        {
            _busy = false;
            _widgetUnlocking = false;
        }
    }

    /// <summary>Copies one code from the widget's open view. Using the view keeps it open for another minute.</summary>
    public async Task<string> WidgetCopyAsync(string id)
    {
        var parts = id.Split(':');
        if (_widgetVault == null || parts.Length != 2 || !int.TryParse(parts[0], out var generation) || generation != _widgetGeneration
            || !int.TryParse(parts[1], out var index) || index < 0 || index >= _widgetAccounts.Count)
            return WidgetState();

        var code = _widgetAccounts[index].CodeAt(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        SetWidgetMessage(await _clipboard.SetTextAsync(code) ? "Copied. The clipboard clears in 30 seconds." : "The clipboard is busy, so the code was not copied.");
        if (_widgetVault != null)
            _widgetUntil = DateTime.UtcNow + WidgetIdleLimit;
        return WidgetState();
    }

    private void SetWidgetMessage(string message)
    {
        _widgetMessage = message;
        _widgetMessageUntil = DateTime.UtcNow.AddSeconds(4);
    }

    /// <summary>Closes the widget's view and wipes the secrets it held.</summary>
    public void WidgetHide()
    {
        _widgetTimer.Stop();
        _widgetAccounts = new List<OtpAccount>();
        _widgetVault?.Dispose();
        _widgetVault = null;
        _widgetMessage = null;
    }

    public void IconClicked()
    {
        var (icon, work) = _icon!.Area();
        OpenPanel(icon, work);
    }

    public void TrayClicked()
    {
        // Pressing the tray icon takes focus from an open panel, which closes it. Without this
        // check, the end of that same click would open the panel again.
        if (Environment.TickCount64 - _panelClosedAt < TrayToggleMilliseconds)
            return;

        // The tray does not say where it was clicked. Plasma's panel is at the bottom right by default.
        var screen = _icon?.Screens.Primary;
        if (screen == null)
            return;
        var work = Look.Work(screen);
        OpenPanel(new Core.PixelRect(work.Right - 1, work.Bottom - 1, work.Right, work.Bottom), work);
    }

    private async void OpenPanel(Core.PixelRect anchor, Core.PixelRect workArea)
    {
        if (_panel != null)
        {
            _panel.Close();
            return;
        }
        if (_busy)
            return;

        _busy = true;
        try
        {
            if (!_store.Exists)
            {
                if (await SetupAsync())
                    new ImportWindow(this, manualFocus: false).Show();
                return;
            }

            var vault = await UnlockAsync();
            if (vault == null)
                return;

            vault.ForgetKey();
            _panel = new CodePanel(vault, _clipboard.SetTextAsync, () => AddFromScreen(anchor, workArea));
            _panel.Closed += (_, _) =>
            {
                _panel = null;
                _panelClosedAt = Environment.TickCount64;
            };
            _panel.ShowBeside(anchor, workArea);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Lets the user pick a QR code on screen with KDE's screenshot tool, adds its accounts, then returns to the panel.</summary>
    private async void AddFromScreen(Core.PixelRect anchor, Core.PixelRect workArea)
    {
        if (_busy)
            return;

        _busy = true;
        try
        {
            await ScanAndAddAsync();
        }
        finally
        {
            _busy = false;
        }

        // Locking during the scan ends the session. Reopening then would raise a prompt nobody asked for.
        if (_session.IsActive)
            OpenPanel(anchor, workArea);
    }

    private async Task ScanAndAddAsync()
    {
        while (true)
        {
            var (path, error) = await ScreenshotPortal.TakeAsync();
            if (error != null)
            {
                await Dialog.InfoAsync($"The screenshot could not be taken. {error}\n\nYou can still add accounts from an image or a link with Import in the menu.");
                return;
            }
            if (path == null)
                return;

            IReadOnlyList<string> links;
            try
            {
                links = await Task.Run(() => DecodeScreenshot(path));
            }
            finally
            {
                TryDelete(path);
            }

            if (links.Count > 0)
            {
                foreach (var link in links)
                    await AddScannedAsync(link);
                return;
            }

            if (!await Dialog.ConfirmAsync("No QR code could be read in that picture. Try again?"))
                return;
        }
    }

    private static IReadOnlyList<string> DecodeScreenshot(string path)
    {
        using var bitmap = new Avalonia.Media.Imaging.Bitmap(path);
        var pixels = Look.Bgra(bitmap, forceOpaque: true, out var width, out var height);
        try
        {
            // A whole screen can hold several codes. A small selected area reads best through the snip decoder.
            var links = QrDecoder.DecodeBgra32(pixels, width, height);
            if (links.Count > 0)
                return links;
            var single = QrDecoder.DecodeSnip(pixels, width, height);
            return single == null ? Array.Empty<string>() : new[] { single };
        }
        finally
        {
            SecretBuffer.Wipe(pixels);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            // Overwrite first, so the picture of the QR code does not linger on disk.
            var length = new FileInfo(path).Length;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                stream.Write(new byte[length]);
            }
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task AddScannedAsync(string text)
    {
        MigrationBatch batch;
        try
        {
            batch = OtpLinks.Parse(text);
        }
        catch (FormatException error)
        {
            await Dialog.InfoAsync(error.Message);
            return;
        }

        var notes = new List<string>(batch.Skipped.Select(skipped => "Skipped " + skipped));
        if (batch.Accounts.Count > 0)
        {
            var total = batch.Accounts.Count;
            using var vault = await UnlockAsync();
            if (vault == null)
            {
                foreach (var account in batch.Accounts)
                    account.Dispose();
                return;
            }

            var added = AccountMerge.Merge(vault.Accounts, batch.Accounts);
            _store.Write(vault.ToFileBytes());
            PublishChanges();
            if (added < total)
                notes.Insert(0, added == 0 ? "That account is already in your vault." : $"Added {added}. {total - added} already in your vault.");
        }

        if (batch.BatchSize > 1)
            notes.Add($"Google split this export into {batch.BatchSize} QR codes. Press + to add the others.");
        if (notes.Count > 0)
            await Dialog.InfoAsync(string.Join("\n", notes));
    }

    public async void OpenImport(bool manualFocus)
    {
        var existing = _lifetime.Windows.OfType<ImportWindow>().FirstOrDefault();
        if (existing != null)
        {
            existing.Activate();
            return;
        }
        if (_busy)
            return;

        _busy = true;
        try
        {
            if (_store.Exists || await SetupAsync())
                new ImportWindow(this, manualFocus).Show();
        }
        finally
        {
            _busy = false;
        }
    }

    public async void OpenManage()
    {
        var existing = _lifetime.Windows.OfType<ManageWindow>().FirstOrDefault();
        if (existing != null)
        {
            existing.Activate();
            return;
        }
        if (_busy || !_store.Exists)
            return;

        _busy = true;
        try
        {
            var vault = await UnlockAsync();
            if (vault != null)
                new ManageWindow(vault, bytes =>
                {
                    _store.Write(bytes);
                    PublishChanges();
                }).Show();
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Unlocks, merges the accounts and saves. Takes ownership of the accounts on success.</summary>
    public async Task<int?> AddAccountsAsync(List<OtpAccount> accounts)
    {
        if (_busy)
            return null;

        _busy = true;
        try
        {
            using var vault = await UnlockAsync();
            if (vault == null)
                return null;
            var added = AccountMerge.Merge(vault.Accounts, accounts);
            _store.Write(vault.ToFileBytes());
            PublishChanges();
            return added;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Opens the vault and brings in changes from other PCs.</summary>
    private async Task<UnlockedVault?> UnlockAsync()
    {
        var vault = await OpenVaultAsync();
        if (vault != null && !await SyncAsync(vault))
        {
            vault.Dispose();
            return null;
        }
        return vault;
    }

    /// <summary>
    /// Exchanges changes with the shared folder. A slow or missing folder never stops the codes from
    /// opening; it is retried a minute later. Returns false if the screen locked while this was waiting.
    /// </summary>
    private async Task<bool> SyncAsync(UnlockedVault vault)
    {
        var folder = Settings.SyncFolder;
        var ownName = Settings.SyncFile;
        if (folder == null || ownName == null || Environment.TickCount64 < _syncRetryAt)
            return true;

        var lockCount = _lockCount;
        try
        {
            var files = await Task.Run(() => SyncFolder.ReadAll(folder)).WaitAsync(SyncTimeout);
            if (lockCount != _lockCount)
                return false;

            // No awaits from reading the saved vault to writing it, so a save cannot slip between them.
            var outcome = VaultSync.Apply(vault, _store.Read(), files, ownName);
            if (outcome.Local != null)
                _store.Write(outcome.Local);
            if (outcome.Own != null)
                await Task.Run(() => SyncFolder.Write(folder, ownName, outcome.Own)).WaitAsync(SyncTimeout);

            _syncStatus = $"Last synced at {DateTime.Now:t}.";
            if (outcome.Unreadable > 0)
                _syncStatus += $" {outcome.Unreadable} file(s) in the folder could not be read. They may still be copying, or belong to a different vault.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or VaultException or ArgumentException or NotSupportedException)
        {
            _syncRetryAt = Environment.TickCount64 + SyncRetryMilliseconds;
            _syncStatus = $"The last sync failed at {DateTime.Now:t}: {e.Message}";
        }
        return lockCount == _lockCount;
    }

    /// <summary>Sends a change just saved here to the folder. If that is not possible now, the next unlock sends it.</summary>
    private async void PublishChanges()
    {
        if (Settings.SyncFolder == null)
            return;
        var key = _session.TryCopyKey();
        if (key == null)
            return;

        UnlockedVault vault;
        try
        {
            vault = Vault.OpenWithKey(_store.Read(), key);
        }
        catch (Exception e) when (e is IOException or VaultException)
        {
            return;
        }
        finally
        {
            SecretBuffer.Wipe(key);
        }

        using (vault)
            await SyncAsync(vault);
    }

    public async void OpenSync()
    {
        if (_busy)
            return;

        _busy = true;
        try
        {
            if (Settings.SyncFolder != null)
                await ReviewSyncAsync(Settings.SyncFolder);
            else
                await TurnOnSyncAsync();
        }
        catch (Exception e)
        {
            // This runs from a menu click, where an uncaught exception would end the whole app.
            await Dialog.InfoAsync($"Sync could not continue: {e.Message}", "HelloOtp sync");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ReviewSyncAsync(string folder)
    {
        if (!await Dialog.ConfirmAsync(
                $"Syncing through:\n{folder}\n\n{_syncStatus}\n\nTurn sync off on this PC? Your accounts stay here, and this PC's file is removed from the folder.",
                yes: "Turn off", no: "Keep syncing", title: "HelloOtp sync"))
            return;

        var ownName = Settings.SyncFile;
        Settings.SyncFolder = null;
        Settings.SyncFile = null;
        SaveSettings();
        try
        {
            if (ownName != null)
                await Task.Run(() => SyncFolder.Delete(folder, ownName)).WaitAsync(SyncTimeout);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException)
        {
            await Dialog.InfoAsync($"Sync is off, but this PC's file could not be removed from the folder: {e.Message}", "HelloOtp sync");
        }
    }

    private async Task TurnOnSyncAsync()
    {
        var (picked, error) = await Portal.OpenAsync(_icon, "Choose a folder all your PCs can reach", folder: true);
        if (error != null)
        {
            await Dialog.InfoAsync($"The folder dialog could not be opened. {error}", "HelloOtp sync");
            return;
        }
        var folder = picked.Count > 0 && picked[0].IsFile ? picked[0].LocalPath : null;
        if (folder == null)
        {
            if (picked.Count > 0)
                await Dialog.InfoAsync("That folder is not mounted on this PC. Mount the network share first, as the README describes, then choose it under its mount point.", "HelloOtp sync");
            return;
        }

        List<SyncFile> files;
        try
        {
            files = await Task.Run(() => SyncFolder.ReadAll(folder)).WaitAsync(SyncTimeout);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException)
        {
            await Dialog.InfoAsync($"That folder could not be read: {e.Message}", "HelloOtp sync");
            return;
        }

        if (files.Count == 0)
        {
            // Saying yes on a second PC before the file arrives would start a separate vault.
            if (!await Dialog.ConfirmAsync(
                    "This folder has no synced vault yet. Start syncing this PC's vault here?\n\nIf your other PC already syncs to this folder, choose No and try again once its file has arrived.",
                    title: "HelloOtp sync"))
                return;
        }

        if (!_store.Exists && files.Count == 0 && !await SetupAsync())
            return;

        UnlockedVault? local = null;
        if (_store.Exists)
        {
            local = await OpenVaultAsync();
            if (local == null)
                return;
        }

        using (local)
        {
            if (local != null && (files.Count == 0 || VaultSync.AnyOpensWith(local, files)))
            {
                await FinishTurningOnAsync(local, folder);
                return;
            }

            using var joined = await JoinAsync(files, local);
            if (joined != null)
                await FinishTurningOnAsync(joined, folder);
        }
    }

    /// <summary>Adopts the vault another PC put in the folder, keeping any accounts already on this PC.</summary>
    private async Task<UnlockedVault?> JoinAsync(List<SyncFile> files, UnlockedVault? local)
    {
        var reason = local == null
            ? "This folder holds the vault from your other PC."
            : "This folder holds a different vault from the one on this PC. Your accounts here will be merged into it, and from now on this PC uses its recovery code.";
        UnlockedVault? joined = null;
        var window = new RecoveryWindow(reason, code =>
        {
            joined?.Dispose();
            joined = VaultSync.OpenWithRecovery(files, code);
            return joined != null;
        }, heading: "Join your synced vault", action: "Join");
        if (!await window.ShowAsync() || joined == null)
        {
            joined?.Dispose();
            return null;
        }

        // The vault on this PC already opened with the existing device key, so keep it. Otherwise make one.
        var device = local != null ? await KWallet.ReadAsync() : await KWallet.ReadOrCreateAsync();
        if (!await ReportWallet(device))
        {
            joined.Dispose();
            return null;
        }

        try
        {
            // An open Manage window holds the old vault key, and saving would replace the joined vault.
            foreach (var manage in _lifetime.Windows.OfType<ManageWindow>().ToList())
                manage.Close();

            joined.RewrapHello(device.Key);
            if (local != null)
                VaultSync.Merge(joined, local);
            _store.Write(joined.ToFileBytes());
            BeginHelloSession(joined);
            return joined;
        }
        finally
        {
            SecretBuffer.Wipe(device.Key);
        }
    }

    private async Task FinishTurningOnAsync(UnlockedVault vault, string folder)
    {
        Settings.SyncFolder = folder;
        Settings.SyncFile = SyncFolder.NewFileName(Environment.MachineName);
        SaveSettings();
        _syncRetryAt = 0;
        await SyncAsync(vault);
        await Dialog.InfoAsync($"Sync is on, using:\n{folder}\n\n{_syncStatus}", "HelloOtp sync");
    }

    /// <summary>Opens the vault, asking for authentication only if there is no live session from an earlier check.</summary>
    private async Task<UnlockedVault?> OpenVaultAsync()
    {
        var key = _session.TryCopyKey();
        if (key != null)
        {
            try
            {
                return Vault.OpenWithKey(_store.Read(), key);
            }
            catch (VaultException)
            {
                // The file no longer matches the remembered key, so fall through to a real check.
                EndHelloSession();
            }
            finally
            {
                SecretBuffer.Wipe(key);
            }
        }

        var vault = await UnlockWithDeviceKeyAsync();
        if (vault != null)
            BeginHelloSession(vault);
        return vault;
    }

    private async Task<UnlockedVault?> UnlockWithDeviceKeyAsync()
    {
        if (!await AuthorizeAsync())
            return null;

        var device = await KWallet.ReadAsync();
        try
        {
            switch (device.Status)
            {
                case WalletStatus.Success:
                    try
                    {
                        return Vault.OpenWithHello(_store.Read(), device.Key);
                    }
                    catch (VaultException)
                    {
                        return await RecoverAsync("The key in KWallet does not open your vault. This can happen after KWallet was reset, or if the vault came from another PC.");
                    }
                case WalletStatus.Missing:
                    return await RecoverAsync("HelloOtp's key is missing from KWallet. This happens after KWallet is reset or a new wallet is made.");
                default:
                    await ReportWallet(device);
                    return null;
            }
        }
        finally
        {
            SecretBuffer.Wipe(device.Key);
        }
    }

    private async Task<bool> SetupAsync()
    {
        if (!await AuthorizeAsync())
            return false;

        var device = await KWallet.ReadOrCreateAsync();
        if (!await ReportWallet(device))
            return false;

        var recovery = RecoveryCode.Generate();
        try
        {
            if (!await new SetupWindow(RecoveryCode.Format(recovery), _clipboard.SetTextAsync).ShowAsync())
                return false;
            using var vault = Vault.Create(device.Key, recovery);
            _store.Write(vault.ToFileBytes());
            BeginHelloSession(vault);
            return true;
        }
        finally
        {
            SecretBuffer.Wipe(device.Key);
            SecretBuffer.Wipe(recovery);
        }
    }

    private async Task<UnlockedVault?> RecoverAsync(string reason)
    {
        var file = _store.Read();
        UnlockedVault? vault = null;
        var window = new RecoveryWindow(reason, code =>
        {
            try
            {
                vault?.Dispose();
                vault = Vault.OpenWithRecovery(file, code);
                return true;
            }
            catch (VaultException)
            {
                vault = null;
                return false;
            }
        });
        if (!await window.ShowAsync() || vault == null)
        {
            vault?.Dispose();
            return null;
        }

        var device = await KWallet.ReplaceAsync();
        if (!await ReportWallet(device))
        {
            vault.Dispose();
            return null;
        }

        try
        {
            vault.RewrapHello(device.Key);
            _store.Write(vault.ToFileBytes());
            return vault;
        }
        finally
        {
            SecretBuffer.Wipe(device.Key);
        }
    }

    /// <summary>The system's own prompt: fingerprint or password, as set up for this account.</summary>
    private static async Task<bool> AuthorizeAsync()
    {
        var (status, error) = await Polkit.AuthorizeAsync();
        switch (status)
        {
            case GateStatus.Allowed:
                return true;
            case GateStatus.Unavailable:
                await Dialog.InfoAsync(
                    $"The system authentication prompt is not available, so nothing was unlocked.\n\n{error}\n\nCheck that HelloOtp was installed from its package, which adds the prompt's rule.");
                return false;
            default:
                return false;
        }
    }

    private static async Task<bool> ReportWallet(WalletResult result)
    {
        if (result.Status == WalletStatus.Success)
            return true;
        await Dialog.InfoAsync(
            $"KWallet could not give HelloOtp its key, so nothing was changed.\n\n{result.Error}\n\nOpen System Settings, KDE Wallet, check the wallet subsystem is on, then try again.");
        return false;
    }
}
