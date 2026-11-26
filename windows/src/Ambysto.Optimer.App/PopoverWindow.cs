using System;
using System.Globalization;
using System.IO;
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

public sealed class PopoverWindow : Window
{
    private readonly OptimerRuntime _runtime;
    private readonly AppQuitter _quitter;

    private readonly TextBlock _chipMem = new();
    private readonly TextBlock _chipCpu = new();
    private readonly TextBlock _chipDisk = new();
    private readonly TextBlock _chipAct = new();

    private readonly TextBlock _memValue = new();
    private readonly TextBlock _cpuValue = new();
    private readonly TextBlock _diskValue = new();
    private readonly StackPanel _topAppsPanel = new() { Spacing = 6 };
    private readonly Border _quitConfirmPanel = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _quitConfirmText = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _statusText = new();
    private AppGroupRow? _pendingQuitGroup;

    internal PopoverWindow(OptimerRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _quitter = new AppQuitter(_runtime.WindowEnum, Environment.ProcessId);
        Title = "Ambysto Optimer Popover";

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AmbystoOptimer.ico");
        if (File.Exists(icon))
        {
            try
            {
                AppWindow.SetIcon(icon);
            }
            catch (Exception)
            {
            }
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        const int width = 340;
        const int height = 460;
        int x = Math.Max(area.X + 12, area.X + area.Width - width - 16);
        int y = Math.Max(area.Y + 12, area.Y + area.Height - height - 16);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));

        Content = BuildUi();
        UpdateFromSnapshot(_runtime.LatestSnapshot);

        _runtime.SnapshotUpdated += UpdateFromSnapshot;
        Closed += (_, _) => _runtime.SnapshotUpdated -= UpdateFromSnapshot;
    }

    private Border BuildUi()
    {
        var root = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 0x0B, 0x0B, 0x0C)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            RequestedTheme = ElementTheme.Dark,
        };
        AutomationProperties.SetAutomationId(root, "PopoverRoot");
        AutomationProperties.SetName(root, "Ambysto Optimer Popover");

        var mainStack = new StackPanel { Spacing = 10 };

        var header = new TextBlock
        {
            Text = "AMBYSTO OPTIMER · GLANCE",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xAD, 0xFF)),
        };
        mainStack.Children.Add(header);

        var chipsGrid = new Grid { ColumnSpacing = 6 };
        for (int i = 0; i < 4; i++)
        {
            chipsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        chipsGrid.Children.Add(CreateChip(_chipMem, "PopoverChipMemory", 0));
        chipsGrid.Children.Add(CreateChip(_chipCpu, "PopoverChipCpu", 1));
        chipsGrid.Children.Add(CreateChip(_chipDisk, "PopoverChipDisk", 2));
        chipsGrid.Children.Add(CreateChip(_chipAct, "PopoverChipActivity", 3));
        mainStack.Children.Add(chipsGrid);

        var cardsGrid = new Grid { ColumnSpacing = 8 };
        for (int i = 0; i < 3; i++)
        {
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        cardsGrid.Children.Add(CreateMetricCard("MEMORY", _memValue, "PopoverMemoryValue", 0));
        cardsGrid.Children.Add(CreateMetricCard("CPU", _cpuValue, "PopoverCpuValue", 1));
        cardsGrid.Children.Add(CreateMetricCard("DISK FREE", _diskValue, "PopoverDiskValue", 2));
        mainStack.Children.Add(cardsGrid);

        var topLabel = new TextBlock
        {
            Text = "TOP APPS BY MEMORY",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
        };
        mainStack.Children.Add(topLabel);

        AutomationProperties.SetAutomationId(_topAppsPanel, "PopoverTopAppsList");
        mainStack.Children.Add(_topAppsPanel);

        _quitConfirmPanel.Background = new SolidColorBrush(Color.FromArgb(255, 0x16, 0x16, 0x18));
        _quitConfirmPanel.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xAD, 0xFF));
        _quitConfirmPanel.BorderThickness = new Thickness(1);
        _quitConfirmPanel.CornerRadius = new CornerRadius(6);
        _quitConfirmPanel.Padding = new Thickness(8);
        AutomationProperties.SetAutomationId(_quitConfirmPanel, "PopoverQuitConfirmPanel");
        var quitConfirmStack = new StackPanel { Spacing = 6 };
        _quitConfirmText.Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6));
        AutomationProperties.SetAutomationId(_quitConfirmText, "PopoverQuitConfirmText");
        quitConfirmStack.Children.Add(_quitConfirmText);
        var quitConfirmButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var confirmQuitBtn = new Button { Content = "Quit App", FontSize = 11 };
        AutomationProperties.SetAutomationId(confirmQuitBtn, "PopoverConfirmQuitButton");
        AutomationProperties.SetName(confirmQuitBtn, "Quit App");
        confirmQuitBtn.Click += (_, _) =>
        {
            _quitConfirmPanel.Visibility = Visibility.Collapsed;
            if (_pendingQuitGroup is { } target)
            {
                _pendingQuitGroup = null;
                var res = _quitter.RequestGracefulQuit(target);
                _statusText.Text = res.Message;
                AutomationProperties.SetName(_statusText, res.Message);
            }
        };
        var cancelQuitBtn = new Button { Content = "Cancel", FontSize = 11 };
        AutomationProperties.SetAutomationId(cancelQuitBtn, "PopoverCancelQuitButton");
        AutomationProperties.SetName(cancelQuitBtn, "Cancel");
        cancelQuitBtn.Click += (_, _) =>
        {
            _pendingQuitGroup = null;
            _quitConfirmPanel.Visibility = Visibility.Collapsed;
        };
        quitConfirmButtons.Children.Add(confirmQuitBtn);
        quitConfirmButtons.Children.Add(cancelQuitBtn);
        quitConfirmStack.Children.Add(quitConfirmButtons);
        _quitConfirmPanel.Child = quitConfirmStack;
        mainStack.Children.Add(_quitConfirmPanel);

        _statusText.FontSize = 11;
        _statusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C));
        AutomationProperties.SetAutomationId(_statusText, "PopoverStatusText");
        mainStack.Children.Add(_statusText);

        var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var cleanupBtn = new Button { Content = "Cleanup…" };
        AutomationProperties.SetAutomationId(cleanupBtn, "PopoverCleanupButton");
        AutomationProperties.SetName(cleanupBtn, "Cleanup…");
        cleanupBtn.Click += (_, _) => _runtime.ShowMainWindow("cleanup");

        var dashBtn = new Button { Content = "Open Dashboard" };
        AutomationProperties.SetAutomationId(dashBtn, "PopoverDashboardButton");
        AutomationProperties.SetName(dashBtn, "Open Dashboard");
        dashBtn.Click += (_, _) => _runtime.ShowMainWindow("dashboard");

        var floatBtn = new Button { Content = "Floating" };
        AutomationProperties.SetAutomationId(floatBtn, "PopoverFloatingButton");
        AutomationProperties.SetName(floatBtn, "Floating Monitor");
        floatBtn.Click += (_, _) => _runtime.ToggleFloatingMonitor();

        actionsPanel.Children.Add(cleanupBtn);
        actionsPanel.Children.Add(dashBtn);
        actionsPanel.Children.Add(floatBtn);
        mainStack.Children.Add(actionsPanel);

        root.Child = mainStack;
        return root;
    }

    private static Border CreateChip(TextBlock textBlock, string automationId, int column)
    {
        textBlock.FontSize = 11;
        textBlock.HorizontalAlignment = HorizontalAlignment.Center;
        textBlock.Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6));
        AutomationProperties.SetAutomationId(textBlock, automationId);

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 3, 4, 3),
            Child = textBlock,
        };
        Grid.SetColumn(border, column);
        return border;
    }

    private static Border CreateMetricCard(string label, TextBlock valueBlock, string automationId, int column)
    {
        valueBlock.FontSize = 14;
        valueBlock.Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6));
        AutomationProperties.SetAutomationId(valueBlock, automationId);

        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
        });
        stack.Children.Add(valueBlock);

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = stack,
        };
        Grid.SetColumn(border, column);
        return border;
    }

    public void UpdateFromSnapshot(MonitorSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        SetChip(_chipMem, "Mem", snapshot.Health.MemoryHeadroom);
        SetChip(_chipCpu, "CPU", snapshot.Health.CpuHeadroom);
        SetChip(_chipDisk, "Disk", snapshot.Health.DiskSpace);
        SetChip(_chipAct, "Therm", snapshot.Health.Thermal);

        double memPct = snapshot.System.MemoryTotalBytes > 0
            ? 100.0 * snapshot.System.MemoryUsedBytes / snapshot.System.MemoryTotalBytes
            : 0.0;
        var memText = string.Create(CultureInfo.InvariantCulture, $"{memPct:F0}%");
        _memValue.Text = memText;
        AutomationProperties.SetName(_memValue, $"Memory {memText}");

        var cpuText = string.Create(CultureInfo.InvariantCulture, $"{snapshot.System.CpuLoadPercent ?? 0.0:F0}%");
        _cpuValue.Text = cpuText;
        AutomationProperties.SetName(_cpuValue, $"CPU {cpuText}");

        var diskText = ByteFormatter.FormatBytes(snapshot.System.FreeDiskBytes);
        _diskValue.Text = diskText;
        AutomationProperties.SetName(_diskValue, $"Disk Free {diskText}");

        _topAppsPanel.Children.Clear();
        int count = Math.Min(3, snapshot.AppGroupsByMemory.Count);
        for (int i = 0; i < count; i++)
        {
            var group = snapshot.AppGroupsByMemory[i];
            var row = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x11)),
                Padding = new Thickness(8, 4, 8, 4),
                CornerRadius = new CornerRadius(4),
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string rowSummary = $"{group.DisplayName} · {ByteFormatter.FormatBytes(group.TotalMemoryBytes)}";
            var nameBlock = new TextBlock
            {
                Text = rowSummary,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            };
            AutomationProperties.SetAutomationId(nameBlock, "PopoverTopAppRow");
            AutomationProperties.SetName(nameBlock, rowSummary);
            row.Children.Add(nameBlock);

            if (group.CanQuit)
            {
                var quitBtn = new Button
                {
                    Content = "Quit",
                    FontSize = 11,
                    Padding = new Thickness(6, 2, 6, 2),
                };
                AutomationProperties.SetAutomationId(quitBtn, "PopoverQuitAppButton");
                AutomationProperties.SetName(quitBtn, $"Quit {group.DisplayName}");
                var captured = group;
                quitBtn.Click += (_, _) =>
                {
                    _pendingQuitGroup = captured;
                    string prompt = $"Quit {captured.DisplayName} ({ByteFormatter.FormatBytes(captured.TotalMemoryBytes)})?";
                    _quitConfirmText.Text = prompt;
                    AutomationProperties.SetName(_quitConfirmText, prompt);
                    _quitConfirmPanel.Visibility = Visibility.Visible;
                };
                Grid.SetColumn(quitBtn, 1);
                row.Children.Add(quitBtn);
            }

            _topAppsPanel.Children.Add(row);
        }
    }

    private static void SetChip(TextBlock block, string label, HealthGrade grade)
    {
        string text = $"{label}: {grade}";
        block.Text = text;
        AutomationProperties.SetName(block, text);
    }
}
