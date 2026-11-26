using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public interface IDockerWslProcessChecker
{
    IReadOnlyList<string> GetRunningDockerOrWslProcesses();
}

public sealed class ApprovalScanner
{
    private const int MaxNodeModulesDepth = 6;
    private static readonly TimeSpan ActiveProjectWindow = TimeSpan.FromDays(30);

    private readonly CleanupCatalog _catalog;
    private readonly IInUseChecker _inUseChecker;
    private readonly IDockerWslProcessChecker _dockerWslProcessChecker;
    private readonly DuplicateInstallerScanner _duplicateScanner = new();

    public ApprovalScanner(
        CleanupCatalog catalog,
        InUseChecker inUseChecker,
        IDockerWslProcessChecker? dockerWslProcessChecker = null)
        : this(
            catalog,
            new Cleaner.InUseCheckerAdapter(inUseChecker ?? throw new ArgumentNullException(nameof(inUseChecker))),
            dockerWslProcessChecker)
    {
    }

    public ApprovalScanner(
        CleanupCatalog catalog,
        IInUseChecker inUseChecker,
        IDockerWslProcessChecker? dockerWslProcessChecker = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(inUseChecker);
        _catalog = catalog;
        _inUseChecker = inUseChecker;
        _dockerWslProcessChecker = dockerWslProcessChecker ?? new LiveDockerWslProcessChecker();
    }

    public ApprovalScanResult Scan(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var nodeModules = ScanNodeModules(now);
        var dockerWsl = ScanDockerWsl();
        var duplicateInstallers = _duplicateScanner.ScanDownloads(_catalog.DownloadsPath);

        return new ApprovalScanResult(nodeModules, dockerWsl, duplicateInstallers);
    }

    private List<NodeModulesItem> ScanNodeModules(DateTimeOffset nowUtc)
    {
        var results = new List<NodeModulesItem>();
        if (!Directory.Exists(_catalog.UserProfilePath) || DiskMeasurer.IsReparseOrCloudAttributes(_catalog.UserProfilePath))
        {
            return results;
        }

        var stack = new Stack<(string DirPath, int Depth)>();
        stack.Push((_catalog.UserProfilePath, 0));

        while (stack.Count > 0)
        {
            var (current, depth) = stack.Pop();
            if (depth >= MaxNodeModulesDepth)
            {
                continue;
            }

            foreach (var subDir in DiskMeasurer.EnumerateDirectoriesSafe(current))
            {
                int childDepth = depth + 1;
                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(subDir);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                if (DiskMeasurer.IsReparseOrCloudEntry(attrs))
                {
                    continue;
                }

                var dirName = Path.GetFileName(subDir);
                if ((attrs & FileAttributes.Hidden) != 0 || dirName.StartsWith('.'))
                {
                    continue;
                }

                if (string.Equals(dirName, "AppData", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dirName, "bin", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dirName, "obj", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dirName, "target", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dirName, "packages", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(dirName, "node_modules", StringComparison.OrdinalIgnoreCase))
                {
                    if (childDepth >= 2 && childDepth <= MaxNodeModulesDepth)
                    {
                        TryAddNodeModulesItem(subDir, nowUtc, results);
                    }

                    continue;
                }

                if (childDepth < MaxNodeModulesDepth)
                {
                    stack.Push((subDir, childDepth));
                }
            }
        }

        return results
            .OrderByDescending(n => n.SizeBytes)
            .ThenBy(n => n.ProjectName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void TryAddNodeModulesItem(string nmDirPath, DateTimeOffset nowUtc, List<NodeModulesItem> results)
    {
        var facts = FileFacts.Read(nmDirPath);
        if (!facts.Succeeded || facts.IsCloudNotOpened || facts.Stamp is not FileStamp stamp)
        {
            return;
        }

        var sizeBytes = DiskMeasurer.MeasureDirectoryNonReparse(nmDirPath, maxEntries: 15000);
        var projectDirPath = Path.GetDirectoryName(nmDirPath);
        var projectName = !string.IsNullOrEmpty(projectDirPath)
            ? Path.GetFileName(projectDirPath)
            : Path.GetFileName(nmDirPath);

        var lastActivityUtc = ReadProjectLastActivityUtc(projectDirPath, nmDirPath);
        bool isActive = (nowUtc - lastActivityUtc) <= ActiveProjectWindow;

        var candidate = new CleanupCandidate(
            Id: $"nm:{nmDirPath}",
            CategoryId: CleanupCategoryId.NodeModules,
            Tier: CleanupTier.Personal,
            DisplayName: $"{projectName}/node_modules",
            TargetPath: nmDirPath,
            SizeBytes: sizeBytes,
            ScanStamp: stamp,
            PreSelected: false,
            IsBlocked: false,
            BlockedReason: null,
            LastActivityUtc: lastActivityUtc,
            IsActiveWithin30Days: isActive);

        results.Add(new NodeModulesItem(
            ProjectName: projectName,
            NodeModulesPath: nmDirPath,
            SizeBytes: sizeBytes,
            Stamp: stamp,
            LastActivityUtc: lastActivityUtc,
            IsActiveWithin30Days: isActive,
            Candidate: candidate));
    }

    private static DateTimeOffset ReadProjectLastActivityUtc(string? projectDirPath, string nmDirPath)
    {
        if (!string.IsNullOrEmpty(projectDirPath))
        {
            var gitHeadLog = Path.Combine(projectDirPath, ".git", "logs", "HEAD");
            try
            {
                if (File.Exists(gitHeadLog) && !DiskMeasurer.IsReparseOrCloudAttributes(gitHeadLog))
                {
                    return new DateTimeOffset(File.GetLastWriteTimeUtc(gitHeadLog), TimeSpan.Zero);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        try
        {
            return new DateTimeOffset(Directory.GetLastWriteTimeUtc(nmDirPath), TimeSpan.Zero);
        }
        catch (IOException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    private DockerWslItem? ScanDockerWsl()
    {
        var path = _catalog.DockerWslPath;
        if (!Directory.Exists(path) || DiskMeasurer.IsReparseOrCloudAttributes(path))
        {
            return null;
        }

        var facts = FileFacts.Read(path);
        if (!facts.Succeeded || facts.IsCloudNotOpened || facts.Stamp is not FileStamp stamp)
        {
            return null;
        }

        var sizeBytes = DiskMeasurer.MeasureDirectoryNonReparse(path);
        var blockers = new List<string>(_dockerWslProcessChecker.GetRunningDockerOrWslProcesses());
        var gate = new SafetyGate(_catalog.CreateSafetyContext(), new OptimerAllowedRootRule(_catalog));
        var gateRes = gate.Check(new GateRequest(path, stamp));
        if (gateRes.IsApproved && gateRes.Approved is { } approved)
        {
            var inUse = _inUseChecker.Check(approved);
            foreach (var holder in inUse.Holders)
            {
                var label = string.IsNullOrWhiteSpace(holder.ImageName)
                    ? $"PID {holder.ProcessId}"
                    : $"{holder.ImageName} (PID {holder.ProcessId})";
                if (!blockers.Contains(label, StringComparer.OrdinalIgnoreCase))
                {
                    blockers.Add(label);
                }
            }
        }

        bool isBlocked = blockers.Count > 0;
        string? blockedReason = isBlocked
            ? $"Quit Docker Desktop and WSL before cleaning ({string.Join(", ", blockers)})."
            : null;

        var candidate = new CleanupCandidate(
            Id: $"docker:{path}",
            CategoryId: CleanupCategoryId.DockerWslData,
            Tier: CleanupTier.Personal,
            DisplayName: "Docker Desktop WSL data",
            TargetPath: path,
            SizeBytes: sizeBytes,
            ScanStamp: stamp,
            PreSelected: false,
            IsBlocked: isBlocked,
            BlockedReason: blockedReason);

        return new DockerWslItem(
            DataPath: path,
            SizeBytes: sizeBytes,
            Stamp: stamp,
            IsBlocked: isBlocked,
            BlockedReason: blockedReason,
            RunningDockerOrWslProcesses: blockers,
            Candidate: candidate);
    }

    internal sealed class LiveDockerWslProcessChecker : IDockerWslProcessChecker
    {
        private static readonly string[] WatchedProcessNames =
        [
            "Docker Desktop",
            "com.docker.backend",
            "com.docker.service",
            "wsl",
            "wslservice",
            "vmmem",
            "vmmemWSL"
        ];

        public IReadOnlyList<string> GetRunningDockerOrWslProcesses()
        {
            var found = new List<string>();
            foreach (var name in WatchedProcessNames)
            {
                try
                {
                    var procs = Process.GetProcessesByName(name);
                    if (procs.Length > 0)
                    {
                        found.Add(name);
                    }

                    foreach (var p in procs)
                    {
                        p.Dispose();
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }

            return found;
        }
    }
}
