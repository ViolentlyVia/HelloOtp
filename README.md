# HelloOtp

A small floating icon for Windows and Linux. Click it, confirm it is you, and click a two-factor code to copy it. Everything stays on your PC unless you turn on sync, which shares only encrypted files through a folder you choose.

On Windows you confirm with Windows Hello. On Linux (KDE Plasma) you confirm with the system's own prompt; see [Linux](#linux).

## Install

Needs Windows 10 2004 or later with Windows Hello (PIN, fingerprint or face) set up.

Download `HelloOtp-vX.Y.Z-win-x64.zip` from [Releases](../../releases), extract it, and run this in the extracted folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

One admin prompt appears, for the firewall rule that blocks the app from the network. Installs to `%LOCALAPPDATA%\Programs\HelloOtp` and starts at sign-in. Use `-NoFirewall` or `-NoStartup` to skip those steps.

To build from source instead, install the .NET 10 SDK and run `install\install.ps1` from a copy of this repository.

## First run

1. Click the icon. Windows Hello confirms a few times while the vault is created.
2. Save the recovery code. It is shown once, and it is the only way back in after a Windows Hello reset or a Windows reinstall.
3. In Google Authenticator, choose Transfer accounts, then Export, and capture the QR codes. Larger exports span several QR codes.
4. In the import window, choose the images or paste a screenshot, then save.
5. Delete the QR images. They contain your secrets.

## Daily use

| Action | Result |
|---|---|
| Click the icon | The code panel. Windows Hello asks first if Windows has locked or slept since the last check, or that check is 12 hours old. |
| Click a code, or press Enter on the selected one | Copies it, closes the panel, and returns to your previous window |
| Type in the panel | Filters accounts. Up and Down move the selection. |
| Press + in the panel | Freezes the screen so you can drag around a QR code. Its account is added to the vault. |
| Drag the icon | Moves it. It remembers the monitor. |
| Right-click the icon | Minimize to tray, import, add, manage, start with Windows, quit |
| Click the tray icon | Opens the code panel next to the tray |
| Double-click the tray icon | Shows the floating lock icon, or minimizes it to the tray. It stays that way after a restart. |
| Right-click the tray icon | The same actions as the floating icon's menu |

The panel locks on Esc, clicking away, 60 seconds idle, sleep, or locking Windows. The clipboard clears after 30 seconds.

## Sync between PCs

1. On the PC that has your accounts, right-click the icon, choose **Sync between PCs...**, and pick a folder your PCs can all reach, such as one in OneDrive or on a network share.
2. Wait for the file to reach the other PC. Install HelloOtp there and choose the same option and folder.
3. Enter your recovery code and pass Windows Hello. If that PC already had accounts, they are merged in, and it uses the first PC's recovery code from then on.

After that, each PC syncs when you open your codes and after you add or remove an account, with no extra Windows Hello prompts. Removing an account removes it everywhere. If the folder is unavailable, your codes still open and sync tries again later.

Choose the same menu item to see the last sync or turn sync off on that PC.

## Recovery

If Windows Hello can no longer open the vault, HelloOtp asks for the recovery code and binds the vault to a new Hello key. The previous vault version is kept as `vault.bak` in `%LOCALAPPDATA%\HelloOtp`.

Back up `vault.bin` together with your recovery code to move to another PC.

## Limits

Time-based codes only. Counter-based (HOTP) accounts are skipped with a warning. Codes depend on the Windows clock being correct.

See [docs/threat-model.md](docs/threat-model.md) for what this does and does not protect against.

## Linux

Built for Kubuntu 24.04 and other KDE Plasma desktops on Debian or Ubuntu, 64-bit Intel or AMD. It works on Wayland and X11 sessions.

### Install

Download `hellootp_X.Y.Z_amd64.deb` from [Releases](../../releases) and run:

```sh
sudo apt install ./hellootp_X.Y.Z_amd64.deb
```

Then start HelloOtp from the application menu. Right-click the icon and choose **Start at login** to have it start with your session.

The package installs:

- the app in `/usr/lib/hellootp`
- a system prompt rule, so HelloOtp can ask for your password or fingerprint
- an AppArmor profile that stops the kernel from letting the app use the network

To remove it, run `sudo apt remove hellootp`. Your vault stays in `~/.local/share/hellootp`.

### How unlocking works

- **Each unlock:** the system's authentication prompt appears. It asks for your password, or your fingerprint if fingerprint sign-in is set up.
- **The vault key:** a random key that HelloOtp keeps in KWallet opens the vault, the way Windows Hello does on Windows. The first time, KWallet asks whether to allow HelloOtp.
- **Recovery:** if KWallet is reset, HelloOtp asks for your recovery code and stores a new key.

### Differences from Windows

- **+ in the panel** opens KDE's screenshot tool. Pick the area with the QR code. HelloOtp reads the picture, then deletes it.
- **Clipboard:** copied codes are marked as secret, so KDE's clipboard history does not keep them. They clear after 30 seconds.
- **Clicking the tray icon** opens the panel at the bottom right of the main screen.
- **Screen capture:** Linux cannot hide windows from screen capture.
- **Theme:** HelloOtp follows your KDE colour scheme and switches when you change it. To force light or dark, use **Theme** in the icon or tray menu.

### Desktop widget

The package also installs a Plasma widget, **HelloOtp Codes**. Right-click the desktop, choose **Add or Manage Widgets**, and drag it out, or add it to a panel.

- Click **Unlock** and pass the same prompt as the floating icon. Your codes appear in the widget with countdown rings.
- Click a code to copy it.
- The codes hide after a minute without use, when you press **Lock**, or when the screen locks.
- If HelloOtp isn't running, the widget offers to start it.

The widget only displays codes. HelloOtp keeps the vault and answers only Plasma's own shell, so other programs can't ask it for codes this way. If the widget doesn't appear in the list right after installing, run `systemctl --user restart plasma-plasmashell`.

### Sync with Windows

Sync works between Windows and Linux. Both read and write the same encrypted files.

KDE's `smb://` locations in Dolphin are visible only to KDE apps. HelloOtp needs a real mount. For a Windows or Samba share, install `cifs-utils`, then create a credentials file readable only by root:

```sh
sudo apt install cifs-utils
sudo install -m 600 /dev/null /etc/hellootp-share.cred
sudoedit /etc/hellootp-share.cred
```

The credentials file has these two lines:

```
username=YOUR_SHARE_USER
password=YOUR_SHARE_PASSWORD
```

Add this line to `/etc/fstab`, with your server, share and Linux user name:

```
//SERVER/SHARE  /mnt/hellootp-sync  cifs  credentials=/etc/hellootp-share.cred,uid=YOUR_USER,gid=YOUR_USER,file_mode=0600,dir_mode=0700,nofail,x-systemd.automount  0  0
```

Then mount it:

```sh
sudo mkdir -p /mnt/hellootp-sync
sudo systemctl daemon-reload
sudo mount /mnt/hellootp-sync
```

In HelloOtp, choose **Sync between PCs...** and pick the folder under `/mnt/hellootp-sync` that your Windows PC uses. On Windows, pick the same folder by its `\\SERVER\SHARE\...` path.

### If the AppArmor profile causes problems

If HelloOtp will not start after installing, check the system log for `apparmor="DENIED"` lines naming `hellootp`. To turn the profile off, run:

```sh
sudo apparmor_parser -R /etc/apparmor.d/hellootp
sudo ln -s /etc/apparmor.d/hellootp /etc/apparmor.d/disable/
```

The app has no network code either way. The profile is a second layer.

## Development

```powershell
dotnet test
```

`install\build-release.ps1` builds the Windows zip and the Linux `.deb` from committed code. The `.deb` is written by `tools/MakeDeb`, so it builds on Windows too.

To remove the app, run `uninstall.ps1` from the release zip or the `install` folder. The vault is kept unless you pass `-DeleteVault`.
