using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Ambysto.Optimer.Core.Monitor;

public interface ISystemMetricsReader
{
    SystemMetrics ReadSystemMetrics(bool isFirstSample, double? fallbackProcessIoBytesPerSec = null);
}

public sealed partial class SystemMetricsReader : ISystemMetricsReader, IDisposable
{
    private const int LowMemoryResourceNotification = 0;
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    private readonly string _profileVolumePath;
    private nint _lowMemoryHandle;
    private nint _pdhQuery;
    private nint _diskReadCounter;
    private nint _diskWriteCounter;
    private nint _gpuCounter;
    private nint _thermalCounter;
    private ulong _prevIdleTicks;
    private ulong _prevKernelTicks;
    private ulong _prevUserTicks;
    private bool _hasPrevCpuTimes;
    private bool _disposed;

    public SystemMetricsReader(string? profileVolumePath = null)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaultRoot = Path.GetPathRoot(userProfile);
        _profileVolumePath = string.IsNullOrWhiteSpace(profileVolumePath)
            ? (string.IsNullOrWhiteSpace(defaultRoot) ? @"C:\" : defaultRoot)
            : profileVolumePath;

        _lowMemoryHandle = CreateMemoryResourceNotification(LowMemoryResourceNotification);
        InitializePdh();
    }

    public SystemMetrics ReadSystemMetrics(bool isFirstSample, double? fallbackProcessIoBytesPerSec = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var now = DateTimeOffset.UtcNow;

        // 1. Physical memory + commit ratio
        var memStatus = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        long totalPhys = 0;
        long usedPhys = 0;
        if (GlobalMemoryStatusEx(ref memStatus))
        {
            totalPhys = unchecked((long)memStatus.TotalPhys);
            var availPhys = unchecked((long)memStatus.AvailPhys);
            usedPhys = Math.Max(0L, totalPhys - availPhys);
        }

        double commitRatio = 0.0;
        long pageSize = 4096;
        var perfInfo = new PerformanceInformation { Size = (uint)Marshal.SizeOf<PerformanceInformation>() };
        if (GetPerformanceInfo(ref perfInfo, perfInfo.Size))
        {
            pageSize = Math.Max(1L, (long)perfInfo.PageSize);
            if (perfInfo.CommitLimit > 0)
            {
                commitRatio = (double)perfInfo.CommitTotal / perfInfo.CommitLimit;
            }
        }

        bool lowMemSignaled = false;
        if (_lowMemoryHandle != 0 && QueryMemoryResourceNotification(_lowMemoryHandle, out var state))
        {
            lowMemSignaled = state;
        }

        var pressure = HealthEvaluator.EvaluateMemoryPressure(usedPhys, totalPhys, commitRatio, lowMemSignaled);

        // 2. Swap used via EnumPageFilesW
        long swapUsedBytes = ReadSwapUsedBytes(pageSize);

        // 3. CPU load via GetSystemTimes
        double? cpuPercent = ReadCpuLoadPercent(isFirstSample);

        // 4. Profile volume free/total disk space
        long freeDiskBytes = 0;
        long totalDiskBytes = 0;
        if (GetDiskFreeSpaceExW(_profileVolumePath, out var freeAvail, out var totalBytes, out _))
        {
            freeDiskBytes = unchecked((long)freeAvail);
            totalDiskBytes = unchecked((long)totalBytes);
        }

        // 5. PDH counters (disk read/write, GPU, thermal)
        double? diskReadPerSec = null;
        double? diskWritePerSec = null;
        double? gpuPercent = null;
        double? maxKelvin = null;

        if (_pdhQuery != 0 && PdhCollectQueryData(_pdhQuery) == 0)
        {
            if (!isFirstSample)
            {
                diskReadPerSec = TryReadCounterDouble(_diskReadCounter) ?? (fallbackProcessIoBytesPerSec ?? 0.0);
                diskWritePerSec = TryReadCounterDouble(_diskWriteCounter) ?? 0.0;
                gpuPercent = TryReadCounterArraySum(_gpuCounter, clampMax: 100.0);
            }

            maxKelvin = TryReadCounterArrayMax(_thermalCounter);
        }
        else if (!isFirstSample)
        {
            diskReadPerSec = fallbackProcessIoBytesPerSec ?? 0.0;
            diskWritePerSec = 0.0;
        }

        var thermalState = HealthEvaluator.EvaluateThermalFromKelvin(maxKelvin, out var thermalCelsius);
        bool hasThermalSensor = maxKelvin is > 0.0;

        return new SystemMetrics(
            TimestampUtc: now,
            MemoryUsedBytes: usedPhys,
            MemoryTotalBytes: totalPhys,
            CommitRatio: commitRatio,
            LowMemoryNotificationSignaled: lowMemSignaled,
            MemoryPressure: pressure,
            SwapUsedBytes: swapUsedBytes,
            CpuLoadPercent: cpuPercent,
            GpuUtilizationPercent: gpuPercent,
            DiskReadBytesPerSecond: diskReadPerSec,
            DiskWriteBytesPerSecond: diskWritePerSec,
            FreeDiskBytes: freeDiskBytes,
            TotalDiskBytes: totalDiskBytes,
            ThermalState: thermalState,
            ThermalCelsius: thermalCelsius,
            HasThermalSensor: hasThermalSensor);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_pdhQuery != 0)
        {
            _ = PdhCloseQuery(_pdhQuery);
            _pdhQuery = 0;
        }

        if (_lowMemoryHandle != 0)
        {
            _ = CloseHandle(_lowMemoryHandle);
            _lowMemoryHandle = 0;
        }
    }

    private void InitializePdh()
    {
        if (PdhOpenQueryW(0, 0, out _pdhQuery) != 0 || _pdhQuery == 0)
        {
            _pdhQuery = 0;
            return;
        }

        _ = PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", 0, out _diskReadCounter);
        _ = PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", 0, out _diskWriteCounter);
        _ = PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*)\Utilization Percentage", 0, out _gpuCounter);
        _ = PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\Temperature", 0, out _thermalCounter);
    }

    private double? ReadCpuLoadPercent(bool isFirstSample)
    {
        if (!GetSystemTimes(out var idleFileTime, out var kernelFileTime, out var userFileTime))
        {
            return isFirstSample ? null : 0.0;
        }

        ulong idle = ToUInt64(idleFileTime);
        ulong kernel = ToUInt64(kernelFileTime);
        ulong user = ToUInt64(userFileTime);

        if (isFirstSample || !_hasPrevCpuTimes)
        {
            _prevIdleTicks = idle;
            _prevKernelTicks = kernel;
            _prevUserTicks = user;
            _hasPrevCpuTimes = true;
            return null;
        }

        ulong deltaIdle = idle >= _prevIdleTicks ? idle - _prevIdleTicks : 0UL;
        ulong deltaKernel = kernel >= _prevKernelTicks ? kernel - _prevKernelTicks : 0UL;
        ulong deltaUser = user >= _prevUserTicks ? user - _prevUserTicks : 0UL;

        _prevIdleTicks = idle;
        _prevKernelTicks = kernel;
        _prevUserTicks = user;

        ulong totalSystem = deltaKernel + deltaUser;
        if (totalSystem == 0 || totalSystem < deltaIdle)
        {
            return 0.0;
        }

        double busy = totalSystem - deltaIdle;
        return Math.Clamp(100.0 * busy / totalSystem, 0.0, 100.0);
    }

    private static long ReadSwapUsedBytes(long pageSize)
    {
        long totalPagesUsed = 0;
        _ = EnumPageFilesW((_, ref info, _) =>
        {
            totalPagesUsed += (long)info.CurrentUsage;
            return true;
        }, 0);

        return Math.Max(0L, totalPagesUsed * pageSize);
    }

    private static double? TryReadCounterDouble(nint counter)
    {
        if (counter == 0)
        {
            return null;
        }

        if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out var val) == 0 && val.CStatus == 0)
        {
            return Math.Max(0.0, val.DoubleValue);
        }

        return null;
    }

    private static double? TryReadCounterArraySum(nint counter, double clampMax)
    {
        var values = ReadCounterArrayValues(counter);
        if (values is null)
        {
            return null;
        }

        double sum = 0.0;
        foreach (var v in values)
        {
            if (v > 0.0)
            {
                sum += v;
            }
        }

        return Math.Clamp(sum, 0.0, clampMax);
    }

    private static double? TryReadCounterArrayMax(nint counter)
    {
        var values = ReadCounterArrayValues(counter);
        if (values is null || values.Length == 0)
        {
            return null;
        }

        double max = 0.0;
        foreach (var v in values)
        {
            if (v > max)
            {
                max = v;
            }
        }

        return max > 0.0 ? max : null;
    }

    private static double[]? ReadCounterArrayValues(nint counter)
    {
        if (counter == 0)
        {
            return null;
        }

        uint bufferSize = 0;
        uint itemCount = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, ref itemCount, 0);
        if (status != PdhMoreData || bufferSize == 0 || itemCount == 0)
        {
            return null;
        }

        nint buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, ref itemCount, buffer);
            if (status != 0 || itemCount == 0)
            {
                return null;
            }

            int itemSize = Marshal.SizeOf<PdhFmtCounterValueItem>();
            var results = new double[itemCount];
            for (int i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(buffer + (i * itemSize));
                results[i] = item.FmtValue.CStatus == 0 ? item.FmtValue.DoubleValue : 0.0;
            }

            return results;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static ulong ToUInt64(FileTime ft) => ((ulong)ft.HighDateTime << 32) | ft.LowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumPageFileInformation
    {
        public uint Size;
        public uint Reserved;
        public nuint TotalSize;
        public nuint TotalInUse;
        public nuint PeakUsage;
        public nuint CurrentUsage => TotalInUse;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)]
        public uint CStatus;

        [FieldOffset(8)]
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public nint NamePtr;
        public PdhFmtCounterValue FmtValue;
    }

    private delegate bool EnumPageFilesProc(nint context, ref EnumPageFileInformation pageFileInfo, nint filename);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [LibraryImport("psapi.dll", EntryPoint = "GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPerformanceInfo(ref PerformanceInformation pPerformanceInformation, uint cb);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateMemoryResourceNotification(int notificationType);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryMemoryResourceNotification(nint resourceNotificationHandle, [MarshalAs(UnmanagedType.Bool)] out bool resourceState);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("psapi.dll", EntryPoint = "EnumPageFilesW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumPageFilesW(EnumPageFilesProc pCallBackRoutine, nint pContext);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW")]
    private static partial uint PdhOpenQueryW(nint szDataSource, nint dwUserData, out nint phQuery);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nint dwUserData, out nint phCounter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint hQuery);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterValue(nint hCounter, uint dwFormat, out uint lpdwType, out PdhFmtCounterValue pValue);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterArrayW(nint hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, nint itemBuffer);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint hQuery);
}
