# SSH Manager

A Windows desktop app (.NET 8, WPF, Fluent UI) for managing `~/.ssh/config` hosts, keys and
tunnels without hand-editing files.

## Features

**Hosts**
- Card list grouped by a `# group: Name` comment, with ★ favourites, recent hosts, a status dot from
  the last test, search, and a right-click menu.
- New-host dialog, inline validation (duplicate alias, port range, missing key file, unknown ProxyJump).
- Settings form for common options, a **Raw** tab with syntax highlighting, and an **Effective (ssh -G)** tab.
- Hosts inside `Include`d files are listed with a file badge and saved back to their own file.
- **Connect** opens Windows Terminal; **Test** does a non-interactive login (`BatchMode=yes`).
- Undo/redo for every edit, Undo on delete, per-host "discard changes".
- **Import from PuTTY**: saved sessions (read-only from the registry) become hosts in a `PuTTY` group.

**Keys**
- Every private key in `.ssh` with type, size, fingerprint, comment, passphrase, and which hosts use it.
- Flags missing `.pub` files, unused keys, keys other users can read, and hosts pointing at missing keys.
- Generate ed25519 / RSA-4096 (passphrases are typed in a terminal, never seen by the app), rebuild
  `.pub`, copy public key, install on a server (idempotent `authorized_keys` append), fix permissions,
  convert `.ppk` via puttygen, delete to the Recycle Bin.

**Tunnels**
- Hosts with `LocalForward` / `RemoteForward` / `DynamicForward`, plus saved ad-hoc tunnels.
- Start/stop background `ssh -N` with live status and the ssh error when one fails.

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

Single-file exe:

```powershell
dotnet publish src/SshManager.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Not yet

- `Match` blocks are edited in the Raw tab only.
- known_hosts management, ssh-agent, merging `*.sync-conflict-*` copies of the config.
