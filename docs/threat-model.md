# Threat model

## What HelloOtp protects

Two-factor secrets, at rest and while locked.

| Situation | Result |
|---|---|
| Someone copies `vault.bin` off the PC | They get AES-256-GCM ciphertext. The key needs the TPM-backed Windows Hello key or the recovery code. |
| A program running as you reads the vault while it is locked | Same. It needs a Windows Hello signature, which requires you to pass a prompt. |
| The vault file is altered | Decryption fails. Every byte is authenticated. |
| Someone walks up to the locked PC | Locking ends the Hello session, so codes need Windows Hello again. |
| Windows clipboard history or cloud clipboard | Copied codes are marked to be excluded from both, and cleared after 30 seconds. |
| Screenshots, screen sharing, Recall | The panel and the windows showing secrets are excluded from capture. |

## What it does not protect against

- **Someone using your PC while it is unlocked.** After a Hello check, one click shows every code until Windows locks or 12 hours pass. Lock Windows when you step away.
- **Malware already running as you after a Hello check.** Until Windows locks or 12 hours pass, the vault key is in HelloOtp's memory. It is encrypted with `CryptProtectMemory`, but code injected into the process could decrypt it. Decoded secrets are in memory only while the panel is open. Malware could also read the clipboard, or try to trick you into passing a Hello prompt.
- **An attacker with your recovery code and the vault file.** Keep the code offline.
- **A compromised Windows or firmware.**
- **Displayed codes and text you type.** Six-digit codes and anything typed in the import window, including a pasted secret, pass through .NET strings, which cannot be wiped. Decoded secrets are kept in pinned byte buffers and wiped.
- **Your export QR codes.** They contain every secret in plain form. Delete the images after importing.
- **The frozen screen while adding from a QR code.** The picture of your screen is held in memory until you finish selecting. It is never saved to disk, and the overlay is excluded from screen capture. HelloOtp wipes its own copy, but Windows graphics memory cannot be wiped.

## Sync

Sync is off until you choose a folder. Each PC then writes its own encrypted `.hotp` file there and reads the others. HelloOtp only reads and writes files. OneDrive, or Windows file sharing for a network folder, moves them.

| Situation | Result |
|---|---|
| The folder's provider or someone with access copies the files | They get AES-256-GCM ciphertext. Without the recovery code the vault key cannot be recovered. |
| Someone alters a file or adds their own | It fails authentication and is ignored. Only a holder of the vault key can make a valid file. |
| Someone restores an old copy of a file | Nothing is undone. Newer changes and deletions always win a merge. |

What sync changes:

- **Your recovery code matters more.** A sync file has no Windows Hello protection, because Hello keys cannot leave a PC. Anyone with the recovery code and access to the folder can read every account, from anywhere. Keep the code offline.
- **Deleted accounts can linger in old copies.** A deletion removes the secret from each PC's file once that PC syncs, but cloud version history may keep older encrypted copies. If a code leaks, change it at the service as well.
- **A retired PC's file stays in the folder** until you turn sync off on that PC or delete the file.
- **Merges trust the Windows clock.** With two conflicting changes, the later timestamp wins.

## Key design

A random 256-bit vault key encrypts the accounts. It is stored twice:

- wrapped with a key derived by HKDF from the RSA signature that the Windows Hello key makes over a fixed challenge
- wrapped with a key derived by HKDF from a random 160-bit recovery code

Setup signs twice and refuses to continue if the signatures differ.

After a Hello check the vault key stays in memory, encrypted so only this process can read it. It is wiped when Windows locks, on sleep, on quit, or 12 hours after that check. Opening the panel does not extend the 12 hours.

## Zero connectivity

- The installer adds an outbound Windows Firewall block rule for `HelloOtp.exe`. This is the enforcement.
- A unit test fails if HelloOtp's own assemblies reference networking namespaces.
- Sync adds no network code. It uses ordinary file reads and writes on a folder you choose, and the firewall rule stays on.
- There is no updater, telemetry or crash reporting.
- Windows Hello runs in a Windows system process, not in HelloOtp.
- NuGet is used only when building from source.

The firewall rule matches the exe's path. If you skip it with `-NoFirewall`, the app still has no network code, but Windows is not enforcing that.

## Linux

The Linux version uses the same vault format, sync and recovery code. What differs is what stands in for Windows Hello.

| | Windows | Linux |
|---|---|---|
| Key that opens the vault | Made by a TPM-backed Windows Hello key that cannot leave the PC | A random 256-bit key stored in KWallet |
| Check before codes are shown | Windows Hello prompt | The system's polkit prompt (password, or fingerprint through PAM), never remembered |
| Held vault key | Encrypted with `CryptProtectMemory` | Masked with a random pad, kept out of swap with `mlock`, and the process is marked not dumpable |
| Network block | Windows Firewall rule | AppArmor profile denying `inet` and `inet6` |

What this means:

- **The Linux key is weaker than Windows Hello.** KWallet opens at login, so while you are logged in, a program running as you can ask KWallet for HelloOtp's key and open a copied vault file without any prompt. The polkit prompt stops HelloOtp from showing codes without you, but it does not protect the key itself. On Windows the key never leaves the TPM.
- **Someone who copies your home folder** gets the vault and your KWallet file. The wallet is encrypted with your login password, so a weak password weakens the vault.
- **Not dumpable** stops core dumps and stops other programs running as you from attaching a debugger to HelloOtp. Root can still read its memory. It also hides HelloOtp from the desktop portal, which refuses apps it cannot identify, so HelloOtp's D-Bus connection becomes dumpable for the one call that introduces it to the portal and is not dumpable again before any other call. File dialogs and screenshots go through that connection.
- **Windows are not hidden from screen capture.** Linux has no way to exclude a window from screenshots or screen sharing.
- **HelloOtp runs through XWayland** so its icon can stay on top. Other X11 apps on the same desktop can read X11 windows' contents and keystrokes. That falls under "malware running as you", which HelloOtp does not protect against.
- **Adding from the screen** goes through KDE's screenshot tool, which saves a picture to disk. HelloOtp overwrites and deletes it once read, but the filesystem may keep the old blocks.
- **The AppArmor profile** needs AppArmor 4, which Ubuntu 24.04 has. If it cannot load, the package still installs and the app has no network code, but the kernel does not enforce that. Run `sudo aa-status | grep hellootp` to check it is loaded.
- **The desktop widget** gets codes from HelloOtp over the session bus. HelloOtp answers only when the caller's program is `/usr/bin/plasmashell`, which it checks through the bus and `/proc`, and shows codes for a minute after an unlock that passed the usual check. The widget receives six- or eight-digit codes, never secrets. A program running as you could still get codes by loading its own widget into plasmashell. That falls under "malware running as you".
