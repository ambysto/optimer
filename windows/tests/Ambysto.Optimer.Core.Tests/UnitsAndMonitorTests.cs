using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Ambysto.Kit.Processes;
using Ambysto.Optimer.Core.Monitor;
using Ambysto.Optimer.Core.Units;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.Core.Tests;

[TestClass]
public sealed class UnitsAndMonitorTests
{
    [TestMethod]
    public void ByteFormatterConstantsUseBinaryPowersOf1024()
    {
        long oneKiB = ByteFormatter.OneKiB;
        long oneMiB = ByteFormatter.OneMiB;
        long oneGiB = ByteFormatter.OneGiB;
        long eightGiB = ByteFormatter.EightGiB;
        long tenGiB = ByteFormatter.TenGiB;

        Assert.AreEqual(1024L, oneKiB);
        Assert.AreEqual(1_048_576L, oneMiB);
        Assert.AreEqual(1_073_741_824L, oneGiB);
        Assert.AreEqual(8_589_934_592L, eightGiB);
        Assert.AreEqual(10_737_418_240L, tenGiB);
    }

    [TestMethod]
    public void ByteFormatterFormatsBinaryBytesAcrossAllScales()
    {
        Assert.AreEqual("0 B", ByteFormatter.FormatBytes(0));
        Assert.AreEqual("0 B", ByteFormatter.FormatBytes(-50));
        Assert.AreEqual("1023 B", ByteFormatter.FormatBytes(1023));

        var oneKiBText = ByteFormatter.FormatBytes(ByteFormatter.OneKiB);
        Assert.IsTrue(oneKiBText.StartsWith('1') && oneKiBText.EndsWith(" KB", StringComparison.Ordinal), oneKiBText);

        var halfKiBText = ByteFormatter.FormatBytes(1536);
        Assert.AreEqual("1.5 KB", halfKiBText);

        var oneMiBText = ByteFormatter.FormatBytes(ByteFormatter.OneMiB);
        Assert.IsTrue(oneMiBText.StartsWith('1') && oneMiBText.EndsWith(" MB", StringComparison.Ordinal), oneMiBText);

        var oneGiBText = ByteFormatter.FormatBytes(ByteFormatter.OneGiB);
        Assert.IsTrue(oneGiBText.StartsWith('1') && oneGiBText.EndsWith(" GB", StringComparison.Ordinal), oneGiBText);

        var eightGiBText = ByteFormatter.FormatBytes(ByteFormatter.EightGiB);
        Assert.IsTrue(eightGiBText.StartsWith('8') && eightGiBText.EndsWith(" GB", StringComparison.Ordinal), eightGiBText);

        var tenGiBText = ByteFormatter.FormatBytes(ByteFormatter.TenGiB);
        Assert.IsTrue(tenGiBText.StartsWith("10", StringComparison.Ordinal) && tenGiBText.EndsWith(" GB", StringComparison.Ordinal), tenGiBText);
    }

    [TestMethod]
    public void ByteFormatterFormatsRatesWithDashForNullAndBinaryUnitsOtherwise()
    {
        Assert.AreEqual("—", ByteFormatter.FormatRate(null));
        Assert.AreEqual("0 B/s", ByteFormatter.FormatRate(0));
        Assert.AreEqual("512 B/s", ByteFormatter.FormatRate(512));
        Assert.AreEqual("1.5 KB/s", ByteFormatter.FormatRate(1536));

        var mbRate = ByteFormatter.FormatRate(2.5 * ByteFormatter.OneMiB);
        Assert.IsTrue(mbRate.StartsWith("2.5", StringComparison.Ordinal) && mbRate.EndsWith(" MB/s", StringComparison.Ordinal), mbRate);
    }

    [TestMethod]
    public void ByteFormatterFormatsSuiteGlanceDiskInDecimalGigabytes()
    {
        Assert.AreEqual("412.6 GB", ByteFormatter.FormatSuiteGlanceDisk(412_600_000_000L));
        Assert.AreEqual("0.0 GB", ByteFormatter.FormatSuiteGlanceDisk(0L));
        Assert.AreEqual("10.0 GB", ByteFormatter.FormatSuiteGlanceDisk(10_000_000_000L));
    }

    [TestMethod]
    public void EvaluateMemoryPressureHonorsLowMemorySignalAnd80And90PercentThresholds()
    {
        // LowMemoryResourceNotification signaled -> always Critical
        Assert.AreEqual(
            MemoryPressureLevel.Critical,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 200, memoryTotalBytes: 1000, commitRatio: 0.20, lowMemoryResourceSignaled: true));

        // Physical used boundaries: 79.9% Normal, 80.0% Warning, 89.9% Warning, 90.0% Critical
        Assert.AreEqual(
            MemoryPressureLevel.Normal,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 799, memoryTotalBytes: 1000, commitRatio: 0.50, lowMemoryResourceSignaled: false));
        Assert.AreEqual(
            MemoryPressureLevel.Warning,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 800, memoryTotalBytes: 1000, commitRatio: 0.50, lowMemoryResourceSignaled: false));
        Assert.AreEqual(
            MemoryPressureLevel.Warning,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 899, memoryTotalBytes: 1000, commitRatio: 0.50, lowMemoryResourceSignaled: false));
        Assert.AreEqual(
            MemoryPressureLevel.Critical,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 900, memoryTotalBytes: 1000, commitRatio: 0.50, lowMemoryResourceSignaled: false));

        // Commit ratio boundaries: 0.799 Normal, 0.80 Warning, 0.899 Warning, 0.90 Critical
        Assert.AreEqual(
            MemoryPressureLevel.Normal,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 500, memoryTotalBytes: 1000, commitRatio: 0.799, lowMemoryResourceSignaled: false));
        Assert.AreEqual(
            MemoryPressureLevel.Warning,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 500, memoryTotalBytes: 1000, commitRatio: 0.80, lowMemoryResourceSignaled: false));
        Assert.AreEqual(
            MemoryPressureLevel.Warning,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 500, memoryTotalBytes: 1000, commitRatio: 0.899, lowMemoryResourceSignaled: false));
        Assert.AreEqual(
            MemoryPressureLevel.Critical,
            HealthEvaluator.EvaluateMemoryPressure(memoryUsedBytes: 500, memoryTotalBytes: 1000, commitRatio: 0.90, lowMemoryResourceSignaled: false));
    }

    [TestMethod]
    public void EvaluateThermalFromKelvinMaps70And80And90CelsiusBoundaries()
    {
        var missing = HealthEvaluator.EvaluateThermalFromKelvin(null, out var missingCelsius);
        Assert.AreEqual(ThermalLevel.Nominal, missing);
        Assert.IsNull(missingCelsius);

        var nominal = HealthEvaluator.EvaluateThermalFromKelvin(343.05, out var nominalC);
        Assert.AreEqual(ThermalLevel.Nominal, nominal);
        Assert.IsNotNull(nominalC);
        Assert.AreEqual(69.9, nominalC.Value, 0.05);

        var fairLow = HealthEvaluator.EvaluateThermalFromKelvin(343.15, out var fairC);
        Assert.AreEqual(ThermalLevel.Fair, fairLow);
        Assert.IsNotNull(fairC);
        Assert.AreEqual(70.0, fairC.Value, 0.05);

        var fairHigh = HealthEvaluator.EvaluateThermalFromKelvin(353.05, out _);
        Assert.AreEqual(ThermalLevel.Fair, fairHigh);

        var seriousLow = HealthEvaluator.EvaluateThermalFromKelvin(353.15, out var seriousC);
        Assert.AreEqual(ThermalLevel.Serious, seriousLow);
        Assert.IsNotNull(seriousC);
        Assert.AreEqual(80.0, seriousC.Value, 0.05);

        var seriousHigh = HealthEvaluator.EvaluateThermalFromKelvin(363.05, out _);
        Assert.AreEqual(ThermalLevel.Serious, seriousHigh);

        var critical = HealthEvaluator.EvaluateThermalFromKelvin(363.15, out var criticalC);
        Assert.AreEqual(ThermalLevel.Critical, critical);
        Assert.IsNotNull(criticalC);
        Assert.AreEqual(90.0, criticalC.Value, 0.05);
    }

    [TestMethod]
    public void EvaluateHealthComputesAllFourChipsAccurately()
    {
        // All Great when pressure normal, swap < 1 GiB, CPU < 40%, disk >= 50 GiB, thermal nominal
        var allGreat = HealthEvaluator.EvaluateHealth(
            MemoryPressureLevel.Normal,
            swapUsedBytes: ByteFormatter.OneGiB - 1,
            cpuLoadPercent: 39.9,
            freeDiskBytes: 50L * ByteFormatter.OneGiB,
            ThermalLevel.Nominal,
            hasThermalSensor: true);

        Assert.AreEqual(HealthGrade.Great, allGreat.MemoryHeadroom);
        Assert.AreEqual(HealthGrade.Great, allGreat.CpuHeadroom);
        Assert.AreEqual(HealthGrade.Great, allGreat.DiskSpace);
        Assert.AreEqual(HealthGrade.Great, allGreat.Thermal);
        Assert.IsTrue(allGreat.HasThermalSensor);

        // Good grades: swap >= 1 GiB, CPU 40..69.9%, Disk 20..49.9 GiB, Thermal Fair
        var allGood = HealthEvaluator.EvaluateHealth(
            MemoryPressureLevel.Normal,
            swapUsedBytes: ByteFormatter.OneGiB,
            cpuLoadPercent: 40.0,
            freeDiskBytes: 20L * ByteFormatter.OneGiB,
            ThermalLevel.Fair,
            hasThermalSensor: true);

        Assert.AreEqual(HealthGrade.Good, allGood.MemoryHeadroom);
        Assert.AreEqual(HealthGrade.Good, allGood.CpuHeadroom);
        Assert.AreEqual(HealthGrade.Good, allGood.DiskSpace);
        Assert.AreEqual(HealthGrade.Good, allGood.Thermal);

        // Fair grades: Warning pressure, CPU 70..89.9%, Disk 10..19.9 GiB, Thermal Serious
        var allFair = HealthEvaluator.EvaluateHealth(
            MemoryPressureLevel.Warning,
            swapUsedBytes: 0,
            cpuLoadPercent: 70.0,
            freeDiskBytes: 10L * ByteFormatter.OneGiB,
            ThermalLevel.Serious,
            hasThermalSensor: true);

        Assert.AreEqual(HealthGrade.Fair, allFair.MemoryHeadroom);
        Assert.AreEqual(HealthGrade.Fair, allFair.CpuHeadroom);
        Assert.AreEqual(HealthGrade.Fair, allFair.DiskSpace);
        Assert.AreEqual(HealthGrade.Fair, allFair.Thermal);

        // Poor grades: Critical pressure, CPU >= 90%, Disk < 10 GiB, Thermal Critical
        var allPoor = HealthEvaluator.EvaluateHealth(
            MemoryPressureLevel.Critical,
            swapUsedBytes: 0,
            cpuLoadPercent: 90.0,
            freeDiskBytes: (10L * ByteFormatter.OneGiB) - 1,
            ThermalLevel.Critical,
            hasThermalSensor: true);

        Assert.AreEqual(HealthGrade.Poor, allPoor.MemoryHeadroom);
        Assert.AreEqual(HealthGrade.Poor, allPoor.CpuHeadroom);
        Assert.AreEqual(HealthGrade.Poor, allPoor.DiskSpace);
        Assert.AreEqual(HealthGrade.Poor, allPoor.Thermal);

        // Missing thermal sensor keeps Thermal chip at Great (nominal)
        var noSensor = HealthEvaluator.EvaluateHealth(
            MemoryPressureLevel.Normal,
            swapUsedBytes: 0,
            cpuLoadPercent: null,
            freeDiskBytes: 100L * ByteFormatter.OneGiB,
            ThermalLevel.Nominal,
            hasThermalSensor: false);

        Assert.AreEqual(HealthGrade.Great, noSensor.Thermal);
        Assert.IsFalse(noSensor.HasThermalSensor);
    }

    [TestMethod]
    public void MetricHistoryBufferRetainsFiveMinutesAndPrunesOlderPoints()
    {
        var buffer = new MetricHistoryBuffer(TimeSpan.FromMinutes(5));
        var t0 = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

        buffer.Add(new MetricHistoryPoint(t0, 4L * ByteFormatter.OneGiB, 10.0, 1000, 2000));
        buffer.Add(new MetricHistoryPoint(t0.AddMinutes(2), 5L * ByteFormatter.OneGiB, 20.0, 3000, 4000));
        buffer.Add(new MetricHistoryPoint(t0.AddMinutes(5), 6L * ByteFormatter.OneGiB, 30.0, 5000, 6000));
        Assert.AreEqual(3, buffer.Points.Count);

        // Adding a point at t0 + 5m02s prunes the t0 point
        buffer.Add(new MetricHistoryPoint(t0.AddMinutes(5).AddSeconds(2), 6L * ByteFormatter.OneGiB, 35.0, 100, 200));
        Assert.AreEqual(3, buffer.Points.Count);
        Assert.AreEqual(t0.AddMinutes(2), buffer.Points[0].TimestampUtc);

        buffer.Clear();
        Assert.AreEqual(0, buffer.Points.Count);
    }

    [TestMethod]
    public void MonitorSamplerResolvesIntervalAndSuppressesRatesOnFirstSample()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(2), MonitorSampler.ResolveSamplingInterval(anySurfaceVisible: true, backgroundAlertsEnabled: false));
        Assert.AreEqual(TimeSpan.FromSeconds(2), MonitorSampler.ResolveSamplingInterval(anySurfaceVisible: false, backgroundAlertsEnabled: true));
        Assert.AreEqual(TimeSpan.FromSeconds(2), MonitorSampler.ResolveSamplingInterval(anySurfaceVisible: true, backgroundAlertsEnabled: true));
        Assert.AreEqual(TimeSpan.FromSeconds(10), MonitorSampler.ResolveSamplingInterval(anySurfaceVisible: false, backgroundAlertsEnabled: false));

        var t0 = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);
        var fakeMetrics = new FakeSystemMetricsReader(t0);
        var fakeWindows = new FakeWindowEnumerator();
        int sampleCallCount = 0;

        using var sampler = new MonitorSampler(
            fakeMetrics,
            fakeWindows,
            currentOptimerProcessId: 9999,
            processSampleProvider: () =>
            {
                sampleCallCount++;
                var proc = ProcessRecord.Readable(
                    new ProcessIdentity(100, 1000),
                    parentProcessId: null,
                    name: "app.exe",
                    sessionId: 1,
                    ownerSid: "S-1-5-21-1",
                    executablePath: @"C:\Program Files\Acme\app.exe",
                    workingDirectory: @"C:\Program Files\Acme",
                    commandLine: @"""C:\Program Files\Acme\app.exe""",
                    arguments: [@"C:\Program Files\Acme\app.exe"],
                    usage: new ProcessCounters(200 * ByteFormatter.OneMiB, sampleCallCount * 100_000_000L, 1000, 2000));

                var sampled = sampleCallCount == 1
                    ? new SampledProcess(proc, deltas: null, cpuPercent: null, bytesReadPerSecond: null, bytesWrittenPerSecond: null)
                    : new SampledProcess(
                        proc,
                        new UsageDeltas(2_000_000_000L, 100_000_000L, 2000, 4000),
                        cpuPercent: 5.0,
                        bytesReadPerSecond: 1000.0,
                        bytesWrittenPerSecond: 2000.0);

                return new ProcessSample([sampled], [proc], unreadableProcessCount: 42, timestampNanoseconds: sampleCallCount * 2_000_000_000L);
            });

        var first = sampler.TakeSample();
        Assert.IsTrue(first.IsFirstSample);
        Assert.IsNull(first.System.CpuLoadPercent);
        Assert.IsNull(first.System.DiskReadBytesPerSecond);
        Assert.IsNull(first.System.DiskWriteBytesPerSecond);
        Assert.AreEqual(42, first.UnreadableProcessCount);
        Assert.AreEqual(1, first.AppGroupsByMemory.Count);
        Assert.IsNull(first.AppGroupsByMemory[0].TotalCpuPercent);
        Assert.IsNull(first.AppGroupsByMemory[0].TotalIoBytesPerSecond);

        var second = sampler.TakeSample();
        Assert.IsFalse(second.IsFirstSample);
        Assert.IsNotNull(second.System.CpuLoadPercent);
        Assert.IsNotNull(second.System.DiskReadBytesPerSecond);
        Assert.IsNotNull(second.System.DiskWriteBytesPerSecond);
        Assert.IsNotNull(second.AppGroupsByMemory[0].TotalCpuPercent);
        Assert.IsNotNull(second.AppGroupsByMemory[0].TotalIoBytesPerSecond);
        Assert.IsTrue(sampler.History.Points.Count >= 1);

        int beforeGlanceCalls = sampleCallCount;
        var glance = sampler.TakeGlance();
        Assert.AreEqual(beforeGlanceCalls, sampleCallCount, "TakeGlance must not walk processes.");
        Assert.AreEqual(8L * ByteFormatter.OneGiB, glance.MemoryUsedBytes);
    }

    [TestMethod]
    public void FloatingLayoutPlacesInitialAndExpandedWindowWithinWorkArea()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        int collapsedW = FloatingLayout.CollapsedWidth;
        int collapsedH = FloatingLayout.CollapsedHeight;

        // First launch (no saved top-left): 16 DIP from top-right of primary work area
        var initial = FloatingLayout.ResolveInitialPosition(primary, [primary], savedTopLeft: null, collapsedW, collapsedH);
        Assert.AreEqual(1920 - collapsedW - 16, initial.X);
        Assert.AreEqual(16, initial.Y);

        // Saved top-left still visible on screen -> reused
        var reused = FloatingLayout.ResolveInitialPosition(primary, [primary], savedTopLeft: (200, 120), collapsedW, collapsedH);
        Assert.AreEqual(200, reused.X);
        Assert.AreEqual(120, reused.Y);

        // Saved top-left completely off-screen -> falls back to 16 DIP from top-right of primary
        var offscreen = FloatingLayout.ResolveInitialPosition(primary, [primary], savedTopLeft: (-5000, -5000), collapsedW, collapsedH);
        Assert.AreEqual(1920 - collapsedW - 16, offscreen.X);
        Assert.AreEqual(16, offscreen.Y);

        // Expanding when far from right/bottom edge keeps top-left
        var expandedMid = FloatingLayout.ResolveExpandedPosition(primary, 300, 100);
        Assert.AreEqual(300, expandedMid.X);
        Assert.AreEqual(100, expandedMid.Y);

        // Expanding near right and bottom edges grows away from those edges so the expanded 340x500 window stays on screen
        var expandedEdge = FloatingLayout.ResolveExpandedPosition(primary, 1920 - collapsedW - 16, 1040 - collapsedH - 16);
        Assert.IsTrue(expandedEdge.X + FloatingLayout.ExpandedWidth <= primary.Right);
        Assert.IsTrue(expandedEdge.Y + FloatingLayout.ExpandedHeight <= primary.Bottom);
        Assert.IsTrue(expandedEdge.X >= primary.X);
        Assert.IsTrue(expandedEdge.Y >= primary.Y);
    }

    [TestMethod]
    public void SuiteGlanceWriterOmitsCpuOnFirstSampleAndWritesAtomicJson()
    {
        using var temp = new TempTestDirectory("optimer-glance");
        var writer = new SuiteGlanceWriter(temp.RootPath);
        var now = new DateTimeOffset(2026, 10, 24, 15, 0, 0, TimeSpan.Zero);

        var firstMetrics = new SystemMetrics(
            TimestampUtc: now,
            MemoryUsedBytes: 8L * ByteFormatter.OneGiB,
            MemoryTotalBytes: 16L * ByteFormatter.OneGiB,
            CommitRatio: 0.45,
            LowMemoryNotificationSignaled: false,
            MemoryPressure: MemoryPressureLevel.Normal,
            SwapUsedBytes: 0,
            CpuLoadPercent: null,
            GpuUtilizationPercent: null,
            DiskReadBytesPerSecond: null,
            DiskWriteBytesPerSecond: null,
            FreeDiskBytes: 412_600_000_000L,
            TotalDiskBytes: 1_000_000_000_000L,
            ThermalState: ThermalLevel.Nominal,
            ThermalCelsius: null,
            HasThermalSensor: false);

        var firstRecord = SuiteGlanceWriter.BuildRecord(firstMetrics, now);
        Assert.AreEqual("optimer", firstRecord.AppId);
        Assert.AreEqual("ok", firstRecord.Level);
        Assert.AreEqual(2, firstRecord.Metrics.Count);
        Assert.AreEqual("mem", firstRecord.Metrics[0].Id);
        Assert.AreEqual("50", firstRecord.Metrics[0].Value);
        Assert.AreEqual("disk", firstRecord.Metrics[1].Id);
        Assert.AreEqual("412.6", firstRecord.Metrics[1].Value);

        var secondMetrics = firstMetrics with
        {
            MemoryPressure = MemoryPressureLevel.Critical,
            CpuLoadPercent = 34.4
        };

        writer.WriteGlance(secondMetrics, now.AddSeconds(2));
        Assert.IsTrue(File.Exists(writer.GlanceFilePath));
        var json = File.ReadAllText(writer.GlanceFilePath);
        using var doc = JsonDocument.Parse(json);
        Assert.IsTrue(json.Contains("alert", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(json.Contains("cpu", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(json.Contains("412.6", StringComparison.Ordinal));
    }

    [TestMethod]
    [TestCategory("Console")]
    public void RealSystemMetricsReaderReadsValidWin32AndPdhMetricsInConsoleSession()
    {
        using var reader = new SystemMetricsReader();

        var first = reader.ReadSystemMetrics(isFirstSample: true);
        Assert.IsTrue(first.MemoryTotalBytes > 0);
        Assert.IsTrue(first.MemoryUsedBytes > 0 && first.MemoryUsedBytes <= first.MemoryTotalBytes);
        Assert.IsTrue(first.TotalDiskBytes > 0);
        Assert.IsTrue(first.FreeDiskBytes > 0 && first.FreeDiskBytes <= first.TotalDiskBytes);
        Assert.IsNull(first.CpuLoadPercent);
        Assert.IsNull(first.DiskReadBytesPerSecond);
        Assert.IsNull(first.DiskWriteBytesPerSecond);

        System.Threading.Thread.Sleep(250);
        var second = reader.ReadSystemMetrics(isFirstSample: false);
        Assert.IsNotNull(second.CpuLoadPercent);
        Assert.IsTrue(second.CpuLoadPercent.Value is >= 0.0 and <= 100.0, $"Unexpected CPU load: {second.CpuLoadPercent}");
        Assert.IsNotNull(second.DiskReadBytesPerSecond);
        Assert.IsNotNull(second.DiskWriteBytesPerSecond);
    }

    private sealed class FakeSystemMetricsReader : ISystemMetricsReader
    {
        private DateTimeOffset _now;

        public FakeSystemMetricsReader(DateTimeOffset start) => _now = start;

        public SystemMetrics ReadSystemMetrics(bool isFirstSample, double? fallbackProcessIoBytesPerSec = null)
        {
            _now = _now.AddSeconds(2);
            return new SystemMetrics(
                TimestampUtc: _now,
                MemoryUsedBytes: 8L * ByteFormatter.OneGiB,
                MemoryTotalBytes: 16L * ByteFormatter.OneGiB,
                CommitRatio: 0.50,
                LowMemoryNotificationSignaled: false,
                MemoryPressure: MemoryPressureLevel.Normal,
                SwapUsedBytes: 0,
                CpuLoadPercent: isFirstSample ? null : 22.5,
                GpuUtilizationPercent: isFirstSample ? null : 12.0,
                DiskReadBytesPerSecond: isFirstSample ? null : (fallbackProcessIoBytesPerSec ?? 4096.0),
                DiskWriteBytesPerSecond: isFirstSample ? null : 2048.0,
                FreeDiskBytes: 120L * ByteFormatter.OneGiB,
                TotalDiskBytes: 500L * ByteFormatter.OneGiB,
                ThermalState: ThermalLevel.Nominal,
                ThermalCelsius: null,
                HasThermalSensor: false);
        }
    }

    private sealed class FakeWindowEnumerator : IWindowEnumerator
    {
        public IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows() => [new VisibleWindowInfo(101, 100)];
    }
}
