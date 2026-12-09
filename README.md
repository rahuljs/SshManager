# SSH Manager

A Windows desktop app (.NET 8, WPF) for managing `~/.ssh/config` hosts without hand-editing the file.

## Phase 1 (this version)

- Host list grouped by a `# group: Name` comment above each `Host`, with search.
- Create, edit, duplicate and delete hosts. The common options (HostName, User, Port, IdentityFile,
  IdentitiesOnly, ProxyJump, ForwardAgent, ServerAliveInterval, LocalForward) have form fields;
  everything else is edited in the **Raw** tab.
- **Effective (ssh -G)** tab shows what ssh will really use, including unsaved edits.
- **Connect** opens the host in Windows Terminal; **Test connection** does a non-interactive
  login (`BatchMode=yes`) and reports success or the ssh error.

## How it protects your config

- The parser is lossless: comments, ordering, indentation, `=` separators, line endings and
  BOM are kept, and an edit rewrites only the lines it changes (see `tests/`).
- Every save: write a temp file → `ssh -G -F temp` must accept it → backup to
  `config.bak-YYYYMMDD-HHmmss` → atomic replace.
- If another program changes the file while you have unsaved edits, the app warns instead
  of overwriting.
- No passwords or passphrases are stored; key files are only checked for their header line.

## Build and run

```powershell
dotnet test
dotnet run --project src/SshManager.App
```

Try it on a copy first:

```powershell
Copy-Item $HOME\.ssh\config $HOME\.ssh\config.try
dotnet run --project src/SshManager.App -- --config $HOME\.ssh\config.try
```

Single-file exe:

```powershell
dotnet publish src/SshManager.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Not yet

- Hosts inside `Include`d files are not listed (the Include line itself is preserved).
- `Match` blocks are read-only in the form; edit them in the Raw tab.
- Phase 2+: key management, known_hosts, sync-conflict merge, ssh-agent, PuTTY import.
