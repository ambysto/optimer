using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Ambysto.Optimer.Core.Units;

namespace Ambysto.Optimer.Core.Monitor;

public sealed record SuiteGlanceMetric(string Id, string Label, string Value, string Unit, string Level);

public sealed record SuiteGlanceRecord(
    string AppId,
    DateTimeOffset UpdatedAtUtc,
    string Level,
    IReadOnlyList<SuiteGlanceMetric> Metrics);

public sealed class SuiteGlanceWriter
{
    public const string GlanceFileName = "optimer.glance.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _suiteFolderPath;

    public SuiteGlanceWriter(string suiteFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suiteFolderPath);
        _suiteFolderPath = suiteFolderPath;
        GlanceFilePath = Path.Combine(suiteFolderPath, GlanceFileName);
    }

    public string GlanceFilePath { get; }

    public static SuiteGlanceRecord BuildRecord(SystemMetrics metrics, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        var memLevel = metrics.MemoryPressure switch
        {
            MemoryPressureLevel.Critical => "alert",
            MemoryPressureLevel.Warning => "warn",
            _ => "ok"
        };

        var memPercent = metrics.MemoryTotalBytes > 0
            ? (int)Math.Round(100.0 * metrics.MemoryUsedBytes / metrics.MemoryTotalBytes)
            : 0;

        var list = new List<SuiteGlanceMetric>
        {
            new("mem", "Memory", memPercent.ToString(CultureInfo.InvariantCulture), "%", memLevel)
        };

        if (metrics.CpuLoadPercent is double cpu)
        {
            var cpuLevel = cpu >= 90.0 ? "alert" : (cpu >= 70.0 ? "warn" : "ok");
            list.Add(new SuiteGlanceMetric(
                "cpu",
                "CPU",
                Math.Round(cpu).ToString(CultureInfo.InvariantCulture),
                "%",
                cpuLevel));
        }

        var diskLevel = metrics.FreeDiskBytes < ByteFormatter.TenGiB
            ? "alert"
            : (metrics.FreeDiskBytes < 20L * ByteFormatter.OneGiB ? "warn" : "ok");
        var diskValue = (Math.Max(0L, metrics.FreeDiskBytes) / 1_000_000_000.0).ToString("F1", CultureInfo.InvariantCulture);
        list.Add(new SuiteGlanceMetric("disk", "Free Disk", diskValue, "GB", diskLevel));

        var overallLevel = list.Any(m => m.Level == "alert")
            ? "alert"
            : (list.Any(m => m.Level == "warn") ? "warn" : "ok");

        return new SuiteGlanceRecord("optimer", nowUtc, overallLevel, list);
    }

    public void WriteGlance(SystemMetrics metrics, DateTimeOffset nowUtc)
    {
        var record = BuildRecord(metrics, nowUtc);
        Directory.CreateDirectory(_suiteFolderPath);
        var json = JsonSerializer.Serialize(record, JsonOptions);
        var tempPath = GlanceFilePath + ".tmp";
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, GlanceFilePath, overwrite: true);
    }
}
