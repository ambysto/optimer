using System;
using Ambysto.Optimer.Core.Units;

namespace Ambysto.Optimer.Core.Monitor;

public static class HealthEvaluator
{
    public static MemoryPressureLevel EvaluateMemoryPressure(
        long memoryUsedBytes,
        long memoryTotalBytes,
        double commitRatio,
        bool lowMemoryResourceSignaled)
    {
        if (lowMemoryResourceSignaled)
        {
            return MemoryPressureLevel.Critical;
        }

        var physicalRatio = memoryTotalBytes > 0
            ? (double)memoryUsedBytes / memoryTotalBytes
            : 0.0;

        if (physicalRatio >= 0.90 || commitRatio >= 0.90)
        {
            return MemoryPressureLevel.Critical;
        }

        if (physicalRatio >= 0.80 || commitRatio >= 0.80)
        {
            return MemoryPressureLevel.Warning;
        }

        return MemoryPressureLevel.Normal;
    }

    public static ThermalLevel EvaluateThermalFromKelvin(double? maxKelvin, out double? celsius)
    {
        if (maxKelvin is not double kelvin || kelvin <= 0.0)
        {
            celsius = null;
            return ThermalLevel.Nominal;
        }

        var tempCelsius = kelvin - 273.15;
        celsius = tempCelsius;

        if (tempCelsius >= 90.0)
        {
            return ThermalLevel.Critical;
        }

        if (tempCelsius >= 80.0)
        {
            return ThermalLevel.Serious;
        }

        if (tempCelsius >= 70.0)
        {
            return ThermalLevel.Fair;
        }

        return ThermalLevel.Nominal;
    }

    public static HealthRatings EvaluateHealth(
        MemoryPressureLevel memoryPressure,
        long swapUsedBytes,
        double? cpuLoadPercent,
        long freeDiskBytes,
        ThermalLevel thermalState,
        bool hasThermalSensor)
    {
        var memoryGrade = memoryPressure switch
        {
            MemoryPressureLevel.Critical => HealthGrade.Poor,
            MemoryPressureLevel.Warning => HealthGrade.Fair,
            _ => swapUsedBytes >= ByteFormatter.OneGiB ? HealthGrade.Good : HealthGrade.Great
        };

        var cpuGrade = cpuLoadPercent switch
        {
            null => HealthGrade.Great,
            >= 90.0 => HealthGrade.Poor,
            >= 70.0 => HealthGrade.Fair,
            >= 40.0 => HealthGrade.Good,
            _ => HealthGrade.Great
        };

        HealthGrade diskGrade;
        if (freeDiskBytes < ByteFormatter.TenGiB)
        {
            diskGrade = HealthGrade.Poor;
        }
        else if (freeDiskBytes < 20L * ByteFormatter.OneGiB)
        {
            diskGrade = HealthGrade.Fair;
        }
        else if (freeDiskBytes < 50L * ByteFormatter.OneGiB)
        {
            diskGrade = HealthGrade.Good;
        }
        else
        {
            diskGrade = HealthGrade.Great;
        }

        var thermalGrade = !hasThermalSensor
            ? HealthGrade.Great
            : thermalState switch
            {
                ThermalLevel.Critical => HealthGrade.Poor,
                ThermalLevel.Serious => HealthGrade.Fair,
                ThermalLevel.Fair => HealthGrade.Good,
                _ => HealthGrade.Great
            };

        return new HealthRatings(memoryGrade, cpuGrade, diskGrade, thermalGrade, hasThermalSensor);
    }
}
