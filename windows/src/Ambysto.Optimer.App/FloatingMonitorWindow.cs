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

public sealed class FloatingMonitorWindow : Window
{
    private readonly OptimerRuntime _runtime;
    private readonly AppQuitter _quitter;

    private bool _isExpanded;
    private bool _isPinned = true;
    private FloatingTheme _theme = FloatingTheme.Dark;
    private FloatingLook _look = FloatingLook.Glass;
    private int _currentX;
    private int _currentY;

    private readonly Border _rootBorder = new();
    private readonly Grid _collapsedBar = new();
    private readonly StackPanel _expandedCard = new() { Spacing = 8 };

    private readonly TextBlock _memText = new();
    private readonly TextBlock _cpuText = new();
    private readonly TextBlock _diskText = new();
    private readonly Button _expandCollapseButton = new();
    private readonly Button _themeButton = new();
    private readonly Button _lookButton = new();
    private readonly CheckBox _pinToggle = new();
    private readonly StackPanel _topMemList = new() { Spacing = 4 };
    private readonly StackPanel _topCpuList = new() { Spacing = 4 };
    private readonly Border _quitConfirmPanel = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _quitConfirmText = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _statusText = new();
    private AppGroupRow? _pendingQuitGroup;

    internal FloatingMonitorWindow(OptimerRuntime runtime, bool startExpanded)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _quitter = new AppQuitter(_runtime.WindowEnum, Environment.ProcessId);
        _isExpanded = startExpanded;
        Title = "Ambysto Optimer Floating Monitor";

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
            presenter.IsAlwaysOnTop = _isPinned;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        Content = BuildUi();
        ApplyPlacementAndSize(initial: true);
        ApplyThemeAndLook();
        UpdateFromSnapshot(_runtime.LatestSnapshot);

        _runtime.SnapshotUpdated += UpdateFromSnapshot;
        Closed += (_, _) => _runtime.SnapshotUpdated -= UpdateFromSnapshot;
    }

    public bool IsExpanded => _isExpanded;
    public FloatingTheme CurrentTheme => _theme;
    public FloatingLook CurrentLook => _look;

    private Border BuildUi()
    {
        _rootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24));
        _rootBorder.BorderThickness = new Thickness(1);
        _rootBorder.Padding = new Thickness(10, 6, 10, 6);
        AutomationProperties.SetAutomationId(_rootBorder, "FloatingMonitorRoot");
        AutomationProperties.SetName(_rootBorder, "Ambysto Optimer Floating Monitor");

        var outerStack = new StackPanel { Spacing = 8 };

        _collapsedBar.ColumnSpacing = 8;
        _collapsedBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _collapsedBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetAutomationId(_collapsedBar, "FloatingCollapsedBar");

        var metricsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _memText.FontSize = 12;
        AutomationProperties.SetAutomationId(_memText, "FloatingMemoryText");
        _cpuText.FontSize = 12;
        AutomationProperties.SetAutomationId(_cpuText, "FloatingCpuText");
        _diskText.FontSize = 12;
        AutomationProperties.SetAutomationId(_diskText, "FloatingDiskText");

        metricsRow.Children.Add(_memText);
        metricsRow.Children.Add(_cpuText);
        metricsRow.Children.Add(_diskText);
        _collapsedBar.Children.Add(metricsRow);

        _expandCollapseButton.Content = _isExpanded ? "Collapse" : "Expand";
        _expandCollapseButton.FontSize = 11;
        _expandCollapseButton.Padding = new Thickness(8, 2, 8, 2);
        AutomationProperties.SetAutomationId(_expandCollapseButton, "FloatingExpandCollapseButton");
        AutomationProperties.SetName(_expandCollapseButton, _isExpanded ? "Collapse Floating Monitor" : "Expand Floating Monitor");
        _expandCollapseButton.Click += (_, _) => ToggleExpanded();
        Grid.SetColumn(_expandCollapseButton, 1);
        _collapsedBar.Children.Add(_expandCollapseButton);

        outerStack.Children.Add(_collapsedBar);

        AutomationProperties.SetAutomationId(_expandedCard, "FloatingExpandedCard");
        _expandedCard.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;

        var controlsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        _themeButton.Content = $"Theme: {_theme}";
        _themeButton.FontSize = 11;
        AutomationProperties.SetAutomationId(_themeButton, "FloatingThemeButton");
        AutomationProperties.SetName(_themeButton, $"Theme: {_theme}");
        _themeButton.Click += (_, _) =>
        {
            _theme = _theme switch
            {
                FloatingTheme.Dark => FloatingTheme.Light,
                FloatingTheme.Light => FloatingTheme.System,
                _ => FloatingTheme.Dark,
            };
            ApplyThemeAndLook();
        };

        _lookButton.Content = $"Look: {_look}";
        _lookButton.FontSize = 11;
        _lookButton.IsEnabled = _runtime.IsPro;
        AutomationProperties.SetAutomationId(_lookButton, "FloatingLookButton");
        AutomationProperties.SetName(_lookButton, $"Look: {_look}");
        _lookButton.Click += (_, _) =>
        {
            if (!_runtime.IsPro)
            {
                _look = FloatingLook.Glass;
                ApplyThemeAndLook();
                return;
            }

            _look = _look switch
            {
                FloatingLook.Glass => FloatingLook.Solid,
                FloatingLook.Solid => FloatingLook.Fade60,
                FloatingLook.Fade60 => FloatingLook.Fade35,
                _ => FloatingLook.Glass,
            };
            ApplyThemeAndLook();
        };

        _pinToggle.Content = "Pin on Top";
        _pinToggle.IsChecked = _isPinned;
        _pinToggle.FontSize = 11;
        AutomationProperties.SetAutomationId(_pinToggle, "FloatingPinToggle");
        AutomationProperties.SetName(_pinToggle, "Pin on Top");
        _pinToggle.Checked += (_, _) => SetPinned(true);
        _pinToggle.Unchecked += (_, _) => SetPinned(false);

        controlsRow.Children.Add(_themeButton);
        controlsRow.Children.Add(_lookButton);
        controlsRow.Children.Add(_pinToggle);
        _expandedCard.Children.Add(controlsRow);

        _expandedCard.Children.Add(new TextBlock
        {
            Text = "TOP 5 MEMORY CONSUMERS",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xAD, 0xFF)),
        });
        AutomationProperties.SetAutomationId(_topMemList, "FloatingTopMemoryList");
        _expandedCard.Children.Add(_topMemList);

        _expandedCard.Children.Add(new TextBlock
        {
            Text = "TOP 5 CPU CONSUMERS",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xAD, 0xFF)),
        });
        AutomationProperties.SetAutomationId(_topCpuList, "FloatingTopCpuList");
        _expandedCard.Children.Add(_topCpuList);

        _quitConfirmPanel.Background = new SolidColorBrush(Color.FromArgb(255, 0x16, 0x16, 0x18));
        _quitConfirmPanel.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xAD, 0xFF));
        _quitConfirmPanel.BorderThickness = new Thickness(1);
        _quitConfirmPanel.CornerRadius = new CornerRadius(6);
        _quitConfirmPanel.Padding = new Thickness(6);
        AutomationProperties.SetAutomationId(_quitConfirmPanel, "FloatingQuitConfirmPanel");
        var quitConfirmStack = new StackPanel { Spacing = 4 };
        _quitConfirmText.Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6));
        AutomationProperties.SetAutomationId(_quitConfirmText, "FloatingQuitConfirmText");
        quitConfirmStack.Children.Add(_quitConfirmText);
        var quitConfirmButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var confirmQuitBtn = new Button { Content = "Quit App", FontSize = 10 };
        AutomationProperties.SetAutomationId(confirmQuitBtn, "FloatingConfirmQuitButton");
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
        var cancelQuitBtn = new Button { Content = "Cancel", FontSize = 10 };
        AutomationProperties.SetAutomationId(cancelQuitBtn, "FloatingCancelQuitButton");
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
        _expandedCard.Children.Add(_quitConfirmPanel);

        _statusText.FontSize = 11;
        AutomationProperties.SetAutomationId(_statusText, "FloatingStatusText");
        _expandedCard.Children.Add(_statusText);

        outerStack.Children.Add(_expandedCard);
        _rootBorder.Child = outerStack;
        return _rootBorder;
    }

    public void ToggleExpanded()
    {
        _isExpanded = !_isExpanded;
        _expandedCard.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;
        _expandCollapseButton.Content = _isExpanded ? "Collapse" : "Expand";
        AutomationProperties.SetName(_expandCollapseButton, _isExpanded ? "Collapse Floating Monitor" : "Expand Floating Monitor");
        ApplyPlacementAndSize(initial: false);
    }

    private void SetPinned(bool pinned)
    {
        _isPinned = pinned;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = pinned;
        }
    }

    private void ApplyPlacementAndSize(bool initial)
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var workRect = new ScreenRect(area.X, area.Y, area.Width, area.Height);

        int width = _isExpanded ? FloatingLayout.ExpandedWidth : FloatingLayout.CollapsedWidth;
        int height = _isExpanded ? FloatingLayout.ExpandedHeight + 40 : FloatingLayout.CollapsedHeight + 40;

        if (initial)
        {
            var pos = FloatingLayout.ResolveInitialPosition(workRect, [workRect], savedTopLeft: null, width, height);
            _currentX = pos.X;
            _currentY = pos.Y;
        }
        else if (_isExpanded)
        {
            var pos = FloatingLayout.ResolveExpandedPosition(workRect, _currentX, _currentY);
            _currentX = pos.X;
            _currentY = pos.Y;
        }

        AppWindow.MoveAndResize(new RectInt32(_currentX, _currentY, width, height));
    }

    public void RefreshEntitlementState()
    {
        if (!_runtime.IsPro)
        {
            _look = FloatingLook.Glass;
        }
        _lookButton.IsEnabled = _runtime.IsPro;
        ApplyThemeAndLook();
    }

    private void ApplyThemeAndLook()
    {
        if (!_runtime.IsPro)
        {
            _look = FloatingLook.Glass;
        }
        _lookButton.IsEnabled = _runtime.IsPro;
        _themeButton.Content = $"Theme: {_theme}";
        AutomationProperties.SetName(_themeButton, $"Theme: {_theme}");
        _lookButton.Content = $"Look: {_look}";
        AutomationProperties.SetName(_lookButton, $"Look: {_look}");

        bool isLight = _theme == FloatingTheme.Light;
        _rootBorder.RequestedTheme = isLight ? ElementTheme.Light : ElementTheme.Dark;
        _rootBorder.Opacity = _look switch
        {
            FloatingLook.Fade35 => 0.35,
            FloatingLook.Fade60 => 0.60,
            FloatingLook.Glass => 0.88,
            _ => 1.0,
        };

        var bgColor = isLight
            ? Color.FromArgb(255, 0xF4, 0xF4, 0xF2)
            : Color.FromArgb(255, 0x0B, 0x0B, 0x0C);
        var fgColor = isLight
            ? Color.FromArgb(255, 0x10, 0x10, 0x11)
            : Color.FromArgb(255, 0xE8, 0xE8, 0xE6);

        _rootBorder.Background = new SolidColorBrush(bgColor);
        _memText.Foreground = new SolidColorBrush(fgColor);
        _cpuText.Foreground = new SolidColorBrush(fgColor);
        _diskText.Foreground = new SolidColorBrush(fgColor);
    }

    public void UpdateFromSnapshot(MonitorSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        double memPct = snapshot.System.MemoryTotalBytes > 0
            ? 100.0 * snapshot.System.MemoryUsedBytes / snapshot.System.MemoryTotalBytes
            : 0.0;
        string mem = string.Create(CultureInfo.InvariantCulture, $"Mem {memPct:F0}%");
        string cpu = string.Create(CultureInfo.InvariantCulture, $"CPU {snapshot.System.CpuLoadPercent ?? 0.0:F0}%");
        string disk = $"Free {ByteFormatter.FormatBytes(snapshot.System.FreeDiskBytes)}";

        _memText.Text = mem;
        AutomationProperties.SetName(_memText, mem);
        _cpuText.Text = cpu;
        AutomationProperties.SetName(_cpuText, cpu);
        _diskText.Text = disk;
        AutomationProperties.SetName(_diskText, disk);

        _topMemList.Children.Clear();
        int memCount = Math.Min(5, snapshot.AppGroupsByMemory.Count);
        for (int i = 0; i < memCount; i++)
        {
            var group = snapshot.AppGroupsByMemory[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            string summary = $"{group.DisplayName} ({ByteFormatter.FormatBytes(group.TotalMemoryBytes)})";
            var label = new TextBlock { Text = summary, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(label, "FloatingTopMemoryRow");
            AutomationProperties.SetName(label, summary);
            row.Children.Add(label);

            if (group.CanQuit)
            {
                var quitBtn = new Button { Content = "Quit", FontSize = 10, Padding = new Thickness(5, 1, 5, 1) };
                AutomationProperties.SetAutomationId(quitBtn, "FloatingQuitAppButton");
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
                row.Children.Add(quitBtn);
            }

            _topMemList.Children.Add(row);
        }

        _topCpuList.Children.Clear();
        int cpuCount = Math.Min(5, snapshot.AppGroupsByCpu.Count);
        for (int i = 0; i < cpuCount; i++)
        {
            var group = snapshot.AppGroupsByCpu[i];
            string summary = string.Create(CultureInfo.InvariantCulture, $"{group.DisplayName} ({group.TotalCpuPercent ?? 0.0:F1}%)");
            var label = new TextBlock { Text = summary, FontSize = 11 };
            AutomationProperties.SetAutomationId(label, "FloatingTopCpuRow");
            AutomationProperties.SetName(label, summary);
            _topCpuList.Children.Add(label);
        }
    }
}
