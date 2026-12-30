<img src="src/SshManager.App/Assets/app-256.png" width="72" align="left" alt="" />

# SSH Manager

A desktop app for Windows and Ubuntu (.NET 8) for managing `~/.ssh/config` hosts, keys and
tunnels without hand-editing files — and for looking after the servers behind them.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/hosts-light.png" />
  <img src="docs/screenshots/hosts-dark.png" alt="Hosts page: grouped host list with favourites, and the settings form of the selected host" />
</picture>

## Install on Windows

1. Download **`SshManager-Setup-x.y.z.exe`** from the [latest release](https://github.com/rahuljs/SshManager/releases/latest).
2. Run it. It installs for your user only (no admin prompt) into `%LOCALAPPDATA%\Programs\SSH Manager`
   and adds a Start menu entry. No .NET install is needed.
3. Windows SmartScreen may say **"Windows protected your PC"** because the app is not code-signed yet:
   choose **More info → Run anyway**. To check the download first, compare its hash with
   `SHA256SUMS.txt` from the same release:

   ```powershell
   Get-FileHash .\SshManager-Setup-1.0.0.exe -Algorithm SHA256
   ```

Prefer no installer? Use the `portable` zip from the release and run `SshManager.exe`.
Upgrading: run the newer setup; it replaces the old version and keeps your settings. The app tells you
when a new release is out (Settings ▸ About; once a day, only asks GitHub, can be turned off).
Uninstalling (Settings ▸ Apps) never touches your `.ssh` folder.

Requires Windows 10 1809 or later (x64) and the built-in OpenSSH client.

## Install on Ubuntu

For Ubuntu 22.04 and later (64-bit Intel/AMD). Download **`sshmanager_x.y.z_amd64.deb`** from the
[latest release](https://github.com/rahuljs/SshManager/releases/latest), then in that folder:

```bash
sudo apt install ./sshmanager_x.y.z_amd64.deb
```

It appears in the app list as **SSH Manager**; `sudo apt remove sshmanager` uninstalls it and never touches `~/.ssh`.
It is the same app with these differences:
- Saved passwords go to your login keyring (Passwords and Keys) instead of Windows Credential Manager.
- Terminals open in your desktop's own terminal app; deleted keys go to the Trash.
- There is no PuTTY import and no system-wide Ctrl+Alt+S shortcut.
- Settings are in `~/.config/SshManager/state.json`.

## Features

| | |
|---|---|
| **Sites**: every hosted site, with a file browser<br><img src="docs/screenshots/sites.png" alt="Sites tab with the site list and a folder listing" /> | **Dashboard**: server health, worst first<br><img src="docs/screenshots/dashboard.png" alt="Dashboard with critical, warning and healthy servers" /> |
| **Commands**: run and save commands per site<br><img src="docs/screenshots/commands.png" alt="Commands tab with command output" /> | **Keys**: what each key is and which hosts use it<br><img src="docs/screenshots/keys.png" alt="Keys page" /> |
| **Quick connect**: Ctrl+K<br><img src="docs/screenshots/quick-connect.png" alt="Quick connect search box" /> | |

*The screenshots use made-up servers.*

**Hosts**
- Card list grouped by a `# group: Name` comment, with ★ favourites, recent hosts, a status dot from
  the last test, search, and a right-click menu.
- New-host dialog, inline validation (duplicate alias, port range, missing key file, unknown ProxyJump).
- Settings form for common options, a **Raw** tab with syntax highlighting, and an **Effective (ssh -G)** tab.
- Hosts inside `Include`d files are listed with a file badge and saved back to their own file.
- **Connect** opens Windows Terminal; **Test** does a non-interactive login (`BatchMode=yes`).
- Undo/redo for every edit, Undo on delete, per-host "discard changes".
- **Export** all or some hosts to a file, either with what SSH Manager knows about them (favourites, start folders, sites,
  saved commands, tunnels) or as a plain ssh config. Passwords and private keys are never exported.
- **Import from a file**: an SSH Manager export or any ssh config. Pick the hosts you want; for a name you already use,
  compare the two and skip, rename or replace. Hosts with lines that can run a program on your PC (such as `ProxyCommand`)
  start unticked with the line shown, imported commands always ask before running, and one Undo takes it all back.
- **Import from PuTTY**: saved sessions (read-only from the registry) become hosts in a `PuTTY` group.

**Commands and sites**
- **Find sites** reads cPanel's domain list, nginx / Apache / IIS configs and the usual web folders (read-only), and
  tags each site (git, Laravel, WordPress, Composer, Node) with matching one-click suggestions.
- Run any command in a site's folder with live output, a Stop button and the exit code; or **Run in terminal** for
  sudo passwords and prompts. Commands travel base64-encoded, so quotes, `$` and `%` arrive exactly as typed.
- Save commands per site (with *ask before running*). Deletes, reboots, force-pushes and similar are always confirmed.

**Sites tab** (every hosted site on every server in one list)
- **Scan** one server or all of them (read-only; hosts that reach the same address as the same user are scanned once).
  Results are kept, grouped by server, and searchable by domain, folder or owner.
- Per site: **open a shell in its folder**, **new connection** (a saved host that logs in like the server and opens
  there, optionally as the folder's owner), **open in VS Code** (Remote - SSH), **open website**, add it to the host's
  Commands tab, or use it as the host's start folder.
- **Browse files**: a read-only folder browser (sizes, dates, owners; double-click to go in, Backspace to go up,
  type a path). Double-click a file for a read-only preview of its first 256 KB. Shell, new connection and VS Code
  work for any folder you browse to.

**Password servers**
- **Set up key login** (recommended): one click creates or picks a key and opens a terminal where you type the
  server password once; the key is added to `authorized_keys` and the password is never needed again.
- **Save password** (opt-in, per host): stored in Windows Credential Manager, encrypted for your account on this PC.
  SSH Manager acts as ssh's `SSH_ASKPASS` helper and answers only that host's password prompt; the password never
  appears on a command line, in the ssh config or in the app's files. Unknown host keys are never accepted silently.
  **Forget password** removes it.

**Keys**
- Every private key in `.ssh` with type, size, fingerprint, comment, passphrase, and which hosts use it.
- Flags missing `.pub` files, unused keys, keys other users can read, and hosts pointing at missing keys.
- Generate ed25519 / RSA-4096 (passphrases are typed in a terminal, never seen by the app), rebuild
  `.pub`, copy public key, install on a server (idempotent `authorized_keys` append), fix permissions,
  convert `.ppk` via puttygen, delete to the Recycle Bin.

**Tunnels**
- Hosts with `LocalForward` / `RemoteForward` / `DynamicForward`, plus saved ad-hoc tunnels.
- Start/stop background `ssh -N` with live status and the ssh error when one fails.

**Servers** (read-only checks over your normal key login)
- **Dashboard**: one click checks every host — CPU, memory, fullest disk, uptime, failed services,
  pending updates — sorted worst first.
- Per host: **System** details, **Software** by type with end-of-life warnings, **Updates** (install
  from a terminal where you confirm), **Services** (start/stop/restart with confirmation), **Ports**
  (listening vs reachable from your PC), and **Logs** with highlighting and repeated-error grouping.
- Linux and Windows servers; anything that changes a server opens a visible terminal so you see and
  confirm every step, and sudo passwords are typed there, never into the app.

**Everywhere**
- Ctrl+K quick-connect palette; Ctrl+Alt+S opens it from any app.
- Tray icon with one-click connect to favourites and recent hosts; optional close-to-tray and
  start with Windows (both off by default).
- Light / dark / follow Windows.

Shortcuts: Ctrl+S save · Ctrl+Z/Y undo/redo · Ctrl+N new · Ctrl+D duplicate · Del delete ·
Ctrl+F search · F5 test · Ctrl+Enter connect.

## How it protects your config and keys

- The parser is lossless: comments, ordering, indentation, `=` separators, line endings and BOM are
  kept, and an edit rewrites only the lines it changes (see `tests/`).
- Every save: optional review of the exact line diff → write a temp file → `ssh -G -F temp` must accept
  it → backup to `config.bak-YYYYMMDD-HHmmss` → atomic replace.
- If another program changes the file while you have unsaved edits, the app warns instead of overwriting.
- No passwords or passphrases are stored or passed on command lines. Private keys are only read for
  their header line; `ssh-keygen` does the rest.
- App data (favourites, recents, test results, tunnels, settings) lives in
  `%APPDATA%\SshManager\state.json`, never in the ssh config.

## Build and run

```powershell
dotnet test
dotnet run --project src/SshManager.App
```

Try it on a copy first (`--ssh-dir` points the Keys page somewhere else too):

```powershell
Copy-Item $HOME\.ssh\config $HOME\.ssh\config.try
dotnet run --project src/SshManager.App -- --config $HOME\.ssh\config.try
```

Ubuntu app and its `.deb` (on Linux; the first line also works on Windows):

```bash
dotnet publish src/SshManager.Linux -c Release -r linux-x64 --self-contained -o artifacts/publish-linux
bash build/deb.sh artifacts/publish-linux 1.0.0 artifacts
```

`src/SshManager.Core` and the view models are shared; `src/SshManager.App` has the Windows screens (WPF) and
`src/SshManager.Linux` the Ubuntu ones (Avalonia).

Windows release build (tests, self-contained publish, portable zip, and the setup if
[Inno Setup 6](https://jrsoftware.org/isinfo.php) is installed):

```powershell
pwsh build/release.ps1 -Version 1.0.0
```

Screenshots: `pwsh tools/demo/start-demo.ps1` (`-Theme Light` for the light one) opens the app with made-up hosts, its own
settings (`--state`) and a fake ssh (`--ssh`), all under `C:\Demo`. It never touches your real config or servers.

## Releasing

Push a version tag; GitHub Actions tests, builds the Windows setup, the portable zip and the `.deb`, and publishes the release:

```powershell
git tag v1.0.1
git push origin v1.0.1
```

The icon is drawn by `tools/make-icon.ps1` (regenerates `src/SshManager.App/Assets/app.ico`).

## License

[MIT](LICENSE). The Ubuntu app includes icons from Microsoft's
[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) (MIT, see `src/SshManager.Linux/Assets/FluentIcons-LICENSE.txt`).

## Not yet

- `Match` blocks are edited in the Raw tab only.
- known_hosts management, ssh-agent, merging `*.sync-conflict-*` copies of the config.
