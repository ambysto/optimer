# 01 — Monitor

Platform-neutral behaviour for Ambysto Optimer. Lines starting with **macOS note** / **Windows note** name the OS mechanism; everything else must hold on every platform.

## Sampling

- Sample every **2 s** while any monitor surface (popover or dashboard) is visible, or while Pro alerts are enabled.
- Otherwise sample every **10 s** (keeps the menu-bar icon and alerts honest at near-zero cost).
- The first sample is taken immediately at launch; the first numbers must be on screen within **1 s**.
- Rates (CPU %, disk bytes/s) need two samples. Until the second sample, show rates as "—", never 0.
- A process is identified by **(pid, start time)**, not pid alone, so a reused pid never inherits another process's counters.

## Per-process metrics

| Metric | Definition | Unit shown |
|---|---|---|
| Memory | Physical footprint — the memory the OS attributes to the process, including compressed pages. This is the number the OS's own monitor shows. | MB / GB |
| CPU | Δ(user + system CPU time) ÷ Δ(wall time) × 100. Per-core scale: one fully busy core = 100 %, so a process can exceed 100 %. | % |
| Disk | Δ(bytes read) and Δ(bytes written) ÷ Δ(wall time). | KB/s, MB/s |

- **macOS note:** footprint = `ri_phys_footprint` from `proc_pid_rusage`; CPU time from the same call is in mach ticks and must be converted with the mach timebase (125/3 on Apple Silicon).
- **Windows note:** footprint ≈ *Private Working Set* (Task Manager "Memory" column); CPU from `GetProcessTimes`; disk from `GetProcessIoCounters` (includes non-disk I/O — label it "I/O").

Processes the current user cannot read (system / other users) are **not** shown individually. Show only their count: "N system processes hidden".

## Grouping processes into apps

Users think in apps, not processes. Group with these rules, first match wins:

1. If the executable lives inside an application bundle, the group is the **outermost** bundle in its path (helpers nested inside frameworks or other bundles belong to the outer app).
2. Otherwise, the group is the base name of the process's first command-line argument (handles tools whose binary file is a version number).
3. Otherwise, the process name.

A group's metrics are the sums of its members. A group is a **GUI app** when rule 1 matched.

- **macOS note:** bundle = path component ending in `.app`. Helpers are often started by `launchd` (parent pid 1), so parent-pid grouping is wrong.
- **Windows note:** group readable processes (`Ambysto.Kit.Processes`) by rolling child processes up to their highest readable ancestor in the same application directory (`Program Files\<App>`, `Program Files (x86)\<App>`, `%LOCALAPPDATA%\Programs\<App>`, `%LOCALAPPDATA%\<Vendor>\<App>`, or `Windows\SystemApps\<Pkg>`), then grouping processes that share that application directory (or executable path). Display name comes from the group root executable's `FileVersionInfo.FileDescription` / `ProductName`, falling back to rule 2's first command-line argument base name or rule 3's process name. A group is a **GUI app** when at least one member owns a visible, unowned, non-tool top-level window (`EnumWindows`), excluding `explorer.exe`, Windows system hosts (`%SystemRoot%\System32`, `%SystemRoot%\SystemApps`), and Optimer itself.

## System metrics

| Metric | Source idea |
|---|---|
| Memory used / total | Physical memory in use (app + wired + compressed) vs installed. |
| Memory pressure | OS pressure signal mapped to **normal = green, warning = yellow, critical = red**. |
| Swap used | Bytes of swap in use. |
| CPU load | System-wide busy % across all cores (0–100 %). |
| Thermal state | nominal / fair / serious / critical. |
| GPU utilization | Whole-device utilization %. Missing → show "—". Never per app. |
| Free disk | Free bytes on the data volume — the same number `df` reports. |

- **macOS note:** pressure from `kern.memorystatus_vm_pressure_level` (1 / 2 / 4); GPU from the IOKit accelerator's `PerformanceStatistics → Device Utilization %`.
- **Windows note:** pressure is `critical` when OS `LowMemoryResourceNotification` is signaled, or physical memory used (`(TotalPhys - AvailPhys) / TotalPhys`) ≥ 90 %, or commit ratio (`CommitTotal / CommitLimit`) ≥ 90 %; `warning` when physical memory used ≥ 80 % or commit ratio ≥ 80 % (when not critical); `normal` otherwise. Swap used is the sum of `TotalInUse * PageSize` across pagefiles from `EnumPageFilesW` (`0 B` when no pagefile bytes are in use). Thermal state comes from PDH `\Thermal Zone Information(*)\Temperature` (`< 343.15 K (70 °C)` → `nominal`, `70–80 °C` → `fair`, `80–90 °C` → `serious`, `≥ 90 °C` → `critical`); when Windows exposes no thermal zone (`0` instances), show `"—"` in the readout and keep the Health card's Thermal chip at `Great` (`nominal`). GPU utilization is the sum of PDH `\GPU Engine(*)\Utilization Percentage` clamped to `0–100 %` (`"—"` when unavailable); disk read/write rates come from PDH `\PhysicalDisk(_Total)\Disk Read/Write Bytes/sec` (falling back to the sum of readable process I/O rates in non-interactive sessions); free disk comes from `GetDiskFreeSpaceExW` on the profile volume.

## Warnings

- Any single process with footprint **> 8 GB** is flagged, showing its **parent process** name, because a runaway child (e.g. a search or build) is usually the cause.
- The menu-bar item is monochrome while pressure is normal and tints orange / red when pressure is elevated / critical.

## Menu-bar item

User setting **Menu bar shows** (default: icon, memory bar and %):

| Mode | Shows |
|---|---|
| Icon only | the gauge icon |
| Icon and memory bar | gauge + a small vertical bar filled to memory used ÷ installed |
| Icon, memory bar and % | as above + the percent used (reserve the width of "100%" so the item never jitters) |

- The bar and % refresh every **2 s** from a cheap whole-machine memory read (no process walk), independent of the full sampling interval, so the item stays live at near-zero cost.
- The glance read runs **whenever the app runs** (it is published to the suite, see "Suite participation", and a number published as fresh must be fresh). Only the redraw is gated: with "Icon only" and no floating bar the label and the bar are not redrawn from it, only on the full sample.
- Accessibility label: "Ambysto Optimer, memory N percent used".
- **Windows note:** the tray icon cannot show text; render the bar (and %) into the tray icon image, and put the percent in the tooltip.

## Health ratings

Four chips, each **Great / Good / Fair / Poor**:

| Rating | Great | Good | Fair | Poor |
|---|---|---|---|---|
| Memory headroom | pressure normal and swap < 1 GB | pressure normal, swap ≥ 1 GB | pressure warning | pressure critical |
| CPU headroom | load < 40 % | < 70 % | < 90 % | ≥ 90 % |
| Disk space | free ≥ 50 GB | ≥ 20 GB | ≥ 10 GB | < 10 GB |
| Thermal | nominal | fair | serious | critical |

## Actions on an app

- The only action is **Quit**: a graceful quit request, identical to the user choosing Quit in the app's menu. The app may ask to save documents or refuse.
- Always behind a confirmation dialog naming the app and its memory.
- Only offered for GUI apps. Other groups show: "Quit it from the app or terminal that started it."
- Never: force quit, kill signals, kill-by-port, kill-by-name.
- **Windows note:** re-check each target process's `ProcessIdentity` (`(ProcessId, StartTimeTicks)`) and `ExecutablePath` via `Ambysto.Kit.Processes.ProcessReader` immediately before posting `WM_CLOSE` (`PostMessageW(hwnd, WM_CLOSE, 0, 0)`) to its visible top-level windows. Never call `TerminateProcess`, `Process.Kill`, `EndTask`, or `WM_QUIT`, and never offer Quit for `explorer.exe` (whose `WM_CLOSE` opens the Windows Shut Down dialog), Windows system hosts (`%SystemRoot%\System32`, `%SystemRoot%\SystemApps`), or Optimer itself.

## Dashboard layout

Layout idea from speed-test pages (big numbers, quality chips, live charts). The look is Ambysto's own: violet primary `#6B5CE8`, axolotl-coral secondary `#ED708F`, rounded numerals. Never use another company's brand colors, logos or names:

1. **Hero row** — four large light-weight numbers with small unit labels: Memory used / total, CPU load, Free disk, Swap.
2. **Health card** — the four rating chips.
3. **Live charts** — last 5 minutes: memory (used, compressed — stacked area), CPU load (line), disk read / write (two lines). Thin lines, soft area fill, sparse gridlines, hover readout.
4. **Top apps** — tabs Memory / CPU / Disk; each row: icon, name, horizontal bar scaled to the top value, value; Quit on hover.

History in the dashboard is **in memory only** (5 minutes). Persisted history is a Pro feature for a later release.
- **Windows note:** Windows already includes `MemCompression` inside `TotalPhys - AvailPhys` and does not expose a separate compressed-memory byte counter to a standard user, so the 5-minute Memory chart shows a single area series (`Memory used = TotalPhys - AvailPhys`).

## Floating monitor

An always-on-top panel, toggled from the popover, Settings or the global shortcut **⌃⌥M** (⌥⌘M is the system's "Minimize All", so it is avoided). It reopens at launch if it was open at quit.

- **Mini bar** (~312×36, capsule, always dark): pressure dot · memory bar + % · CPU load · free disk · expand chevron. Fed by the cheap 2 s system glance; collapsed it adds no process sampling.
- **Table** (~340×500): header (pressure, collapse / appearance / close) · Memory / CPU / Disk tiles (clicking one picks the chart metric) · 5-minute chart of that metric · top 5 apps with Quit on hover · health chips · Dashboard and Clean up buttons. Expanded counts as a visible surface (2 s full sampling).
- **Window rules:** floats over every Space and full-screen apps; never takes focus; draggable by its background; visible in screenshots and screen sharing.
- **Placement:** first launch 16 pt from the top-right of the main screen. The top-left is saved on move and reused only if it is still on a screen (visible frame inset by 40 pt). Expanding keeps the top-left, except within 60 pt of the right / bottom edge, where it grows away from that edge; the result is kept on screen.
- **Appearance:** theme System / Light / Dark (Free). Look (Pro): Glass (blur + tint), Solid, Fade 60 % / Fade 35 % (opacity while the pointer is elsewhere, opaque on hover). Free always uses Glass.
- **Lifetime:** hiding removes the panel's content, which ends any sampling it caused.
- **Windows note:** a topmost, non-activating tool window (`WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) without a taskbar button; drag via a custom title region; global shortcut `Ctrl+Alt+M` via `RegisterHotKey` (`MOD_CONTROL | MOD_ALT | MOD_NOREPEAT`).

## Dock badges (Pro, off by default)

A small label over the Dock icon of each running app whose memory (or CPU) is at or above a threshold (defaults: 500 MB, 10 %). Labels at four times the threshold use the warning colour.

- An app may change only its own Dock tile, so this is a **transparent, click-through overlay** just above the Dock's window level. It never receives mouse events.
- Tile positions come from the Dock's accessibility tree (items with subrole *application dock item*: title, URL, position, size). Accessibility coordinates have a top-left origin and are converted to screen coordinates. Items match app groups by bundle path.
- Badges hide while the Dock is hidden (auto-hide, full-screen apps, lock screen — detected when most tiles are off-screen) and while the pointer is over the Dock (magnification would misalign them).
- **Permission:** Accessibility is requested only when the user turns the feature on, with a plain explanation (only Dock icon positions are read). Without it, the setting shows a disabled state and a "Grant Access…" button.
- **Windows note:** taskbar buttons can't be overlaid per app (`ITaskbarList3::SetOverlayIcon` is for our own button), and walking `Shell_TrayWnd` via UI Automation across COM costs ~121 ms per poll; per-app overlay badges are macOS-only in v1.

## Suite participation

Optimer is one of the Ambysto apps that share a merged menu bar readout (suite contract: the Kit's `docs/spec/suite-bar.md`; record format, freshness and host election are defined there, not here).

- **What it publishes**, every 2 s from the glance, in this order (labels are fixed English text; nothing carries an app or process name):

  | Metric id | Label | Value | Unit | Level |
  |---|---|---|---|---|
  | `mem` | Memory | memory used ÷ installed × 100, rounded (the same number as the menu bar percent); omitted when the installed size is unknown | % | from memory pressure |
  | `cpu` | CPU | system busy percent, rounded, clamped to 0-100; omitted until two CPU readings exist | % | ok |
  | `disk` | Free disk | free bytes ÷ 10⁹, one decimal | GB | ok |

  The record's level follows memory pressure: normal → ok, warning → notice, critical → alert. The glance has its own CPU reading, separate from the full sample's, so neither shortens the other's interval.
- **Written about every 2 s even when Optimer is alone** (the suite layer writes when a value changed or a heartbeat is due, so the file does not change every tick).
- **Own menu bar item:** shown as before when Optimer is alone; hidden while the readout is active unless the user turned on "Show my own menu bar icon" (Settings, section Suite). If the user removes the item from the menu bar, it stays out until that setting is turned on. Without the item, the dashboard header offers Settings and Quit, and opening the app again brings the dashboard forward.
- **Floating bar and shortcut:** while the readout is active Optimer's own floating bar is hidden (the user's choice to show it is kept) and its own shortcut is released; the suite's floating bar and shortcut replace them. When the readout turns inactive both come back by themselves.
- **Open** (from the suite popover) brings the dashboard forward.
- **QA:** `--suite-folder <path>` points the participant at a temporary folder (inside the system temporary folder only, never the real suite folder) and keeps the "own icon" setting in a separate QA defaults domain.
- **macOS note:** the Kit's participant object does all of this; the shortcut is released at the moment the readout turns active, before the suite registers its own.
- **Windows note:** the same record is written to the shared suite folder described in the suite contract; the tray icon follows the same own-icon rule.

## Intents (macOS)

Optimer exposes three intents to Shortcuts and Spotlight (contract: the Kit's `docs/spec/intents.md`: kinds, naming, answers, privacy, lifetime). Windows: none.

| Intent | Kind | What it does |
|---|---|---|
| Memory in use (Ambysto Optimer) | Read | Answers "Memory in use: N%" and returns N, the same rounded number as the menu bar. Opens no window. |
| What uses the most memory (Ambysto Optimer) | Read | Answers "Most memory: A 3.91 GB, B 1.02 GB, C 763 MB" (the dashboard's binary units) and returns the names, from the three apps with the largest footprint, in the dashboard's order (fewer than three: what exists). Uses the app's latest sample when it is no older than 2 s, otherwise takes a fresh one. The names stay on this Mac and never reach the suite folders. |
| Clean regenerable caches (Ambysto Optimer) | Opens the app | Brings the Cleanup window forward and does nothing else: no measurement, no selection, no deletion. The user measures and approves there. |

- A Cleanup window already on screen (visible or minimised) is only brought forward. Otherwise it opens at the first step, with no earlier measurement, selection or report, unless a measurement, scan or cleanup is running, which is never reset.
- When the intent launches the app, the request waits until the app can open windows. A reopen that follows within 1 s of a request opens nothing of its own.
- **macOS note:** the router is an in-process object (no URL scheme, no notification). Intents run only in a build signed with a team id.
