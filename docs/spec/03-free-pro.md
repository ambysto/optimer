# 03 — Free and Pro

Model: like WinRAR. Free is fully usable forever; Pro removes the reminder and adds advanced features.

## Feature split

| Feature | Free | Pro |
|---|---|---|
| Monitor (popover + dashboard, 5-minute live charts) | ✓ | ✓ |
| Health ratings | ✓ | ✓ |
| Graceful Quit | ✓ | ✓ |
| Measure | ✓ | ✓ |
| Safe auto-clean | ✓ | ✓ |
| Approval table | ✓ | ✓ |
| On-screen report | ✓ | ✓ |
| No purchase reminder | | ✓ |
| Background alerts | | ✓ |
| Export report (Markdown, JSON) | | ✓ |
| Persisted history + trend charts | | ✓ (later release) |
| Custom cleanup rules | | ✓ (later release) |

## Purchase reminder (Free only)

*(2026-10-11)* The reminder and the "Buy Pro" buttons appear only while a purchase page exists; at launch there is none (early users get Pro keys for free), so Free shows no reminder until a sales page is added (`EntitlementStore.purchaseURL`).

- A **non-blocking** banner: "Ambysto Optimer is free to use. Buy Pro to remove this reminder and unlock alerts and report export." with **Buy Pro** and **Not now**.
- At most **once per app launch**.
- **Never** shown while a cleanup is running; if due during a cleanup, show it after the report is dismissed.
- Dismissed with one click; it never blocks any feature.

## Background alerts (Pro)

| Alert | Fires when | Default |
|---|---|---|
| Memory pressure | pressure is critical continuously for ≥ 30 s | on |
| Low disk | free space < threshold | 10 GB |
| Heavy app | any app group's memory > threshold | 8 GB |

- Each alert kind has a **30-minute cooldown**.
- Delivered as an OS notification. If notifications are not allowed, show a badge on the menu-bar icon instead.
- Alerts never trigger a cleanup or a quit. They only inform.
- **Windows note:** notifications use the Start Menu shortcut's `System.AppUserModel.ID = "Ambysto.Optimer"` (via `SetCurrentProcessExplicitAppUserModelID` and `ToastNotificationManager.CreateToastNotifier("Ambysto.Optimer")`, with no `ToastActivatorCLSID` registered) and fall back to a badge on the system-tray icon when notifications are disabled or unavailable.

## Entitlement (v1)

- Stored locally as `free` or `pro`.
- Development override: launch argument `--pro`; a Settings toggle in debug builds only.
- **Buy Pro** and the reminder are hidden while there is no purchase page (`purchaseURL` is nil: launch is on gifted keys). Payment, license keys and pricing are a separate release.
- **Windows note:** verified offline via `Ambysto.Kit.License` (`0.3.0`, `Ambysto.Kit.Licensing.LicenseVerifier`, product id `"optimer"`), with the key pasted in About (`Registered to <name>`) alongside a manual, bounded `Check for Updates` (`https://optimer.ambysto.com/windows/latest.json`). `--pro` is compiled in `#if DEBUG` builds only (`Release` binaries omit `--pro`). "Open at login" in Settings writes only the `"Ambysto Optimer"` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (`LoginItem.cs`).
