using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.Optimer.Core.Cleanup;
using Ambysto.Optimer.Core.Licensing;
using Ambysto.Optimer.Core.Monitor;
using Microsoft.UI.Dispatching;

namespace Ambysto.Optimer.App;

internal sealed partial class AppOptions
{
    public string OpenTarget { get; set; } = "dashboard";
    public bool OpenFloating { get; set; }
    public bool OpenFloatingExpanded { get; set; }
    public string? SnapshotJsonPath { get; set; }
    public string? SuiteFolderPath { get; set; }
    public string? TestSeedFolder { get; set; }
    public bool SuppressShellLaunch { get; set; }
    public bool DevProOverride { get; set; }
    public string? UpdateQaSpec { get; set; }

    public static AppOptions Parse(string[] args)
    {
        var options = new AppOptions();
        for (int i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--open", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.OpenTarget = args[++i].ToLowerInvariant();
            }
            else if (string.Equals(arg, "--floating", StringComparison.OrdinalIgnoreCase))
            {
                options.OpenFloating = true;
            }
            else if (string.Equals(arg, "--floating-expanded", StringComparison.OrdinalIgnoreCase))
            {
                options.OpenFloating = true;
                options.OpenFloatingExpanded = true;
            }
            else if (string.Equals(arg, "--snapshot-json", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.SnapshotJsonPath = args[++i];
            }
            else if (string.Equals(arg, "--suite-folder", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.SuiteFolderPath = args[++i];
            }
            else if (string.Equals(arg, "--test-seed", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.TestSeedFolder = args[++i];
                options.SuppressShellLaunch = true;
            }
            else if (string.Equals(arg, "--no-shell-launch", StringComparison.OrdinalIgnoreCase))
            {
                options.SuppressShellLaunch = true;
            }
        }

        ParseDebugFlags(args, options);
        return options;
    }

    static partial void ParseDebugFlags(string[] args, AppOptions options);

#if DEBUG
    static partial void ParseDebugFlags(string[] args, AppOptions options)
    {
        for (int i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--pro", StringComparison.OrdinalIgnoreCase))
            {
                options.DevProOverride = true;
            }
            else if (string.Equals(arg, "--update-qa", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.UpdateQaSpec = args[++i];
                options.SuppressShellLaunch = true;
            }
        }
    }
#endif
}

internal sealed class OptimerRuntime : IDisposable
{
    public static readonly Version InstalledAppVersion = new(0, 1, 1);
    public static readonly Uri BuyProUri = new("https://optimer.ambysto.com/buy");

    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly DispatcherQueueTimer? _timer;
    private readonly SuiteGlanceWriter _glanceWriter;
    // The Pro features come through one seam. The public build has none; a release build adds the private module.
    private static readonly IProFeatures SharedProFeatures = CreateProFeatures();
    private readonly IProFeatures _proFeatures = SharedProFeatures;
    private readonly IAlertEvaluator? _alertEvaluator = SharedProFeatures.CreateAlertEvaluator();
    private DateTimeOffset _lastFullSampleUtc = DateTimeOffset.MinValue;
    private int _samplingInFlight;
    private bool _disposed;

    public OptimerRuntime(AppOptions options, DispatcherQueue? dispatcherQueue)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _dispatcherQueue = dispatcherQueue;
        SystemLauncher.SuppressExternalLaunch = options.SuppressShellLaunch;

        if (!string.IsNullOrWhiteSpace(options.TestSeedFolder))
        {
            var seedProfile = Path.GetFullPath(options.TestSeedFolder);
            var seedLocal = Path.Combine(seedProfile, "AppData", "Local");
            Directory.CreateDirectory(seedProfile);
            Directory.CreateDirectory(seedLocal);
            Directory.CreateDirectory(Path.Combine(seedProfile, "Downloads"));
            Catalog = new CleanupCatalog(seedProfile, seedLocal);
        }
        else
        {
            Catalog = new CleanupCatalog(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }

        Store = new CleanupStore(Catalog);
        var licenseDir = Path.Combine(Catalog.LocalAppDataPath, "Ambysto", "Optimer");
        Directory.CreateDirectory(licenseDir);
        Entitlements = new EntitlementService(
            storageDirectory: licenseDir,
            licenseCheck: OptimerLicenseConfig.Instance,
            devProOverride: options.DevProOverride,
            purchaseUrl: null);

        WindowEnum = new WindowEnumerator();
        Sampler = new MonitorSampler(new SystemMetricsReader(), WindowEnum, Environment.ProcessId);

        var suiteGlanceDir = !string.IsNullOrWhiteSpace(options.SuiteFolderPath)
            ? options.SuiteFolderPath
            : Path.Combine(Catalog.LocalAppDataPath, "Ambysto", "Suite", "glances");
        _glanceWriter = new SuiteGlanceWriter(suiteGlanceDir);

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AmbystoOptimer.exe");
        LoginItemManager = new LoginItem(exePath);
        Updates = CreateUpdateChecker(options.UpdateQaSpec);

        Tray = new TrayIconController(
            onLeftClick: () => dispatcherQueue?.TryEnqueue(TogglePopover),
            onRightClick: () => dispatcherQueue?.TryEnqueue(() => ShowMainWindow("dashboard")));

        HotKey = new GlobalHotKeyController(
            onHotKeyPressed: () => dispatcherQueue?.TryEnqueue(() => ToggleFloatingMonitor()));

        SampleNow();

        if (dispatcherQueue is not null)
        {
            _timer = dispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Tick += (_, _) => OnTimerTick();
            _timer.Start();
        }
    }

    public AppOptions Options { get; }
    public CleanupCatalog Catalog { get; }
    public CleanupStore Store { get; }
    public EntitlementService Entitlements { get; }
    public IWindowEnumerator WindowEnum { get; }
    public MonitorSampler Sampler { get; }
    public LoginItem LoginItemManager { get; }
    public UpdateChecker Updates { get; }
    public TrayIconController Tray { get; }
    public GlobalHotKeyController HotKey { get; }

    public MonitorSnapshot LatestSnapshot { get; private set; } = null!;
    public TrayDisplayMode TrayMode { get; private set; } = TrayDisplayMode.IconOnly;
    public bool BackgroundAlertsEnabled { get; private set; }
    public bool IsPro => Entitlements.Current.IsPro;

    /// <summary>The Pro features of this build (none in the public build, whatever the key says).</summary>
    public IProFeatures ProFeatures => _proFeatures;

#pragma warning disable CA1859 // the seam is the interface on purpose: the module's type exists in only one of the two builds
    private static IProFeatures CreateProFeatures()
#pragma warning restore CA1859
    {
#if OPTIMER_PRO
        return new Ambysto.Optimer.Pro.ProModule();
#else
        return NoProFeatures.Instance;
#endif
    }

    public MainWindow? MainWindow { get; set; }
    public PopoverWindow? PopoverWindow { get; set; }
    public FloatingMonitorWindow? FloatingWindow { get; set; }

    public event Action<MonitorSnapshot>? SnapshotUpdated;
    public event Action? EntitlementChanged;

    private bool IsAnyMonitorSurfaceVisible =>
        MainWindow is { IsDashboardVisible: true }
        || PopoverWindow is not null
        || FloatingWindow is { IsExpanded: true };

    private void OnTimerTick()
    {
        if (_disposed || Interlocked.CompareExchange(ref _samplingInFlight, 1, 0) != 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var interval = MonitorSampler.ResolveSamplingInterval(IsAnyMonitorSurfaceVisible, IsPro && BackgroundAlertsEnabled);
        bool fullSample = now - _lastFullSampleUtc >= interval;
        bool evaluateAlerts = IsPro && BackgroundAlertsEnabled;

        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed)
                {
                    return;
                }

                if (fullSample)
                {
                    var sampleTime = DateTimeOffset.UtcNow;
                    _lastFullSampleUtc = sampleTime;
                    var snapshot = Sampler.TakeSample();
                    _glanceWriter.WriteGlance(snapshot.System, sampleTime);
                    var alerts = _alertEvaluator?.Evaluate(snapshot, sampleTime, evaluateAlerts) ?? [];
                    foreach (var alert in alerts)
                    {
                        AlertNotifier.TryNotify(alert);
                    }

                    _dispatcherQueue?.TryEnqueue(() =>
                    {
                        if (_disposed)
                        {
                            return;
                        }
                        LatestSnapshot = snapshot;
                        Tray.Update(snapshot, TrayMode);
                        SnapshotUpdated?.Invoke(snapshot);
                    });
                }
                else
                {
                    var glanceTime = DateTimeOffset.UtcNow;
                    var sys = Sampler.TakeGlance();
                    _glanceWriter.WriteGlance(sys, glanceTime);
                    _dispatcherQueue?.TryEnqueue(() =>
                    {
                        if (_disposed || LatestSnapshot is null)
                        {
                            return;
                        }
                        var health = HealthEvaluator.EvaluateHealth(
                            sys.MemoryPressure,
                            sys.SwapUsedBytes,
                            sys.CpuLoadPercent,
                            sys.FreeDiskBytes,
                            sys.ThermalState,
                            sys.HasThermalSensor);
                        LatestSnapshot = LatestSnapshot with { System = sys, Health = health };
                        Tray.Update(LatestSnapshot, TrayMode);
                        FloatingWindow?.UpdateFromSnapshot(LatestSnapshot);
                    });
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                Interlocked.Exchange(ref _samplingInFlight, 0);
            }
        });
    }

    public MonitorSnapshot SampleNow()
    {
        var now = DateTimeOffset.UtcNow;
        _lastFullSampleUtc = now;
        LatestSnapshot = Sampler.TakeSample();
        _glanceWriter.WriteGlance(LatestSnapshot.System, now);
        Tray.Update(LatestSnapshot, TrayMode);

        var alerts = _alertEvaluator?.Evaluate(LatestSnapshot, now, IsPro && BackgroundAlertsEnabled) ?? [];
        foreach (var alert in alerts)
        {
            AlertNotifier.TryNotify(alert);
        }

        SnapshotUpdated?.Invoke(LatestSnapshot);
        return LatestSnapshot;
    }

    public void GlanceNow()
    {
        var now = DateTimeOffset.UtcNow;
        var sys = Sampler.TakeGlance();
        _glanceWriter.WriteGlance(sys, now);
        if (LatestSnapshot is not null)
        {
            var health = HealthEvaluator.EvaluateHealth(
                sys.MemoryPressure,
                sys.SwapUsedBytes,
                sys.CpuLoadPercent,
                sys.FreeDiskBytes,
                sys.ThermalState,
                sys.HasThermalSensor);
            LatestSnapshot = LatestSnapshot with { System = sys, Health = health };
            Tray.Update(LatestSnapshot, TrayMode);
            FloatingWindow?.UpdateFromSnapshot(LatestSnapshot);
        }
    }

    public void SetTrayMode(TrayDisplayMode mode)
    {
        TrayMode = mode;
        if (LatestSnapshot is not null)
        {
            Tray.Update(LatestSnapshot, TrayMode);
        }
    }

    public void SetBackgroundAlerts(bool enabled)
    {
        BackgroundAlertsEnabled = IsPro && ProFeatures.Available && enabled;
    }

    public void NotifyEntitlementChanged()
    {
        if (!IsPro)
        {
            BackgroundAlertsEnabled = false;
        }

        FloatingWindow?.RefreshEntitlementState();

        if (LatestSnapshot is not null)
        {
            Tray.Update(LatestSnapshot, TrayMode);
        }

        EntitlementChanged?.Invoke();
    }

    public void ShowMainWindow(string section = "dashboard")
    {
        if (MainWindow is null)
        {
            MainWindow = new MainWindow(this);
            MainWindow.Closed += (_, _) => MainWindow = null;
        }

        MainWindow.NavigateTo(section);
        MainWindow.Activate();
    }

    public void TogglePopover()
    {
        if (PopoverWindow is null)
        {
            PopoverWindow = new PopoverWindow(this);
            PopoverWindow.Closed += (_, _) => PopoverWindow = null;
            PopoverWindow.Activate();
            return;
        }

        PopoverWindow.Close();
        PopoverWindow = null;
    }

    public void ToggleFloatingMonitor(bool startExpanded = false)
    {
        if (FloatingWindow is null)
        {
            FloatingWindow = new FloatingMonitorWindow(this, startExpanded);
            FloatingWindow.Closed += (_, _) => FloatingWindow = null;
            FloatingWindow.Activate();
            return;
        }

        FloatingWindow.Close();
        FloatingWindow = null;
    }

    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    public static void RunHeadlessSnapshotAndExit(AppOptions options)
    {
        using var sampler = new MonitorSampler(new SystemMetricsReader(), new WindowEnumerator(), Environment.ProcessId);
        var snapshot = sampler.TakeSample();
        if (!string.IsNullOrWhiteSpace(options.SuiteFolderPath))
        {
            new SuiteGlanceWriter(options.SuiteFolderPath).WriteGlance(snapshot.System, DateTimeOffset.UtcNow);
        }

        if (!string.IsNullOrWhiteSpace(options.SnapshotJsonPath))
        {
            var fullPath = Path.GetFullPath(options.SnapshotJsonPath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(snapshot, IndentedJsonOptions);
            File.WriteAllText(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    private static UpdateChecker CreateUpdateChecker(string? qaSpec)
    {
        if (string.IsNullOrWhiteSpace(qaSpec))
        {
            return new UpdateChecker();
        }

        return new UpdateChecker(new QaHttpMessageHandler(qaSpec));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _timer?.Stop();
        Sampler.Dispose();
        Updates.Dispose();
        Tray.Dispose();
        HotKey.Dispose();
    }

    private sealed class QaHttpMessageHandler(string spec) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (string.Equals(spec, "offline", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("Simulated offline network error.");
            }

            if (spec.StartsWith("available:", StringComparison.OrdinalIgnoreCase))
            {
                var version = spec["available:".Length..].Trim();
                var json = $"{{\"version\":\"{version}\",\"downloadUrl\":\"https://optimer.ambysto.com/releases/{version}\"}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            const string upToDateJson = "{\"version\":\"0.1.0\",\"downloadUrl\":\"https://optimer.ambysto.com/releases\"}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(upToDateJson, Encoding.UTF8, "application/json")
            });
        }
    }
}
