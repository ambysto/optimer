using System;
using System.Collections.Generic;
using System.Linq;
using Ambysto.Kit.Processes;

namespace Ambysto.Optimer.Core.Monitor;

public sealed class MonitorSampler : IDisposable
{
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan BackgroundInterval = TimeSpan.FromSeconds(10);

    private readonly ISystemMetricsReader _metricsReader;
    private readonly IWindowEnumerator _windowEnumerator;
    private readonly int _currentOptimerProcessId;
    private readonly Func<ProcessSample> _processSampleProvider;
    private bool _hasSampled;

    public MonitorSampler(
        ISystemMetricsReader metricsReader,
        IWindowEnumerator windowEnumerator,
        int currentOptimerProcessId,
        Func<ProcessSample>? processSampleProvider = null)
    {
        ArgumentNullException.ThrowIfNull(metricsReader);
        ArgumentNullException.ThrowIfNull(windowEnumerator);
        _metricsReader = metricsReader;
        _windowEnumerator = windowEnumerator;
        _currentOptimerProcessId = currentOptimerProcessId;

        if (processSampleProvider is not null)
        {
            _processSampleProvider = processSampleProvider;
        }
        else
        {
            var sampler = new ProcessSampler();
            _processSampleProvider = sampler.Sample;
        }
    }

    public MetricHistoryBuffer History { get; } = new(MetricHistoryBuffer.DefaultWindow);

    public MonitorSnapshot? LatestSnapshot { get; private set; }

    public static TimeSpan ResolveSamplingInterval(bool anySurfaceVisible, bool backgroundAlertsEnabled) =>
        anySurfaceVisible || backgroundAlertsEnabled ? ActiveInterval : BackgroundInterval;

    public MonitorSnapshot TakeSample()
    {
        bool isFirstSample = !_hasSampled;
        _hasSampled = true;

        var procSample = _processSampleProvider();
        var visibleWindows = _windowEnumerator.GetVisibleTopLevelWindows();
        var byMemory = ProcessGrouper.GroupProcesses(
            procSample.Processes,
            procSample.AllProcesses,
            visibleWindows,
            _currentOptimerProcessId);

        if (isFirstSample)
        {
            byMemory = byMemory
                .Select(g => g with { TotalCpuPercent = null, TotalIoBytesPerSecond = null })
                .ToList();
        }

        double? fallbackIo = isFirstSample
            ? null
            : byMemory.Sum(g => g.TotalIoBytesPerSecond ?? 0.0);

        var sys = _metricsReader.ReadSystemMetrics(isFirstSample, fallbackIo);
        var health = HealthEvaluator.EvaluateHealth(
            sys.MemoryPressure,
            sys.SwapUsedBytes,
            sys.CpuLoadPercent,
            sys.FreeDiskBytes,
            sys.ThermalState,
            sys.HasThermalSensor);

        var byCpu = byMemory
            .OrderByDescending(g => g.TotalCpuPercent ?? -1.0)
            .ThenByDescending(g => g.TotalMemoryBytes)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var byIo = byMemory
            .OrderByDescending(g => g.TotalIoBytesPerSecond ?? -1.0)
            .ThenByDescending(g => g.TotalMemoryBytes)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var heavyOverEightGiB = byMemory
            .SelectMany(g => g.HeavyProcessesOverEightGiB)
            .OrderByDescending(m => m.MemoryBytes)
            .ToList();

        if (!isFirstSample)
        {
            History.Add(new MetricHistoryPoint(
                sys.TimestampUtc,
                sys.MemoryUsedBytes,
                sys.CpuLoadPercent ?? 0.0,
                sys.DiskReadBytesPerSecond ?? 0.0,
                sys.DiskWriteBytesPerSecond ?? 0.0));
        }

        var snapshot = new MonitorSnapshot(
            System: sys,
            Health: health,
            AppGroupsByMemory: byMemory,
            AppGroupsByCpu: byCpu,
            AppGroupsByIo: byIo,
            HeavyProcessesOverEightGiB: heavyOverEightGiB,
            UnreadableProcessCount: procSample.UnreadableProcessCount,
            IsFirstSample: isFirstSample);

        LatestSnapshot = snapshot;
        return snapshot;
    }

    public SystemMetrics TakeGlance() =>
        _metricsReader.ReadSystemMetrics(isFirstSample: !_hasSampled);

    public void Dispose()
    {
        if (_metricsReader is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
