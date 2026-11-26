using System;
using System.Globalization;

namespace Ambysto.Optimer.Core.Units;

public static class ByteFormatter
{
    public const long OneKiB = 1024L;
    public const long OneMiB = 1024L * 1024L;
    public const long OneGiB = 1024L * 1024L * 1024L;
    public const long EightGiB = 8L * OneGiB;
    public const long TenGiB = 10L * OneGiB;

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        if (bytes < OneKiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        if (bytes < OneMiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)OneKiB:F1} KB");
        }

        if (bytes < OneGiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)OneMiB:F1} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)OneGiB:F1} GB");
    }

    public static string FormatRate(double? bytesPerSecond)
    {
        if (bytesPerSecond is null)
        {
            return "—";
        }

        var rate = Math.Max(0.0, bytesPerSecond.Value);
        if (rate < OneKiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(rate):F0} B/s");
        }

        if (rate < OneMiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{rate / OneKiB:F1} KB/s");
        }

        if (rate < OneGiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{rate / OneMiB:F1} MB/s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{rate / OneGiB:F1} GB/s");
    }

    public static string FormatSuiteGlanceDisk(long freeBytes)
    {
        var clamped = Math.Max(0L, freeBytes);
        return string.Create(CultureInfo.InvariantCulture, $"{clamped / 1_000_000_000.0:F1} GB");
    }
}
