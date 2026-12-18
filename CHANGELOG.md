# Changelog

## 0.3.0 — 2026-12-18

- 視窗位置與大小、是否最大化、「只顯示可搬移的」、已安裝程式清單的排序欄位與方向、清單檢視方式，關閉後再開會還原（存於 `%ProgramData%\AppRelo\settings.json`；位置在所有螢幕之外時改回置中）。
- 新增程式圖示（藍底白色 C，橘色箭頭指向另一顆磁碟），套用在執行檔、視窗與工作列；`tools\make-icon.ps1` 可重新產生 `assets\AppRelo.ico`。
- 頁籤上方新增磁碟容量列：每個本機磁碟一張卡片（硬碟圖示、容量條、剩餘／總容量），每 2 秒更新。剩餘低於 10% 為紅色、低於 20% 為琥珀色，其餘綠色；搬移後空間回升就會恢復綠色。

## 0.2.1 — 2026-12-17

- 已安裝程式清單可點擊欄位標題排序；預估大小採數值排序，標題顯示排序方向。

## 0.2.0 — 2026-12-17

- Warns when an install path appears to end in a version-specific directory, since future updates may create a new folder on the original volume; checks the app list and manual move confirmation.
- Installed programs tab (first tab): reads the registry's uninstall keys (read only) and lists programs with icons, status, size, publisher, version and install folder; search, large-icon view and a movable-only filter. Picking a program fills in the source and asks for the destination; protected, missing, already-moved and location-less programs cannot be picked, and shared or guessed folders are flagged.
- History tab with rollback (from backup or from the new location), backup deletion, new-location cleanup, link check and interrupted-operation recovery.
- Journal moved to `%ProgramData%\AppRelo\operations.json` with per-phase status; 0.1 records are imported once. Daily log files in `%ProgramData%\AppRelo\logs`.
- Background copy with progress bar and cancellation; partial copies are removed on failure or cancel.
- Copies keep attributes, alternate data streams, creation/last-write times and permissions; empty folders and internal junctions/symlinks are preserved without following them; long paths supported.
- Verification covers folders and link targets; optional SHA-256 content check.
- Protected-path policy: Windows, ProgramData, user profiles, Program Files roots and Windows components, WindowsApps, `$` folders and other system folders; refuses already-linked sources and same-volume moves.
- Detects programs holding the folder's files open before moving or restoring.
- Junctions are created natively instead of through `cmd /c mklink`, which broke on paths with spaces.
- Single instance, version shown in the title, per-monitor DPI.
- The new folder and the rollback's temporary folder are created exclusively (creation fails if the path already exists), and their NTFS identity is journaled. Automatic cleanup, interrupted-operation recovery and "delete new-location copy" only delete a folder whose identity still matches, so a folder created by another program at the same path is never removed.

## 0.1.0

- Initial guarded folder mover.
