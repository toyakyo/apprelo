# AppRelo

AppRelo is a Windows desktop project for relocating selected application directories to another NTFS volume while keeping the original path available through a junction or directory symbolic link.

> **Early prototype.** The initial release contains a deliberately narrow folder migration flow. Registry editing, automatic installed-app discovery, recovery UI, ACL/alternate-stream preservation, and installer integrations are not implemented. Use the application's vendor-supported move or reinstall workflow whenever available. Never use this prototype on Windows, ProgramData, user profile, service, Store/MSIX, anti-cheat, or security product directories.

## Current behavior

1. Requires an elevated administrator process.
2. Select one existing source directory and a new destination on an available NTFS volume.
3. Copies the tree, compares relative file names and lengths, renames the original to a timestamped backup, then creates a junction (default) or directory symlink at the original path.
4. Writes a JSON Lines operation record under `%LOCALAPPDATA%\AppRelo\operations.jsonl` and retains the original backup.

The prototype does not modify the registry. Blind path replacement across registry hives can break uninstallers, services, COM registrations, and shared components. A future registry feature should require a reviewed allowlist of exact key/value names, export affected keys before writing, validate data types, and offer rollback.

## Build

Requires Windows and the .NET 8 SDK with the Windows Desktop workload/reference packs.

```powershell
dotnet build .\AppRelo.csproj -c Release
dotnet run --project .\AppRelo.csproj
```

## Recovery

The timestamped original directory is retained beside the source. To revert, close the app, remove the junction itself (do not recursively delete its target), rename the `.apprelo-backup-...` directory back to the original path, and remove the copied destination only after confirming the restored app works. This manual recovery path will be replaced by an audited rollback UI before a stable release.

## Planned milestones

- **0.1 — guarded folder mover:** source/destination validation, copy verification, junction/symlink, retained source backup and operation log. Current prototype.
- **0.2 — recovery:** operation history, link target verification, safe rollback, cancellation and interrupted-copy cleanup.
- **0.3 — preservation:** ACLs, timestamps, alternate data streams, reparse point handling, long paths, locked-file detection, and stronger integrity verification.
- **0.4 — registry workflow:** explicit reviewed registry value selection, type-aware path update, `.reg` backup, transactional journal and rollback; never broad text replacement.
- **1.0 — release readiness:** supported-app policy, signed installer, localization, accessibility, and Windows version matrix.

## Design references

- [Microsoft: CreateSymbolicLink](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createsymboliclinka)
- [Microsoft: Hard links and junctions](https://learn.microsoft.com/en-us/windows/win32/fileio/hard-links)
- [Microsoft: Create symbolic links privilege](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/create-symbolic-links)
