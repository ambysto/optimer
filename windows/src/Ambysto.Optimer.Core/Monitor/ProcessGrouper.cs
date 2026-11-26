using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Ambysto.Kit.Processes;
using Ambysto.Optimer.Core.Units;

namespace Ambysto.Optimer.Core.Monitor;

public static class ProcessGrouper
{
    public static IReadOnlyList<AppGroupRow> GroupProcesses(
        ProcessSample sample,
        IReadOnlyList<VisibleWindowInfo> visibleWindows,
        int currentOptimerProcessId,
        Func<string, string?>? fileDescriptionLookup = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return GroupProcesses(
            sample.Processes,
            sample.AllProcesses,
            visibleWindows,
            currentOptimerProcessId,
            fileDescriptionLookup);
    }

    public static IReadOnlyList<AppGroupRow> GroupProcesses(
        IReadOnlyList<SampledProcess> processes,
        IReadOnlyList<ProcessRecord> allProcesses,
        IReadOnlyList<VisibleWindowInfo> visibleWindows,
        int currentOptimerProcessId,
        Func<string, string?>? fileDescriptionLookup = null)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(allProcesses);
        ArgumentNullException.ThrowIfNull(visibleWindows);

        var lookupDescription = fileDescriptionLookup ?? DefaultFileDescriptionLookup;

        var recordByPid = new Dictionary<int, ProcessRecord>();
        foreach (var rec in allProcesses)
        {
            recordByPid[rec.Identity.ProcessId] = rec;
        }

        foreach (var sampled in processes)
        {
            recordByPid[sampled.Process.Identity.ProcessId] = sampled.Process;
        }

        var visiblePids = visibleWindows.Select(w => w.ProcessId).ToHashSet();

        var buckets = new Dictionary<string, List<SampledProcess>>(StringComparer.OrdinalIgnoreCase);
        var representativeByGroupKey = new Dictionary<string, ProcessRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var sampled in processes)
        {
            var rootAncestor = FindHighestSameAppAncestor(sampled.Process, recordByPid);
            var groupKey = ResolveGroupKey(rootAncestor);

            if (!buckets.TryGetValue(groupKey, out var list))
            {
                list = [];
                buckets[groupKey] = list;
                representativeByGroupKey[groupKey] = rootAncestor;
            }
            else if (rootAncestor.Identity.ProcessId == representativeByGroupKey[groupKey].ParentProcessId
                || (visiblePids.Contains(rootAncestor.Identity.ProcessId) && !visiblePids.Contains(representativeByGroupKey[groupKey].Identity.ProcessId)))
            {
                representativeByGroupKey[groupKey] = rootAncestor;
            }

            list.Add(sampled);
        }

        var result = new List<AppGroupRow>(buckets.Count);

        foreach (var (groupKey, membersSampled) in buckets)
        {
            var representative = representativeByGroupKey[groupKey];
            var memberRows = new List<ProcessMemberRow>(membersSampled.Count);
            var heavyRows = new List<ProcessMemberRow>();

            long totalMemory = 0;
            double totalCpu = 0.0;
            bool hasCpu = false;
            double totalIo = 0.0;
            bool hasIo = false;
            bool anyProtected = false;
            bool anyVisibleWindow = false;

            foreach (var sp in membersSampled)
            {
                var rec = sp.Process;
                var pid = rec.Identity.ProcessId;
                var mem = rec.Usage?.MemoryBytes ?? 0L;
                totalMemory += mem;

                if (sp.CpuPercent is double cpu)
                {
                    totalCpu += cpu;
                    hasCpu = true;
                }

                double? ioPerSec = null;
                if (sp.BytesReadPerSecond is not null || sp.BytesWrittenPerSecond is not null)
                {
                    ioPerSec = (sp.BytesReadPerSecond ?? 0.0) + (sp.BytesWrittenPerSecond ?? 0.0);
                    totalIo += ioPerSec.Value;
                    hasIo = true;
                }

                string? parentName = null;
                if (rec.ParentProcessId is int parentPid && recordByPid.TryGetValue(parentPid, out var parentRec))
                {
                    parentName = parentRec.Name;
                }

                var exceedsEightGiB = mem > ByteFormatter.EightGiB;
                var memberRow = new ProcessMemberRow(
                    ProcessId: pid,
                    StartTimeTicks: rec.Identity.StartTimeTicks,
                    Name: rec.Name,
                    ExecutablePath: rec.ExecutablePath,
                    MemoryBytes: mem,
                    CpuPercent: sp.CpuPercent,
                    IoBytesPerSecond: ioPerSec,
                    ParentProcessId: rec.ParentProcessId,
                    ParentName: parentName,
                    ExceedsEightGiB: exceedsEightGiB);

                memberRows.Add(memberRow);
                if (exceedsEightGiB)
                {
                    heavyRows.Add(memberRow);
                }

                if (IsProtectedOrSystemProcess(pid, rec.Name, rec.ExecutablePath, currentOptimerProcessId))
                {
                    anyProtected = true;
                }

                if (visiblePids.Contains(pid))
                {
                    anyVisibleWindow = true;
                }
            }

            bool isGuiApp = !anyProtected && anyVisibleWindow;
            var displayName = ResolveDisplayName(representative, lookupDescription);

            result.Add(new AppGroupRow(
                GroupKey: groupKey,
                DisplayName: displayName,
                RepresentativeExecutablePath: representative.ExecutablePath,
                RepresentativeProcessId: representative.Identity.ProcessId,
                TotalMemoryBytes: totalMemory,
                TotalCpuPercent: hasCpu ? totalCpu : null,
                TotalIoBytesPerSecond: hasIo ? totalIo : null,
                IsGuiApp: isGuiApp,
                CanQuit: isGuiApp,
                Members: memberRows,
                HeavyProcessesOverEightGiB: heavyRows));
        }

        return result
            .OrderByDescending(g => g.TotalMemoryBytes)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool IsProtectedOrSystemProcess(
        int processId,
        string? processName,
        string? executablePath,
        int currentOptimerProcessId)
    {
        if (processId == currentOptimerProcessId)
        {
            return true;
        }

        if (string.Equals(processName, "explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        var fileName = Path.GetFileName(executablePath);
        if (string.Equals(fileName, "explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalized = executablePath.Replace('/', '\\');
        if (normalized.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\Windows\SystemApps\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\Windows\SysWOW64\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static ProcessRecord FindHighestSameAppAncestor(
        ProcessRecord current,
        Dictionary<int, ProcessRecord> recordByPid)
    {
        var currentDir = GetNormalizedDirectory(current.ExecutablePath);
        if (string.IsNullOrEmpty(currentDir))
        {
            return current;
        }

        var highest = current;
        var visited = new HashSet<int> { current.Identity.ProcessId };
        var cursor = current;

        while (cursor.ParentProcessId is int parentPid
            && visited.Add(parentPid)
            && recordByPid.TryGetValue(parentPid, out var parent)
            && parent.IsReadable)
        {
            var parentDir = GetNormalizedDirectory(parent.ExecutablePath);
            if (!string.IsNullOrEmpty(parentDir) && IsSameOrSubApplicationDirectory(currentDir, parentDir))
            {
                highest = parent;
                currentDir = parentDir;
            }

            cursor = parent;
        }

        return highest;
    }

    private static bool IsSameOrSubApplicationDirectory(string childDir, string parentDir)
    {
        if (string.Equals(childDir, parentDir, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return childDir.StartsWith(parentDir + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveGroupKey(ProcessRecord representative)
    {
        if (!string.IsNullOrWhiteSpace(representative.ExecutablePath))
        {
            var dir = GetNormalizedDirectory(representative.ExecutablePath);
            if (!string.IsNullOrEmpty(dir))
            {
                return $"{dir}\\{representative.Name}";
            }

            return representative.ExecutablePath;
        }

        return $"pid:{representative.Identity.ProcessId}:{representative.Name}";
    }

    private static string? GetNormalizedDirectory(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        var dir = Path.GetDirectoryName(executablePath.Replace('/', '\\'));
        return string.IsNullOrWhiteSpace(dir) ? null : dir.TrimEnd('\\');
    }

    private static string ResolveDisplayName(ProcessRecord representative, Func<string, string?> lookupDescription)
    {
        if (!string.IsNullOrWhiteSpace(representative.ExecutablePath))
        {
            var desc = lookupDescription(representative.ExecutablePath);
            if (!string.IsNullOrWhiteSpace(desc))
            {
                return desc.Trim();
            }
        }

        var baseName = Path.GetFileNameWithoutExtension(representative.ExecutablePath ?? representative.Name);
        if (LooksLikeVersionNumber(baseName))
        {
            if (representative.Arguments is { Count: > 0 } args && !string.IsNullOrWhiteSpace(args[0]))
            {
                var argName = Path.GetFileNameWithoutExtension(args[0].Trim('"'));
                if (!string.IsNullOrWhiteSpace(argName) && !LooksLikeVersionNumber(argName))
                {
                    return argName;
                }
            }

            if (!string.IsNullOrWhiteSpace(representative.ExecutablePath))
            {
                var dir = Path.GetDirectoryName(representative.ExecutablePath);
                var parentDirName = !string.IsNullOrEmpty(dir) ? Path.GetFileName(dir) : null;
                if (!string.IsNullOrEmpty(parentDirName)
                    && string.Equals(parentDirName, "versions", StringComparison.OrdinalIgnoreCase))
                {
                    var grandParent = Path.GetDirectoryName(dir);
                    var grandParentName = !string.IsNullOrEmpty(grandParent) ? Path.GetFileName(grandParent) : null;
                    if (!string.IsNullOrWhiteSpace(grandParentName))
                    {
                        return grandParentName;
                    }
                }
            }
        }

        return string.IsNullOrWhiteSpace(baseName) ? representative.Name : baseName;
    }

    private static bool LooksLikeVersionNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        bool hasDot = false;
        foreach (var ch in text)
        {
            if (ch == '.')
            {
                hasDot = true;
            }
            else if (!char.IsAsciiDigit(ch) && ch != '-' && ch != 'v' && ch != 'V')
            {
                return false;
            }
        }

        return hasDot;
    }

    private static string? DefaultFileDescriptionLookup(string executablePath)
    {
        try
        {
            if (!File.Exists(executablePath))
            {
                return null;
            }

            var info = FileVersionInfo.GetVersionInfo(executablePath);
            return string.IsNullOrWhiteSpace(info.FileDescription) ? null : info.FileDescription.Trim();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
