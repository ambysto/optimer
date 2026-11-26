using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Automation;
using Ambysto.Optimer.Core.Cleanup;
using Ambysto.Optimer.UiTests.Support;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class ScaffoldUiTests
{
    private static readonly TimeSpan WinTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ElemTimeout = TimeSpan.FromSeconds(15);

    [TestMethod]
    [TestCategory("Console")]
    public void HeadlessSnapshotAndSuiteGlanceWriteValidJsonAndExitZero()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"optimer-ui-snap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var snapPath = Path.Combine(tempRoot, "snapshot.json");
        var suiteDir = Path.Combine(tempRoot, "suite");

        try
        {
            using var session = AppSession.Start("--snapshot-json", snapPath, "--suite-folder", suiteDir);
            Assert.IsTrue(session.Process.WaitForExit(20_000), "Headless snapshot did not exit within 20s.");
            Assert.AreEqual(0, session.Process.ExitCode);

            Assert.IsTrue(File.Exists(snapPath), "Expected snapshot.json to be written.");
            var glancePath = Path.Combine(suiteDir, "optimer.glance.json");
            Assert.IsTrue(File.Exists(glancePath), "Expected optimer.glance.json to be written.");

            using var doc = JsonDocument.Parse(File.ReadAllText(glancePath));
            Assert.AreEqual("optimer", doc.RootElement.GetProperty("appId").GetString());
            Assert.IsTrue(doc.RootElement.GetProperty("metrics").GetArrayLength() >= 2);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    [TestCategory("Console")]
    public void DashboardAndPopoverShowLiveMetricsHealthChipsAndNavigateBetweenViews()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"optimer-ui-dash-{Guid.NewGuid():N}");
        var seedDir = Path.Combine(tempRoot, "Profile");
        var suiteDir = Path.Combine(tempRoot, "Suite");
        Directory.CreateDirectory(seedDir);
        Directory.CreateDirectory(suiteDir);

        try
        {
            using var session = AppSession.Start("--open", "dashboard", "--test-seed", seedDir, "--suite-folder", suiteDir);
            var mainWin = session.MainWindow(WinTimeout);

            var chipMem = AppSession.Find(mainWin, "HealthChipMemory", ElemTimeout);
            var chipCpu = AppSession.Find(mainWin, "HealthChipCpu", ElemTimeout);
            var chipDisk = AppSession.Find(mainWin, "HealthChipDisk", ElemTimeout);
            var chipAct = AppSession.Find(mainWin, "HealthChipActivity", ElemTimeout);

            Assert.IsTrue(chipMem.Current.Name.StartsWith("Memory:", StringComparison.Ordinal));
            Assert.IsTrue(chipCpu.Current.Name.StartsWith("CPU:", StringComparison.Ordinal));
            Assert.IsTrue(chipDisk.Current.Name.StartsWith("Disk:", StringComparison.Ordinal));
            Assert.IsTrue(chipAct.Current.Name.StartsWith("Activity:", StringComparison.Ordinal));

            var memVal = AppSession.Find(mainWin, "MemoryCardValue", ElemTimeout);
            Assert.IsTrue(memVal.Current.Name.Contains('%', StringComparison.Ordinal));

            var topMemRows = AppSession.FindAll(mainWin, "TopMemoryRow");
            Assert.IsTrue(topMemRows.Length > 0, "Expected TopMemoryList to contain at least one grouped process row.");

            // Open Tray Popover from sidebar
            var togglePopoverBtn = AppSession.Find(mainWin, "TogglePopoverButton", ElemTimeout);
            AppSession.Click(togglePopoverBtn);

            var popoverWin = session.PopoverWindow(WinTimeout);
            var popMem = AppSession.Find(popoverWin, "PopoverMemoryValue", ElemTimeout);
            Assert.IsTrue(popMem.Current.Name.Contains('%', StringComparison.Ordinal));

            // Click Cleanup... inside Popover -> navigates MainWindow to CleanupView
            var popCleanupBtn = AppSession.Find(popoverWin, "PopoverCleanupButton", ElemTimeout);
            AppSession.Click(popCleanupBtn);

            var cleanupTitle = AppSession.Find(mainWin, "CleanupTitleText", ElemTimeout);
            Assert.IsFalse(cleanupTitle.Current.IsOffscreen);

            // Verify optimer.glance.json was also written on live ticks
            Assert.IsTrue(File.Exists(Path.Combine(suiteDir, "optimer.glance.json")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    [TestCategory("Console")]
    public void CleanupThreeStepFlowMeasuresSelectsCleansResetsDeleteModeAndLeanHandOffWorks()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"optimer-ui-clean-{Guid.NewGuid():N}");
        var seedProfile = Path.Combine(tempRoot, "Profile");
        var seedLocal = Path.Combine(seedProfile, "AppData", "Local");
        var cacacheDir = Path.Combine(seedLocal, "npm-cache", "_cacache");
        var docsDir = Path.Combine(seedProfile, "Documents");
        var nmDir = Path.Combine(seedProfile, "work", "demo-app", "node_modules", "pkg");

        Directory.CreateDirectory(cacacheDir);
        Directory.CreateDirectory(docsDir);
        Directory.CreateDirectory(nmDir);

        File.WriteAllBytes(Path.Combine(cacacheDir, "cached.bin"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(docsDir, "large-doc.pdf"), new byte[8192]);
        File.WriteAllBytes(Path.Combine(nmDir, "index.js"), new byte[2048]);

        try
        {
            using var session = AppSession.Start("--open", "cleanup", "--test-seed", seedProfile);
            var mainWin = session.MainWindow(WinTimeout);

            // 1. Verify LeanHandOffButton falls back to landing page when Lean is not installed
            var leanBtn = AppSession.Find(mainWin, "LeanHandOffButton", ElemTimeout);
            Assert.IsTrue(leanBtn.Current.Name.Contains("lean.ambysto.com", StringComparison.OrdinalIgnoreCase));
            AppSession.Click(leanBtn);

            var leanStatus = AppSession.Find(mainWin, "LeanHandOffStatusText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => leanStatus.Current.Name.Contains("https://lean.ambysto.com/", StringComparison.OrdinalIgnoreCase), ElemTimeout),
                $"Expected LeanHandOffStatusText to contain landing URL, got '{leanStatus.Current.Name}'.");

            // 2. Install fake plain AmbystoLean.exe under %LOCALAPPDATA%\Programs\Ambysto Lean\AmbystoLean.exe and re-measure
            var leanExe = Path.Combine(seedLocal, "Programs", "Ambysto Lean", "AmbystoLean.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(leanExe)!);
            File.WriteAllBytes(leanExe, [0x4D, 0x5A, 0x90, 0x00]);

            var measureBtn = AppSession.Find(mainWin, "MeasureNowButton", ElemTimeout);
            AppSession.Click(measureBtn);

            Assert.IsTrue(
                AppSession.WaitUntil(() => AppSession.Find(mainWin, "LeanHandOffButton", ElemTimeout).Current.Name.Contains("Open in Ambysto Lean", StringComparison.Ordinal), ElemTimeout),
                "Expected LeanHandOffButton to switch to 'Open in Ambysto Lean'.");

            AppSession.Click(AppSession.Find(mainWin, "LeanHandOffButton", ElemTimeout));
            Assert.IsTrue(
                AppSession.WaitUntil(() => AppSession.Find(mainWin, "LeanHandOffStatusText", ElemTimeout).Current.Name.Contains("AmbystoLean.exe", StringComparison.OrdinalIgnoreCase), ElemTimeout),
                "Expected LeanHandOffStatusText to report launched AmbystoLean.exe.");

            // 3. Verify Regenerable cache is pre-selected after Measure, while Personal items require explicit Scan
            var regenChecks = AppSession.FindAll(mainWin, "RegenerableCandidateCheckBox");
            Assert.AreEqual(1, regenChecks.Length);
            Assert.AreEqual(ToggleState.On, AppSession.GetToggleState(regenChecks[0]));

            Assert.AreEqual(0, AppSession.FindAll(mainWin, "PersonalCandidateCheckBox").Length, "Expected PersonalCandidateCheckBox to be empty before clicking ScanPersonalButton.");

            var scanPersonalBtn = AppSession.Find(mainWin, "ScanPersonalButton", ElemTimeout);
            AppSession.Click(scanPersonalBtn);

            Assert.IsTrue(
                AppSession.WaitUntil(() => AppSession.FindAll(mainWin, "PersonalCandidateCheckBox").Length == 1, ElemTimeout),
                "Expected ScanPersonalButton to populate PersonalCandidateCheckBox.");
            var personalChecks = AppSession.FindAll(mainWin, "PersonalCandidateCheckBox");
            Assert.AreEqual(ToggleState.Off, AppSession.GetToggleState(personalChecks[0]));

            // 4. Select PermanentDeleteModeRadio, Review & Clean, Confirm, and verify DeleteMode resets to RecycleBin
            var permRadio = AppSession.Find(mainWin, "PermanentDeleteModeRadio", ElemTimeout);
            var recycleRadio = AppSession.Find(mainWin, "RecycleBinModeRadio", ElemTimeout);
            AppSession.Click(permRadio);
            Assert.IsTrue(AppSession.IsSelected(permRadio));

            var reviewBtn = AppSession.Find(mainWin, "ReviewCleanButton", ElemTimeout);
            AppSession.Click(reviewBtn);

            var confirmBtn = AppSession.Find(mainWin, "ConfirmCleanButton", ElemTimeout);
            AppSession.Click(confirmBtn);

            var reportSummary = AppSession.Find(mainWin, "CleanupReportSummaryText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => reportSummary.Current.Name.Contains("Succeeded: 1", StringComparison.Ordinal), ElemTimeout),
                $"Expected CleanupReportSummaryText to show 'Succeeded: 1', got '{reportSummary.Current.Name}'.");

            // Regenerable cache was permanently deleted; unselected node_modules remains untouched
            Assert.IsFalse(Directory.Exists(cacacheDir));
            Assert.IsTrue(File.Exists(Path.Combine(nmDir, "index.js")));

            // DeleteMode radio automatically reset to RecycleBin
            Assert.IsTrue(AppSession.IsSelected(recycleRadio), "Expected RecycleBinModeRadio to reset to checked after clean.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    [TestCategory("ProDebug")]
    public void DebugProAndUpdateQaUnlockFloatingMonitorTrayModesReportExportAndUpdateCheck()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"optimer-ui-pro-{Guid.NewGuid():N}");
        var seedProfile = Path.Combine(tempRoot, "Profile");
        var seedLocal = Path.Combine(seedProfile, "AppData", "Local");
        var uvCacheDir = Path.Combine(seedLocal, "uv", "cache");
        Directory.CreateDirectory(uvCacheDir);
        File.WriteAllBytes(Path.Combine(uvCacheDir, "pkg.whl"), new byte[4096]);

        try
        {
            using var session = AppSession.Start(
                "--pro",
                "--floating",
                "--update-qa",
                "available:1.2.0",
                "--open",
                "cleanup",
                "--test-seed",
                seedProfile);

            // 1. Verify Floating Monitor opened and can expand/collapse and cycle theme/look
            var floatWin = session.FloatingWindow(WinTimeout);
            var expandBtn = AppSession.Find(floatWin, "FloatingExpandCollapseButton", ElemTimeout);
            Assert.IsTrue(expandBtn.Current.Name.Contains("Expand", StringComparison.OrdinalIgnoreCase));

            AppSession.Click(expandBtn);
            var themeBtn = AppSession.Find(floatWin, "FloatingThemeButton", ElemTimeout);
            AppSession.Click(themeBtn);
            Assert.IsTrue(
                AppSession.WaitUntil(() => themeBtn.Current.Name.Contains("Light", StringComparison.OrdinalIgnoreCase), ElemTimeout),
                "Expected FloatingThemeButton to cycle to Light.");

            var lookBtn = AppSession.Find(floatWin, "FloatingLookButton", ElemTimeout);
            AppSession.Click(lookBtn);
            Assert.IsTrue(
                AppSession.WaitUntil(() => lookBtn.Current.Name.Contains("Solid", StringComparison.OrdinalIgnoreCase), ElemTimeout),
                "Expected FloatingLookButton to cycle from Glass to Solid.");

            // 2. Clean in MainWindow and export Pro report
            var mainWin = session.MainWindow(WinTimeout);
            var permRadio = AppSession.Find(mainWin, "PermanentDeleteModeRadio", ElemTimeout);
            AppSession.Click(permRadio);
            AppSession.Click(AppSession.Find(mainWin, "ReviewCleanButton", ElemTimeout));
            AppSession.Click(AppSession.Find(mainWin, "ConfirmCleanButton", ElemTimeout));

            var exportBtn = AppSession.Find(mainWin, "ExportReportButton", ElemTimeout);
            AppSession.Click(exportBtn);

            var reportsDir = Path.Combine(seedLocal, "Ambysto", "Optimer", "reports");
            // The report export is a Pro feature of the private module. A build without it (the public one) says so and
            // writes nothing, even for a verified key; a build with it writes both files.
            var hasModule = File.Exists(Path.Combine(Path.GetDirectoryName(AppSession.AppPath())!, "Ambysto.Optimer.Pro.dll"));
            AppSession.AssertModuleMatchesTree(hasModule);
            if (hasModule)
            {
                Assert.IsTrue(
                    AppSession.WaitUntil(() => File.Exists(Path.Combine(reportsDir, "cleanup-report.json")) && File.Exists(Path.Combine(reportsDir, "cleanup-report.txt")), ElemTimeout),
                    "Expected Pro ExportReportButton to write cleanup-report.json and cleanup-report.txt.");
            }
            else
            {
                var exportStatus = AppSession.Find(mainWin, "ExportReportStatusText", ElemTimeout);
                Assert.IsTrue(
                    AppSession.WaitUntil(() => exportStatus.Current.Name.Contains("not part of this build", StringComparison.Ordinal), ElemTimeout),
                    "Expected the report export to say it is not part of this build.");
                Assert.IsFalse(File.Exists(Path.Combine(reportsDir, "cleanup-report.json")), "The public build must not write a report.");
            }

            // 3. Navigate to Settings & About, verify Pro Edition, cycle Tray Mode, and run Update Check
            AppSession.Click(AppSession.Find(mainWin, "SettingsNavButton", ElemTimeout));
            var trayBtn = AppSession.Find(mainWin, "TrayModeCycleButton", ElemTimeout);
            AppSession.Click(trayBtn);
            Assert.IsTrue(
                AppSession.WaitUntil(() => trayBtn.Current.Name.Contains("IconAndBar", StringComparison.Ordinal), ElemTimeout),
                "Expected TrayModeCycleButton to cycle to IconAndBar.");

            // The background-alerts switch is a Pro feature of the private module: enabled with it, locked without it.
            var alertsToggle = AppSession.Find(mainWin, "BackgroundAlertsToggle", ElemTimeout);
            Assert.AreEqual(hasModule, alertsToggle.Current.IsEnabled, hasModule
                ? "Expected BackgroundAlertsToggle to be enabled in a Pro build with the module."
                : "Expected BackgroundAlertsToggle to stay locked without the Pro module, even for a verified key.");

            AppSession.Click(AppSession.Find(mainWin, "AboutNavButton", ElemTimeout));
            var editionText = AppSession.Find(mainWin, "EditionStatusText", ElemTimeout);
            Assert.AreEqual("Pro Edition", editionText.Current.Name);

            var checkUpdatesBtn = AppSession.Find(mainWin, "CheckForUpdatesButton", ElemTimeout);
            AppSession.Click(checkUpdatesBtn);

            var updateStatus = AppSession.Find(mainWin, "UpdateStatusText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => updateStatus.Current.Name.Contains("1.2.0", StringComparison.Ordinal), ElemTimeout),
                $"Expected UpdateStatusText to report 1.2.0, got '{updateStatus.Current.Name}'.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
