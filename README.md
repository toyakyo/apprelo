# AppRelo

AppRelo is a Windows desktop tool for relocating a selected application directory to another NTFS volume while keeping the original path available through a junction or directory symbolic link.

> **Before you move something.** Registry updates are optional, reviewed item by item and can be undone; see "Registry paths" below. Use the application's vendor-supported move or reinstall workflow whenever available. AppRelo refuses Windows, ProgramData, user profile, Windows component and Store (WindowsApps) directories.

## What it does

The window has four tabs (Installed programs, Move, History and recovery, Updates) in a dark header band that shares the title bar's colour (the coloured title bar needs Windows 11; Windows 10 keeps its normal title bar). The Updates tab shows a red dot when a newer release exists. Lists adapt their column widths to the window width, and a cell that is cut off shows its full text in a tooltip.

**Drive bar** (above the tabs): one card per local drive with a capacity bar and free/total size, refreshed every two seconds; red below 10% free, amber below 20%, green otherwise. Window size/position, the movable-only filter, the program list's sort order and the update-check option are remembered in `%ProgramData%\AppRelo\settings.json`.

**Installed programs** (`已安裝程式` tab, opens first)

- Lists programs from the registry's uninstall keys (64-bit, 32-bit and current user; read only) with icon, status, estimated size, publisher, version and install folder. Search, large-icon view and a "movable only" filter. The toolbar has icon buttons (with tooltips) for refreshing the list, moving the selected program and **repairing icons**: programs whose icon is missing or only a generic Windows one (for example MSI programs that point at `msiexec.exe`) are searched again in their folder, one folder deeper, App Paths and the uninstaller.
- Double-click a program (or select it and press `搬移這個程式…`), choose the parent folder on the other drive, and the `搬移` tab is filled in. The move still starts only from `開始搬移`, with every check below.
- Install paths whose final folder is, or ends in, a version (`2025.3.3`, `IntelliJ IDEA 2025.3.3`, `CUDA\v12.0`) are flagged. When the parent folder holds only that publisher's programs (never a standard `Program Files`, never another program's folder), AppRelo proposes moving the parent instead, so later versions created next to it also land on the new drive; other programs that would move along and folders not in the installed list are shown first. You can still move just the one folder. Updates may create a new sibling version folder on the original volume; AppRelo only links the folder moved. Moving a stable product parent may cover future versions, but confirm it contains no other programs or shared components.
- Programs without a recorded install folder, with a missing folder, in protected locations or already moved by AppRelo are shown but cannot be picked. When the folder is guessed from the uninstaller's location, or other programs share or contain it, AppRelo says so before you continue.
- Because AppRelo runs elevated, "current user" means the account that approved the elevation prompt.

**Move**

1. Runs elevated only, one instance at a time.
2. Validates the source and destination: the destination must not exist yet, must be on a different local fixed NTFS volume (compared by volume identity; subst drives are refused), and neither path may lie in a protected area (including any `WindowsApps` or `WpSystem` folder) or pass through an existing link.
3. Scans the source without following links. Junctions and symbolic links inside it are recreated as links; cloud placeholders (files or folders), app execution aliases, volume mount points and other unknown reparse points stop the move.
4. Checks free space and lists programs that hold files in the folder open (Restart Manager, every file). AppRelo never terminates processes; if Windows cannot perform the check, it says so and asks.
5. Copies in the background with progress and cancellation. Files keep their content, attributes, alternate data streams, creation and last-write times; folders keep attributes and times; explicit permissions are copied, and the new top folder receives the source's full effective permissions. Long paths are supported. If some permissions cannot be copied, AppRelo lists them and asks; the default is to cancel.
6. Rescans the source and verifies the copy against it, so files written during the copy are caught: same paths, kinds, file sizes, modification times, read-only/hidden/system attributes and link targets, including empty folders. A SHA-256 comparison of every file is on by default (untick it only for speed).
7. Renames the source to `<name>.apprelo-backup-<timestamp>`, creates the link at the original path and checks that it points at the copy. The link names the volume (`\\?\Volume{GUID}\…`), not a drive letter, so it keeps working if drive letters are reassigned (it still cannot work while the disk is offline).
8. If copying or verification fails or is cancelled, the partial copy is deleted and the source is left untouched. If the link cannot be created, the source is renamed back.

**History and recovery** (`紀錄與還原` tab)

- Every move and rollback is journaled in `%ProgramData%\AppRelo\operations.json` before work starts, with its current phase. Records written by 0.1 to `%LOCALAPPDATA%\AppRelo\operations.jsonl` are imported once.
- **Rollback** either renames the retained backup back (fast; changes made after the move are lost) or copies the current contents of the new location back and verifies them (keeps changes; works after the backup was deleted).
- **Delete backup** once the application has been confirmed to work. Refused when the link is not healthy. Right after a move AppRelo asks you to try the program and then whether to delete the backup immediately (default: no, keep it).
- **Delete new-location copy** after a rollback.
- **Resolve interrupted** operations after a crash or power loss: AppRelo works out whether the switch happened and either cleans up the partial copy, puts the original back, or marks the move as completed. When the state is ambiguous it changes nothing and shows what it found.
- **Upgrade link** turns a link made by an older version (drive-letter based) into a volume link. Only the link is replaced.
- Each record starts with the program's name (kept from the Installed programs tab; older records use the matching installed program or the folder name).
- **Update registry…** / **Restore registry** for the selected move (see "Registry paths").
- **Check for new version folders**: after a version-named folder was moved, an updater may create the next version beside it on the original drive. At start-up AppRelo notes in the log which completed moves have such folders left (real folders of the same product name, not links); the button lists them and can open one in Explorer or prepare its move on the Move tab. Nothing is moved automatically.
- **Check link**, open either folder in Explorer.

Deletions only ever remove links as links and never follow them. A log of each day's actions is written to `%ProgramData%\AppRelo\logs`.

## Updates

The **Updates** tab asks GitHub (one anonymous request to the public releases API of this project) for the newest published release and shows its notes. "Check for updates when the program starts" is on by default and runs at most once a day in the background; failures are silent. AppRelo never downloads or installs anything by itself: the button only opens the release page.

## Registry paths

Some programs store their absolute install path in the registry. After a move AppRelo offers (and the history tab's **Update registry…** button repeats) a search of `HKLM\SOFTWARE` (including WOW6432Node), the service list and `HKCU\Software` for values that name the original folder. The search only reads. You then review every value and tick the ones to change:

- Only string, expandable-string and multi-string values are changed, and their type is kept. Binary and numeric values are never touched (binary values that contain the path are only counted).
- It is never a broad text replacement: only the whole path is replaced, at path boundaries (so `C:\Program Files\App` does not match `App2` or `App Suite`). `%ProgramFiles%`-style, 8.3 short, forward-slash and `\??\` spellings are recognised.
- Uninstall information, App Paths, startup entries and file associations are ticked by default; services and other settings are not. Windows Installer data is never scanned.
- Before anything is written the old content is saved as a `.reg` file (`%ProgramData%\AppRelo\registry\<id>-before.reg`, double-click to import) and in a JSON record. A value changed since the scan is skipped; if a write fails the values already written are put back. **Restore registry** (and the question after a rollback) puts back only values that still hold the new text.

`HKCU` is the hive of the account AppRelo runs as; the review window names it, and warns when the account signed in at the desktop is a different one (that account's own `HKCU` settings are not searched or updated).

Since the original path stays as a link, most programs keep working without this step; it is for settings that should point straight at the new location.

## Program Files folders on other drives

Under every drive except the Windows drive, the drive strip has a **Create "Program Files" folders** button. It creates `Program Files` and `Program Files (x86)` at the root of that drive (existing folders and files are never touched), giving you a conventional place to move programs to, for example `D:\Program Files\SomeApp`. The button asks for confirmation first.

When you move a program from the **Installed programs** tab that sits directly in `C:\Program Files` or `C:\Program Files (x86)`, and exactly one other drive has a folder of the same name, AppRelo fills in the destination for you (`D:\Program Files\SomeApp`). Programs installed elsewhere, several matching drives, or an already existing destination are left for you to choose; the picker then starts in that drive's `Program Files`.

## Language

The interface is available in Traditional Chinese, English and Japanese. Pick **Auto / 繁體中文 / English / 日本語** with the language box at the top right; the choice is saved in `settings.json` and applies after a restart, which AppRelo offers to do for you right away (Auto follows the Windows display language: Chinese, Japanese, otherwise English). Source strings are written in Chinese and wrapped in `Loc.T` / `Loc.F`; the translations live in `src/Core/Strings.En.cs` and `src/Core/Strings.Ja.cs`. A unit test fails if a string has no English or Japanese entry or a Chinese string is left outside `Loc`.

## Build

Requires Windows and the .NET 10 SDK. Running AppRelo needs the .NET 10 Desktop Runtime (x64).

```powershell
dotnet build .\AppRelo.csproj -c Release
dotnet run --project .\AppRelo.csproj
```

The version is written in one place, `<Version>` in `AppRelo.csproj`; bump it with every functional change and add a matching entry to `CHANGELOG.md` (a unit test checks that they agree).

## Publish

Framework-dependent single file (small, needs the .NET 10 Desktop Runtime x64 on the target PC):

```powershell
dotnet publish .\AppRelo.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Self-contained single file (no runtime to install, larger download):

```powershell
dotnet publish .\AppRelo.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Both write `AppRelo.exe` to `bin\Release\net10.0-windows\win-x64\publish\`. Trimming and Native AOT are not supported for Windows Forms, so the self-contained file carries the whole runtime.

## Tests

```powershell
dotnet test .\tests\AppRelo.Tests\AppRelo.Tests.csproj
```

The xUnit tests cover the protected-path policy, link/tree scanning, verification, safe deletion, the interrupted-operation recovery plans, registry path matching and update/restore (in a scratch `HKCU\Software\AppRelo.Tests` key that is deleted afterwards), icon-source selection, update-check parsing and localisation. They create and delete temporary folders and junctions below the test output folder (or `<drive>:\apprelo-tests` when the repository is inside a user profile); they never touch `%ProgramData%\AppRelo`. To run the app (or a screenshot harness) without administrator rights, set the environment variable `APPRELO_DATA_DIR` to another folder; the journal, settings, logs and registry backups then live there.

## Manual recovery

If AppRelo itself cannot be used: close the application, remove the link at the original path (`rmdir "<path>"` removes only the link; never delete it recursively), rename the `.apprelo-backup-...` directory back to the original name, and delete the copy at the new location only after confirming the restored application works.

## Roadmap

Shipped versions are listed in [CHANGELOG.md](CHANGELOG.md); the current release is in `AppRelo.csproj`.

- **Done:** update check (GitHub releases, opens the release page); icon repair; registry path update with review, `.reg` backup and restore; guarded folder mover with copy verification and junction/symlink; operation history, rollback, interrupted-operation recovery, cancellation and progress; ACL/time/attribute preservation, locked-file detection, protected-path policy and SHA-256 verification; installed-programs list; drive capacity strip; volume-based links; Traditional Chinese, English and Japanese interface; one-click `Program Files` folders and automatic destination mapping.
- **Next:** installer/uninstaller integration is not planned yet; suggestions welcome.
- **1.0 — release readiness:** supported-app policy, signed installer, accessibility, and Windows version matrix.

## Design references

- [Microsoft: CreateSymbolicLink](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createsymboliclinka)
- [Microsoft: Hard links and junctions](https://learn.microsoft.com/en-us/windows/win32/fileio/hard-links)
- [Microsoft: Create symbolic links privilege](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/create-symbolic-links)
- [Microsoft: Restart Manager](https://learn.microsoft.com/en-us/windows/win32/rstmgr/restart-manager-portal)

## License

Licensed under the [GNU General Public License v3.0](LICENSE) (GPL-3.0). Copyright 2026 Toya Kyo (Go-OnSoft)

Versions up to and including 0.16.1 were released under the Apache License 2.0.
