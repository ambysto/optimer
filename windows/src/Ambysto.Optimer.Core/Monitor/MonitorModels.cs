using System;
using System.Collections.Generic;

namespace Ambysto.Optimer.Core.Monitor;

public enum MemoryPressureLevel { Normal, Warning, Critical }
public enum ThermalLevel { Nominal, Fair, Serious, Critical }
public enum HealthGrade { Great, Good, Fair, Poor }
public enum TopAppsSortBy { Memory, Cpu, Io }
public enum TrayDisplayMode { IconOnly, IconAndBar, IconBarAndPercent }
public enum FloatingTheme { System, Light, Dark }
public enum FloatingLook { Glass, Solid, Fade60, Fade35 }

public sealed record HealthRatings(
    HealthGrade MemoryHeadroom,
    HealthGrade CpuHeadroom,
    HealthGrade DiskSpace,
    HealthGrade Thermal,
    bool HasThermalSensor);

public sealed record SystemMetrics(
    DateTimeOffset TimestampUtc,
    long MemoryUsedBytes,
    long MemoryTotalBytes,
    double CommitRatio,
    bool LowMemoryNotificationSignaled,
    MemoryPressureLevel MemoryPressure,
    long SwapUsedBytes,
    double? CpuLoadPercent,
    double? GpuUtilizationPercent,
    double? DiskReadBytesPerSecond,
    double? DiskWriteBytesPerSecond,
    long FreeDiskBytes,
    long TotalDiskBytes,
    ThermalLevel ThermalState,
    double? ThermalCelsius,
    bool HasThermalSensor);

public sealed record ProcessMemberRow(
    int ProcessId,
    long StartTimeTicks,
    string Name,
    string? ExecutablePath,
    long MemoryBytes,
    double? CpuPercent,
    double? IoBytesPerSecond,
    int? ParentProcessId,
    string? ParentName,
    bool ExceedsEightGiB);

public sealed record AppGroupRow(
    string GroupKey,
    string DisplayName,
    string? RepresentativeExecutablePath,
    int RepresentativeProcessId,
    long TotalMemoryBytes,
    double? TotalCpuPercent,
    double? TotalIoBytesPerSecond,
    bool IsGuiApp,
    bool CanQuit,
    IReadOnlyList<ProcessMemberRow> Members,
    IReadOnlyList<ProcessMemberRow> HeavyProcessesOverEightGiB);

public sealed record MonitorSnapshot(
    SystemMetrics System,
    HealthRatings Health,
    IReadOnlyList<AppGroupRow> AppGroupsByMemory,
    IReadOnlyList<AppGroupRow> AppGroupsByCpu,
    IReadOnlyList<AppGroupRow> AppGroupsByIo,
    IReadOnlyList<ProcessMemberRow> HeavyProcessesOverEightGiB,
    int UnreadableProcessCount,
    bool IsFirstSample);

public sealed record MetricHistoryPoint(
    DateTimeOffset TimestampUtc,
    long MemoryUsedBytes,
    double CpuLoadPercent,
    double DiskReadBytesPerSecond,
    double DiskWriteBytesPerSecond);

public sealed class MetricHistoryBuffer
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(5);

    private readonly TimeSpan _window;
    private readonly List<MetricHistoryPoint> _points = [];

    public MetricHistoryBuffer(TimeSpan? window = null)
    {
        _window = window ?? DefaultWindow;
    }

    public IReadOnlyList<MetricHistoryPoint> Points => _points;

    public void Add(MetricHistoryPoint point)
    {
        ArgumentNullException.ThrowIfNull(point);
        _points.Add(point);
        var cutoff = point.TimestampUtc - _window;
        while (_points.Count > 0 && _points[0].TimestampUtc < cutoff)
        {
            _points.RemoveAt(0);
        }
    }

    public void Clear() => _points.Clear();
}
