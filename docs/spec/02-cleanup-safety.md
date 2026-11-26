# 02 — Cleanup and safety

Derived from the `byfa-optimize-mac` playbook: **measure first, auto-clean only what regenerates, ask before anything personal, never kill processes.**

## Flow

1. **Measure** — free space on the data volume; sizes of the catalog targets; the largest top-level folders in the home folder.
2. **Safe auto-clean list** — regenerable targets with their sizes, pre-selected.
3. **Approval table** — personal items, **never** pre-selected. The user ticks each row.
4. **Choose delete mode** — *Move to Trash* (default) or *Delete permanently*.
5. **Run** — one item at a time, cancellable between items. The click on Clean creates a single-use approval bound to the ids shown, in their order; a run without it, with other ids, or with a used one (even after a cancel) is refused and touches nothing.
6. **Report** — free space before → after, deleted (with sizes), skipped (with reasons).

Scans that touch user document folders (home-wide search, Downloads) run **only after the user clicks Scan**.

- **Windows note (Ambysto Lean hand-off):** When Measure or Scan surfaces disk usage that belongs to **Ambysto Lean** — the largest top-level folders in `%USERPROFILE%` in Step 1 (`AppData`, `Downloads`, `.nuget`, `.cargo`, `.rustup`, `.cache`, `Documents`, …), WSL/Docker virtual-disk relocation, general duplicate files, or app uninstalling and leftover app data — Optimer offers a hand-off action (`LeanHandOff`): if **Ambysto Lean** is installed (verified at `%LOCALAPPDATA%\Programs\Ambysto Lean\AmbystoLean.exe` or via the `Ambysto Lean` entry under `HKCU`/`HKLM` `Software\Microsoft\Windows\CurrentVersion\Uninstall` as a plain rooted local file and not a reparse point), clicking launches `AmbystoLean.exe`; if not installed, clicking opens `https://lean.ambysto.com/` in the user's default browser.

## Target catalog

Each target has: an id, a path pattern relative to the home folder, a kind (`regenerable` or `personal`), and a description.

### Regenerable (auto-clean)

| id | macOS path | Windows equivalent |
|---|---|---|
| npm-cache | `~/.npm/_cacache`, `~/.npm/_npx` | `%LOCALAPPDATA%\npm-cache\_cacache`, `\_npx` |
| bun-cache | `~/.bun/install/cache` | `%USERPROFILE%\.bun\install\cache` |
| yarn-cache | `~/Library/Caches/Yarn` | `%LOCALAPPDATA%\Yarn\Cache` |
| uv-cache | `~/.cache/uv` | `%LOCALAPPDATA%\uv\cache` |
| pip-cache | `~/Library/Caches/pip` | `%LOCALAPPDATA%\pip\Cache` |
| xcode-derived-data | `~/Library/Developer/Xcode/DerivedData` | — |
| swiftpm-cache | `~/Library/Caches/org.swift.swiftpm` | — |
| simulators-unavailable | action: delete unavailable simulators via the developer tools. **Never pre-selected** and only runs in *Delete permanently* mode (it cannot go to the Trash). | — |

### Kept — never offered

Browser-automation caches (`ms-playwright`, `puppeteer`): re-downloading them is slow and breaks test runs.

### Personal (approval table)

- `node_modules` folders under home (max depth 6, skipping `Library` and hidden folders). Each row shows the project's last activity: the last git HEAD movement (reflog file time) if it is a git repo, else the folder's modification time. Read files rather than run `git`, which on a fresh Mac pops the developer-tools installer. Projects active in the last 30 days are labelled **active**.
- Docker / Colima VM data. **Blocked** (shown, not selectable) while the VM is running. Warn: deleting loses all images and volumes.
- Installer images (`.dmg` on macOS, `.msi`/`.exe` installers on Windows) in Downloads that are **byte-identical** duplicates. Group by size, then compare every byte; same size alone is never enough. The newest copy is always kept.
- **Windows note:** `node_modules` scans `%USERPROFILE%` (max depth 6, skipping `AppData` and hidden folders; `.git\logs\HEAD` mtime read directly from disk without spawning `git.exe`). Docker Desktop WSL VM data is `%LOCALAPPDATA%\Docker\wsl`, marked **Blocked** while any Docker or WSL process (`com.docker.backend.exe`, `Docker Desktop.exe`, `wsl.exe`, `wslservice.exe`, `vmmem`, `vmmemWSL`) is running or `InUseChecker` reports it in use (and re-checked immediately before deletion). Duplicate `.msi`/`.exe` installers in `Downloads` skip reparse points, online-only cloud placeholders (never hydrating them), and hard links sharing a `FileIdentity` (`(VolumeSerial, FileId)`).

## Never touch

Refused at selection **and** at delete time, including everything beneath:

- Agent transcripts: `~/.claude/projects`
- SSH and GPG keys: `~/.ssh`, `~/.gnupg`
- Photos: `~/Pictures`, any photo library
- Main browser profiles: Safari, Chrome, Arc, Firefox, Brave, Edge
- Keychains / credential stores
- Device backups and Time Machine data

## Safety gate (runs immediately before every delete)

An item may be deleted only if **all** hold:

1. Its real path (after resolving symlinks) is inside an allowed root — a catalog target or an item the scanner produced.
2. The item itself is **not** a symlink (never follow a link to delete what it points at).
3. Its real path is not inside any never-touch root.
4. It is inside the home folder, is not the home folder itself, and is at least 2 path components below it. The one exception is a hidden tool folder directly in home (e.g. `~/.colima`) that is itself the allowlisted item.
5. No never-touch root lies **beneath** it (deleting a parent of protected data is refused too).
6. It is **not in use**: no readable process has its executable, its working directory, or any command-line argument inside the item. Relative arguments are resolved against that process's working directory. If in use → skip, and record the blocking process names and ids.

Order per item: **re-measure** the size first (numbers from the scan are never reused), then the safety gate and in-use check, then delete — so the checks run immediately before the delete. The delete uses the exact real path the gate approved.

A duplicate installer is skipped if the copy that was going to be kept no longer exists. A read error while comparing bytes means "not identical".

- **Windows note:** Every item — whether moved to the Recycle Bin or deleted permanently — must pass `Ambysto.Kit.Safety.SafetyGate.Check` (with `OptimerAllowedRootRule` and `SafetyContext` protecting `%LOCALAPPDATA%\Ambysto\Optimer`) and `Ambysto.Kit.Safety.InUseChecker.Check` immediately before deletion. `DiskMeasurer` emits one `CleanupCandidate` per existing target path so every candidate has a 1-to-1 `TargetPath` and `FileStamp` (`(VolumeSerial, FileId, LastWriteTimeUtc, Length)`). For duplicate installers, `Cleaner` re-reads the kept copy's `FileStamp` via `FileFacts.Read` immediately before deleting the duplicate.

## Delete modes

- **Move to Trash** (default): recoverable. The report says "Space is freed when you empty the Trash."
- **Delete permanently**: allowed **only** for `regenerable` items. If permanent delete is requested for a personal item, it is moved to the Trash instead and the report notes the downgrade.
- **Windows note:** *Move to Recycle Bin* uses one `IFileOperation` per item (`ShellRecycler`), aborting any `PreDeleteItem` without `TSF_DELETE_RECYCLE_IF_POSSIBLE`, and post-verifies the reported `$R` item via `Ambysto.Kit.Safety.FileFacts.Read(recycledPath)` (`VolumeSerial` and `FileId` matching `ApprovedItem.Stamp.Identity`, plus `Stamp.Value.Length == ApprovedItem.LogicalBytes` for a file or non-reparse directory measurement matching `ApprovedItem.LogicalBytes` and `ApprovedItem.FileCount` for a directory); a missing or mismatched `$R` item records `lost` (`LostInRecycleBin`) and stops the cleanup session immediately. *Delete permanently* is allowed only for the 5 Windows `regenerable` caches (`npm-cache`, `bun-cache`, `yarn-cache`, `uv-cache`, `pip-cache`) and walks the approved canonical cache tree bottom-up in `Cleaner.cs` using Win32 `DeleteFileW` and `RemoveDirectoryW` without ever entering any reparse point (`FILE_ATTRIBUTE_REPARSE_POINT`). The delete mode resets to *Move to Recycle Bin* after every run and whenever the Cleanup window closes.

## Report

- Free space before and after (data volume, same source as `df`).
- Deleted: id/path, size, mode.
- Skipped: id/path, reason (in use by …, refused by safety gate, missing, error).
- Approval table items left unticked are not listed.
- Export as Markdown and JSON is a Pro feature.

## Permissions

Some folders require **Full Disk Access** (macOS) / elevated reads (Windows). When access is denied:
- count unreadable entries and show them ("N folders could not be read");
- show a banner with a button that opens the OS permission settings;
- never claim a folder was scanned when it was not.

**Never:** run with administrator privileges, `sudo`, privileged helpers, memory "purge", or any process killing.
