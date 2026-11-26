using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.Optimer.Core.Cleanup;
using Ambysto.Optimer.Core.Licensing;
using Ambysto.Optimer.Core.Monitor;
using Ambysto.Optimer.Core.Units;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace Ambysto.Optimer.App;

public sealed partial class MainWindow : Window
{
    private readonly OptimerRuntime _runtime;
    private readonly AppQuitter _quitter;
    private readonly HashSet<string> _selectedCandidateIds = new(StringComparer.Ordinal);
    private AppGroupRow? _pendingQuitGroup;
    private bool _suppressToggleEvents;
    private bool _cleanupBusy;

    internal MainWindow(OptimerRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _quitter = new AppQuitter(_runtime.WindowEnum, Environment.ProcessId);
        InitializeComponent();
        Title = "Ambysto Optimer";
        RecycleBinModeRadio.IsChecked = true;

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AmbystoOptimer.ico");
        if (File.Exists(icon))
        {
            try
            {
                AppWindow.SetIcon(icon);
                AboutLogoImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(icon));
            }
            catch (Exception)
            {
            }
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(1100, Math.Max(920, area.Width - 60));
        int height = Math.Min(760, Math.Max(620, area.Height - 60));
        AppWindow.MoveAndResize(new RectInt32(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2,
            width,
            height));

        UpdateDashboard(_runtime.LatestSnapshot);
        UpdateSettingsUi();

        _runtime.SnapshotUpdated += UpdateDashboard;
        _runtime.EntitlementChanged += UpdateSettingsUi;
        Closed += (_, _) =>
        {
            _runtime.SnapshotUpdated -= UpdateDashboard;
            _runtime.EntitlementChanged -= UpdateSettingsUi;
            _runtime.Store.OnWindowClosed();
            ResetDeleteModeRadio();
        };
    }

    public bool IsDashboardVisible => DashboardView.Visibility == Visibility.Visible;

    public void NavigateTo(string section)
    {
        string target = (section ?? "dashboard").Trim().ToLowerInvariant();
        DashboardView.Visibility = target == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        CleanupView.Visibility = target == "cleanup" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = target == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutView.Visibility = target == "about" ? Visibility.Visible : Visibility.Collapsed;

        if (target == "cleanup" && _runtime.Store.LatestMeasure is null)
        {
            RunMeasureOnly();
        }
    }

    private void OnDashboardNavClick(object sender, RoutedEventArgs e) => NavigateTo("dashboard");
    private void OnCleanupNavClick(object sender, RoutedEventArgs e) => NavigateTo("cleanup");
    private void OnSettingsNavClick(object sender, RoutedEventArgs e) => NavigateTo("settings");
    private void OnAboutNavClick(object sender, RoutedEventArgs e) => NavigateTo("about");
    private void OnTogglePopoverClick(object sender, RoutedEventArgs e) => _runtime.TogglePopover();
    private void OnToggleFloatingClick(object sender, RoutedEventArgs e) => _runtime.ToggleFloatingMonitor();
    private void OnRefreshMonitorClick(object sender, RoutedEventArgs e) => _runtime.SampleNow();

    private async void OnOpenWebsiteClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenWebPageAsync(new Uri("https://optimer.ambysto.com/"));
    }

    private async void OnStarOnGitHubClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenWebPageAsync(new Uri("https://github.com/ambysto/optimer"));
    }

    private async void OnBuyCoffeeClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenWebPageAsync(new Uri("https://buymeacoffee.com/ambysto"));
    }

    private void UpdateDashboard(MonitorSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        TrayTooltipPreviewText.Text = _runtime.Tray.CurrentTooltip;
        AutomationProperties.SetName(TrayTooltipPreviewText, _runtime.Tray.CurrentTooltip);

        SetTextAndName(HealthChipMemory, $"Memory: {snapshot.Health.MemoryHeadroom}");
        SetTextAndName(HealthChipCpu, $"CPU: {snapshot.Health.CpuHeadroom}");
        SetTextAndName(HealthChipDisk, $"Disk: {snapshot.Health.DiskSpace}");
        SetTextAndName(HealthChipActivity, $"Activity: {snapshot.Health.Thermal}");

        double memPct = snapshot.System.MemoryTotalBytes > 0
            ? 100.0 * snapshot.System.MemoryUsedBytes / snapshot.System.MemoryTotalBytes
            : 0.0;
        long availMem = Math.Max(0L, snapshot.System.MemoryTotalBytes - snapshot.System.MemoryUsedBytes);
        string memVal = string.Create(
            CultureInfo.InvariantCulture,
            $"{memPct:F1}% ({ByteFormatter.FormatBytes(snapshot.System.MemoryUsedBytes)} / {ByteFormatter.FormatBytes(snapshot.System.MemoryTotalBytes)})");
        string memDet = string.Create(
            CultureInfo.InvariantCulture,
            $"Available: {ByteFormatter.FormatBytes(availMem)} · Swap: {ByteFormatter.FormatBytes(snapshot.System.SwapUsedBytes)} · Pressure: {snapshot.System.MemoryPressure}");
        SetTextAndName(MemoryCardValue, memVal);
        SetTextAndName(MemoryCardDetail, memDet);

        string cpuVal = string.Create(CultureInfo.InvariantCulture, $"{snapshot.System.CpuLoadPercent ?? 0.0:F1}%");
        string cpuDet = string.Create(
            CultureInfo.InvariantCulture,
            $"GPU: {(snapshot.System.GpuUtilizationPercent is double gpu ? $"{gpu:F1}%" : "—")} · {Environment.ProcessorCount} logical cores");
        SetTextAndName(CpuCardValue, cpuVal);
        SetTextAndName(CpuCardDetail, cpuDet);

        double diskUsedPct = snapshot.System.TotalDiskBytes > 0
            ? 100.0 * (snapshot.System.TotalDiskBytes - snapshot.System.FreeDiskBytes) / snapshot.System.TotalDiskBytes
            : 0.0;
        string diskVal = $"{ByteFormatter.FormatBytes(snapshot.System.FreeDiskBytes)} free";
        string diskDet = string.Create(
            CultureInfo.InvariantCulture,
            $"Total {ByteFormatter.FormatBytes(snapshot.System.TotalDiskBytes)} ({diskUsedPct:F1}% used) · R {ByteFormatter.FormatRate(snapshot.System.DiskReadBytesPerSecond)} · W {ByteFormatter.FormatRate(snapshot.System.DiskWriteBytesPerSecond)}");
        SetTextAndName(DiskCardValue, diskVal);
        SetTextAndName(DiskCardDetail, diskDet);

        string actVal = $"R {ByteFormatter.FormatRate(snapshot.System.DiskReadBytesPerSecond)} · W {ByteFormatter.FormatRate(snapshot.System.DiskWriteBytesPerSecond)}";
        string actDet = snapshot.System.HasThermalSensor && snapshot.System.ThermalCelsius is double c
            ? string.Create(CultureInfo.InvariantCulture, $"Thermal: {snapshot.System.ThermalState} ({c:F1} °C)")
            : $"Thermal: {snapshot.System.ThermalState} (nominal)";
        SetTextAndName(ActivityCardValue, actVal);
        SetTextAndName(ActivityCardDetail, actDet);

        TopMemoryList.Children.Clear();
        int memCount = Math.Min(8, snapshot.AppGroupsByMemory.Count);
        for (int i = 0; i < memCount; i++)
        {
            var group = snapshot.AppGroupsByMemory[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string text = $"{group.DisplayName} ({group.Members.Count}) · {ByteFormatter.FormatBytes(group.TotalMemoryBytes)}";
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            };
            AutomationProperties.SetAutomationId(label, "TopMemoryRow");
            AutomationProperties.SetName(label, text);
            row.Children.Add(label);

            var quitBtn = new Button
            {
                Content = "Quit",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                IsEnabled = group.CanQuit,
            };
            AutomationProperties.SetAutomationId(quitBtn, "QuitProcessButton");
            AutomationProperties.SetName(quitBtn, $"Quit {group.DisplayName}");
            var captured = group;
            quitBtn.Click += (_, _) =>
            {
                _pendingQuitGroup = captured;
                string confirmMsg = $"Quit {captured.DisplayName} ({ByteFormatter.FormatBytes(captured.TotalMemoryBytes)})?";
                SetTextAndName(QuitConfirmationText, confirmMsg);
                QuitConfirmationPanel.Visibility = Visibility.Visible;
            };
            Grid.SetColumn(quitBtn, 1);
            row.Children.Add(quitBtn);

            TopMemoryList.Children.Add(row);
        }

        TopCpuList.Children.Clear();
        int cpuCount = Math.Min(8, snapshot.AppGroupsByCpu.Count);
        for (int i = 0; i < cpuCount; i++)
        {
            var group = snapshot.AppGroupsByCpu[i];
            string text = string.Create(CultureInfo.InvariantCulture, $"{group.DisplayName} ({group.Members.Count}) · {group.TotalCpuPercent ?? 0.0:F1}%");
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            };
            AutomationProperties.SetAutomationId(label, "TopCpuRow");
            AutomationProperties.SetName(label, text);
            TopCpuList.Children.Add(label);
        }
    }

    private void OnConfirmQuitClick(object sender, RoutedEventArgs e)
    {
        QuitConfirmationPanel.Visibility = Visibility.Collapsed;
        if (_pendingQuitGroup is { } target)
        {
            _pendingQuitGroup = null;
            var res = _quitter.RequestGracefulQuit(target);
            SetTextAndName(DashboardStatusText, res.Message);
        }
    }

    private void OnCancelQuitClick(object sender, RoutedEventArgs e)
    {
        _pendingQuitGroup = null;
        QuitConfirmationPanel.Visibility = Visibility.Collapsed;
    }

    // ---- CLEANUP VIEW ----

    private void OnMeasureNowClick(object sender, RoutedEventArgs e) => RunMeasureOnly();

    private void OnScanPersonalClick(object sender, RoutedEventArgs e) => RunScanOnly();

    private async void RunMeasureOnly()
    {
        if (_cleanupBusy)
        {
            return;
        }

        _cleanupBusy = true;
        CleanConfirmationPanel.Visibility = Visibility.Collapsed;
        MeasureNowButton.IsEnabled = false;
        ScanPersonalButton.IsEnabled = false;
        SetTextAndName(CleanupDiskSummaryText, "Measuring system volume and regenerable caches…");
        try
        {
            await Task.Run(() => _runtime.Store.RunMeasure());
            RefreshCleanupUiFromStore();
        }
        finally
        {
            MeasureNowButton.IsEnabled = true;
            ScanPersonalButton.IsEnabled = true;
            _cleanupBusy = false;
        }
    }

    private async void RunScanOnly()
    {
        if (_cleanupBusy)
        {
            return;
        }

        _cleanupBusy = true;
        CleanConfirmationPanel.Visibility = Visibility.Collapsed;
        MeasureNowButton.IsEnabled = false;
        ScanPersonalButton.IsEnabled = false;
        SetTextAndName(CleanupDiskSummaryText, "Scanning personal items (node_modules, Docker/WSL, duplicate installers)…");
        try
        {
            await Task.Run(() =>
            {
                if (_runtime.Store.LatestMeasure is null)
                {
                    _runtime.Store.RunMeasure();
                }

                _runtime.Store.RunScan();
            });
            RefreshCleanupUiFromStore();
        }
        finally
        {
            MeasureNowButton.IsEnabled = true;
            ScanPersonalButton.IsEnabled = true;
            _cleanupBusy = false;
        }
    }

    private void RefreshCleanupUiFromStore()
    {
        var measure = _runtime.Store.LatestMeasure;
        if (measure is null)
        {
            return;
        }

        var scan = _runtime.Store.LatestScan;
        string scanPart = scan is not null
            ? $"{scan.NodeModules.Count + scan.DuplicateInstallers.Count + (scan.DockerWsl is not null ? 1 : 0)} personal/approval items scanned"
            : "click 2. Scan Personal Items to inspect node_modules, Docker/WSL & duplicate installers";
        string summary = $"System Volume Free: {ByteFormatter.FormatBytes(measure.FreeDiskBytes)} of {ByteFormatter.FormatBytes(measure.TotalDiskBytes)} · {measure.RegenerableCaches.Count} regenerable caches · {scanPart}";
        SetTextAndName(CleanupDiskSummaryText, summary);

        LargestFoldersList.Children.Clear();
        var handOffResolution = LeanHandOff.Resolve(_runtime.Catalog.LocalAppDataPath);
        string handOffBtnLabel = handOffResolution.Kind == LeanHandOffTargetKind.LaunchInstalledApp
            ? "Open in Ambysto Lean"
            : "Get Ambysto Lean (lean.ambysto.com)";

        foreach (var folder in measure.LargestHomeFolders.Take(6))
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string folderSummary = $"{folder.Name} · {ByteFormatter.FormatBytes(folder.SizeBytes)}";
            var label = new TextBlock
            {
                Text = folderSummary,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            };
            AutomationProperties.SetAutomationId(label, "LargestFolderRow");
            AutomationProperties.SetName(label, folderSummary);
            row.Children.Add(label);

            var leanBtn = new Button
            {
                Content = handOffBtnLabel,
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
            };
            AutomationProperties.SetAutomationId(leanBtn, "LeanHandOffButton");
            AutomationProperties.SetName(leanBtn, $"{handOffBtnLabel} ({folder.Name})");
            var capturedFolder = folder;
            leanBtn.Click += async (_, _) =>
            {
                var res = LeanHandOff.Resolve(_runtime.Catalog.LocalAppDataPath);
                await SystemLauncher.OpenLeanHandOffAsync(res);
                string targetDesc = res.Kind == LeanHandOffTargetKind.LaunchInstalledApp
                    ? $"Launched Ambysto Lean for {capturedFolder.Name}: {res.ExecutablePath}"
                    : $"Opened Ambysto Lean landing page for {capturedFolder.Name}: {res.LandingUri}";
                SetTextAndName(LeanHandOffStatusText, targetDesc);
            };
            Grid.SetColumn(leanBtn, 1);
            row.Children.Add(leanBtn);
            LargestFoldersList.Children.Add(row);
        }

        _selectedCandidateIds.Clear();
        RegenerableCandidatesList.Children.Clear();
        PersonalCandidatesList.Children.Clear();

        foreach (var candidate in _runtime.Store.Session.Candidates)
        {
            if (candidate.PreSelected && !candidate.IsBlocked)
            {
                _selectedCandidateIds.Add(candidate.Id);
            }

            string text = $"{candidate.DisplayName} · {ByteFormatter.FormatBytes(candidate.SizeBytes)}";
            if (!string.IsNullOrWhiteSpace(candidate.BlockedReason))
            {
                text += $" [{candidate.BlockedReason}]";
            }

            var cb = new CheckBox
            {
                Content = text,
                IsChecked = _selectedCandidateIds.Contains(candidate.Id),
                IsEnabled = !candidate.IsBlocked,
                Tag = candidate.Id,
            };
            string checkAutoId = candidate.Tier == CleanupTier.Regenerable
                ? "RegenerableCandidateCheckBox"
                : "PersonalCandidateCheckBox";
            AutomationProperties.SetAutomationId(cb, checkAutoId);
            AutomationProperties.SetName(cb, text);
            cb.Checked += OnCandidateCheckChanged;
            cb.Unchecked += OnCandidateCheckChanged;

            if (candidate.Tier == CleanupTier.Regenerable)
            {
                RegenerableCandidatesList.Children.Add(cb);
            }
            else
            {
                PersonalCandidatesList.Children.Add(cb);
            }
        }

        UpdateSelectedBytesSummary();
    }

    private void OnCandidateCheckChanged(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: string id } cb)
        {
            if (cb.IsChecked == true)
            {
                _selectedCandidateIds.Add(id);
            }
            else
            {
                _selectedCandidateIds.Remove(id);
            }

            UpdateSelectedBytesSummary();
        }
    }

    private void UpdateSelectedBytesSummary()
    {
        var selected = _runtime.Store.Session.Candidates
            .Where(c => _selectedCandidateIds.Contains(c.Id) && !c.IsBlocked)
            .ToList();
        long totalBytes = selected.Sum(c => c.SizeBytes);
        string text = $"Selected: {ByteFormatter.FormatBytes(totalBytes)} ({selected.Count} items)";
        SetTextAndName(SelectedCleanupBytesText, text);
    }

    private void OnDeleteModeChanged(object sender, RoutedEventArgs e)
    {
        if (_runtime?.Store?.Session is null || PermanentDeleteModeRadio is null)
        {
            return;
        }

        _runtime.Store.Session.CurrentDeleteMode = PermanentDeleteModeRadio.IsChecked == true
            ? DeleteMode.Permanent
            : DeleteMode.RecycleBin;
    }

    private void OnReviewCleanClick(object sender, RoutedEventArgs e)
    {
        var selected = _runtime.Store.Session.Candidates
            .Where(c => _selectedCandidateIds.Contains(c.Id) && !c.IsBlocked)
            .ToList();
        long totalBytes = selected.Sum(c => c.SizeBytes);
        var mode = PermanentDeleteModeRadio.IsChecked == true ? DeleteMode.Permanent : DeleteMode.RecycleBin;
        string modeDesc = mode == DeleteMode.Permanent ? "Delete permanently (bypasses Recycle Bin)" : "Move to Recycle Bin";
        string confirmMsg = $"Ready to clean {selected.Count} selected item(s) ({ByteFormatter.FormatBytes(totalBytes)}) using mode: {modeDesc}.";
        SetTextAndName(CleanConfirmationText, confirmMsg);
        CleanConfirmationPanel.Visibility = Visibility.Visible;
    }

    private void OnCancelCleanClick(object sender, RoutedEventArgs e)
    {
        CleanConfirmationPanel.Visibility = Visibility.Collapsed;
    }

    private async void OnConfirmCleanClick(object sender, RoutedEventArgs e)
    {
        if (_cleanupBusy)
        {
            return;
        }

        _cleanupBusy = true;
        CleanConfirmationPanel.Visibility = Visibility.Collapsed;
        var mode = PermanentDeleteModeRadio.IsChecked == true ? DeleteMode.Permanent : DeleteMode.RecycleBin;
        var ids = _runtime.Store.Session.Candidates
            .Where(c => _selectedCandidateIds.Contains(c.Id) && !c.IsBlocked)
            .Select(c => c.Id)
            .ToList();

        CleanupRunReport report;
        try
        {
            report = await Task.Run(() => _runtime.Store.ApproveAndClean(ids, mode));
        }
        finally
        {
            _cleanupBusy = false;
        }

        ResetDeleteModeRadio();

        int succeededCount = report.Items.Count(i => i.Outcome is ItemCleanOutcome.DeletedToRecycleBin or ItemCleanOutcome.DeletedPermanently);
        int skippedCount = report.Items.Count(i => i.Outcome is ItemCleanOutcome.SkippedSafetyGateRefused or ItemCleanOutcome.SkippedInUse or ItemCleanOutcome.SkippedKeptCopyMissingOrChanged);
        int failedCount = report.Items.Count(i => i.Outcome is ItemCleanOutcome.LostInRecycleBin);
        long reclaimedBytes = report.Items.Sum(i => i.BytesReclaimed);

        string summary = $"Mode: {mode} · Free Before: {ByteFormatter.FormatBytes(report.FreeBytesBefore)} → Free After: {ByteFormatter.FormatBytes(report.FreeBytesAfter)} · Reclaimed: {ByteFormatter.FormatBytes(reclaimedBytes)} · Succeeded: {succeededCount} · Skipped: {skippedCount} · Failed: {failedCount}";
        SetTextAndName(CleanupReportSummaryText, summary);
        SetTextAndName(ExportReportStatusText, !_runtime.IsPro
            ? "Export Report requires Ambysto Optimer Pro."
            : _runtime.ProFeatures.Available
                ? "Pro Report Export ready."
                : "Report export is not part of this build.");

        CleanupReportItemsList.Children.Clear();
        foreach (var item in report.Items)
        {
            string line = $"{item.TargetPath}: {item.Outcome} ({item.Detail ?? "OK"})";
            var tb = new TextBlock
            {
                Text = line,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(tb, "CleanupReportItemRow");
            AutomationProperties.SetName(tb, line);
            CleanupReportItemsList.Children.Add(tb);
        }

        CleanupReportPanel.Visibility = Visibility.Visible;
    }

    private void ResetDeleteModeRadio()
    {
        if (RecycleBinModeRadio is not null)
        {
            RecycleBinModeRadio.IsChecked = true;
        }
        if (PermanentDeleteModeRadio is not null)
        {
            PermanentDeleteModeRadio.IsChecked = false;
        }
    }

    private void OnExportReportClick(object sender, RoutedEventArgs e)
    {
        if (!_runtime.IsPro)
        {
            SetTextAndName(ExportReportStatusText, "Pro Required: Activate Ambysto Optimer Pro in Settings & License to export JSON and plain-text reports.");
            return;
        }

        if (!_runtime.ProFeatures.Available)
        {
            SetTextAndName(ExportReportStatusText, "Report export is not part of this build.");
            return;
        }

        var report = _runtime.Store.LatestRunReport;
        if (report is null)
        {
            SetTextAndName(ExportReportStatusText, "No cleanup report to export yet.");
            return;
        }

        var exportDir = Path.Combine(_runtime.Catalog.LocalAppDataPath, "Ambysto", "Optimer", "reports");
        Directory.CreateDirectory(exportDir);
        var jsonPath = Path.Combine(exportDir, "cleanup-report.json");
        var txtPath = Path.Combine(exportDir, "cleanup-report.txt");
        File.WriteAllText(jsonPath, _runtime.ProFeatures.FormatReport(report, asJson: true)!, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(txtPath, _runtime.ProFeatures.FormatReport(report, asJson: false)!, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        SetTextAndName(ExportReportStatusText, $"Exported report to {jsonPath} and {txtPath}");
    }

    // ---- SETTINGS, LICENSE & UPDATES VIEW ----

    private void UpdateSettingsUi()
    {
        _suppressToggleEvents = true;
        try
        {
            bool isPro = _runtime.IsPro;
            string edition = isPro ? "Pro Edition" : "Free Edition";
            SetTextAndName(SidebarEditionText, edition);
            SetTextAndName(EditionStatusText, edition);

            BuyProButton.Visibility = _runtime.Entitlements.Current.ShowPurchaseUi
                ? Visibility.Visible
                : Visibility.Collapsed;

            TrayModeCycleButton.IsEnabled = true;
            SetButtonContentAndName(TrayModeCycleButton, _runtime.TrayMode.ToString());

            FloatingMonitorToggle.IsEnabled = true;
            FloatingMonitorToggle.IsChecked = _runtime.FloatingWindow is not null;

            // The alerts need the private module too; a key alone does not unlock them in a build without it.
            BackgroundAlertsToggle.IsEnabled = isPro && _runtime.ProFeatures.Available;
            BackgroundAlertsToggle.IsChecked = _runtime.BackgroundAlertsEnabled;

            LaunchAtLoginToggle.IsEnabled = true;
            LaunchAtLoginToggle.IsChecked = _runtime.LoginItemManager.IsOn;

            SetTextAndName(GlobalHotkeyText, $"Global Floating Monitor Shortcut: {_runtime.HotKey.CurrentGestureDisplay}");
            SetTextAndName(CurrentVersionText, $"Ambysto Optimer v{OptimerRuntime.InstalledAppVersion} (Windows 11 x64)");
        }
        finally
        {
            _suppressToggleEvents = false;
        }
    }

    private void OnActivateLicenseClick(object sender, RoutedEventArgs e)
    {
        var raw = LicenseKeyTextBox.Text ?? string.Empty;
        var result = _runtime.Entitlements.ActivateKey(raw);
        string msg = result.IsPro
            ? (result.RegisteredTo ?? "Pro Edition activated.")
            : (result.StatusMessage ?? "License key could not be verified.");
        SetTextAndName(LicenseStatusText, msg);
        _runtime.NotifyEntitlementChanged();
    }

    private void OnDeactivateLicenseClick(object sender, RoutedEventArgs e)
    {
        _runtime.Entitlements.DeactivateKey();
        SetTextAndName(LicenseStatusText, "License deactivated. Reverted to Free Edition.");
        _runtime.NotifyEntitlementChanged();
    }

    private async void OnBuyProClick(object sender, RoutedEventArgs e)
    {
        if (_runtime.Entitlements.Current.PurchaseUrl is not { } purchaseUri)
        {
            return;
        }

        await SystemLauncher.OpenWebPageAsync(purchaseUri);
        SetTextAndName(LicenseStatusText, $"Opened {purchaseUri}");
    }

    private void OnTrayModeCycleClick(object sender, RoutedEventArgs e)
    {
        var next = _runtime.TrayMode switch
        {
            TrayDisplayMode.IconOnly => TrayDisplayMode.IconAndBar,
            TrayDisplayMode.IconAndBar => TrayDisplayMode.IconBarAndPercent,
            _ => TrayDisplayMode.IconOnly,
        };
        _runtime.SetTrayMode(next);
        SetButtonContentAndName(TrayModeCycleButton, _runtime.TrayMode.ToString());
        SetTextAndName(TrayTooltipPreviewText, _runtime.Tray.CurrentTooltip);
    }

    private void OnFloatingToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents)
        {
            return;
        }

        bool wantOpen = FloatingMonitorToggle.IsChecked == true;
        if (wantOpen && _runtime.FloatingWindow is null)
        {
            _runtime.ToggleFloatingMonitor();
        }
        else if (!wantOpen && _runtime.FloatingWindow is not null)
        {
            _runtime.ToggleFloatingMonitor();
        }
    }

    private void OnBackgroundAlertsToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents)
        {
            return;
        }

        _runtime.SetBackgroundAlerts(BackgroundAlertsToggle.IsChecked == true);
    }

    private void OnLaunchAtLoginToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents)
        {
            return;
        }

        if (LaunchAtLoginToggle.IsChecked == true)
        {
            _runtime.LoginItemManager.TurnOn();
        }
        else
        {
            _runtime.LoginItemManager.TurnOff();
        }
    }

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        SetTextAndName(UpdateStatusText, "Checking for updates…");
        var res = await _runtime.Updates.CheckAsync(OptimerRuntime.InstalledAppVersion, CancellationToken.None);
        string msg = res.State switch
        {
            UpdateState.Available => $"Update available: v{res.Version} ({res.DownloadPage})",
            UpdateState.Current => $"Ambysto Optimer is up to date (v{OptimerRuntime.InstalledAppVersion}).",
            _ => "Could not check for updates right now.",
        };
        SetTextAndName(UpdateStatusText, msg);
    }

    private static void SetTextAndName(TextBlock block, string text)
    {
        block.Text = text;
        AutomationProperties.SetName(block, text);
    }

    private static void SetButtonContentAndName(Button button, string text)
    {
        button.Content = text;
        AutomationProperties.SetName(button, text);
    }
}
