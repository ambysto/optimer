using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed class DiskMeasurer
{
    private const uint FileAttributeRecallOnOpen = 0x00040000;
    private const uint FileAttributeRecallOnDataAccess = 0x00400000;

    private readonly CleanupCatalog _catalog;
    private readonly Func<string, (long FreeBytes, long TotalBytes)> _volumeSpaceProvider;

    public DiskMeasurer(CleanupCatalog catalog, Func<string, (long FreeBytes, long TotalBytes)>? volumeSpaceProvider = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _volumeSpaceProvider = volumeSpaceProvider ?? DefaultVolumeSpaceProvider;
    }

    public MeasureReport Measure()
    {
        var (freeBytes, totalBytes) = _volumeSpaceProvider(_catalog.UserProfilePath);

        var caches = new List<MeasuredCacheItem>();
        foreach (var target in _catalog.RegenerableTargets)
        {
            foreach (var targetPath in target.AbsolutePaths)
            {
                if (!Directory.Exists(targetPath))
                {
                    continue;
                }

                if (IsReparseOrCloudAttributes(targetPath))
                {
                    continue;
                }

                var facts = FileFacts.Read(targetPath);
                if (!facts.Succeeded || facts.IsCloudNotOpened || facts.Stamp is not FileStamp stamp)
                {
                    continue;
                }

                var sizeBytes = MeasureDirectoryNonReparse(targetPath);
                var displayLabel = target.AbsolutePaths.Count > 1
                    ? $"{target.DisplayName} ({Path.GetFileName(targetPath)})"
                    : target.DisplayName;
                var candidateId = $"cache:{target.CategoryId}:{targetPath}";

                var candidate = new CleanupCandidate(
                    Id: candidateId,
                    CategoryId: target.CategoryId,
                    Tier: CleanupTier.Regenerable,
                    DisplayName: displayLabel,
                    TargetPath: targetPath,
                    SizeBytes: sizeBytes,
                    ScanStamp: stamp,
                    PreSelected: true,
                    IsBlocked: false,
                    BlockedReason: null);

                caches.Add(new MeasuredCacheItem(
                    CategoryId: target.CategoryId,
                    DisplayName: displayLabel,
                    TargetPath: targetPath,
                    SizeBytes: sizeBytes,
                    Stamp: stamp,
                    RebuildNote: target.RebuildNote,
                    Candidate: candidate));
            }
        }

        var largestFolders = new List<FolderSizeEntry>();
        if (Directory.Exists(_catalog.UserProfilePath))
        {
            foreach (var subDir in EnumerateDirectoriesSafe(_catalog.UserProfilePath))
            {
                var folderName = Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(folderName)
                    || folderName.StartsWith('.')
                    || string.Equals(folderName, "AppData", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsReparseOrCloudAttributes(subDir))
                {
                    continue;
                }

                var folderSize = MeasureDirectoryNonReparse(subDir, maxEntries: 8000);
                largestFolders.Add(new FolderSizeEntry(
                    Name: folderName,
                    FullPath: subDir,
                    SizeBytes: folderSize,
                    HandOffToLean: true));
            }
        }

        var orderedFolders = largestFolders
            .OrderByDescending(f => f.SizeBytes)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new MeasureReport(
            FreeDiskBytes: freeBytes,
            TotalDiskBytes: totalBytes,
            RegenerableCaches: caches,
            LargestHomeFolders: orderedFolders);
    }

    internal static long MeasureDirectoryNonReparse(string rootPath, int maxEntries = int.MaxValue)
    {
        if (!Directory.Exists(rootPath) || IsReparseOrCloudAttributes(rootPath))
        {
            return 0L;
        }

        long total = 0L;
        int seenEntries = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(rootPath));

        while (stack.Count > 0 && seenEntries < maxEntries)
        {
            var current = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = current.EnumerateFileSystemInfos();
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            try
            {
                foreach (var entry in entries)
                {
                    if (++seenEntries > maxEntries)
                    {
                        break;
                    }

                    FileAttributes attrs;
                    try
                    {
                        attrs = entry.Attributes;
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (IsReparseOrCloudEntry(attrs))
                    {
                        continue;
                    }

                    if (entry is DirectoryInfo subDir)
                    {
                        stack.Push(subDir);
                    }
                    else if (entry is FileInfo fileInfo)
                    {
                        try
                        {
                            long len = fileInfo.Length;
                            if (len > 0)
                            {
                                total += len;
                            }
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return total;
    }

    internal static bool IsReparseOrCloudEntry(FileAttributes attributes)
    {
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
        {
            return true;
        }

        uint raw = (uint)attributes;
        return (raw & (FileAttributeRecallOnOpen | FileAttributeRecallOnDataAccess)) != 0;
    }

    internal static bool IsReparseOrCloudAttributes(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return IsReparseOrCloudEntry(attrs);
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    internal static IEnumerable<string> EnumerateFilesSafe(string dirPath)
    {
        try
        {
            return Directory.EnumerateFiles(dirPath);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static IEnumerable<string> EnumerateDirectoriesSafe(string dirPath)
    {
        try
        {
            return Directory.EnumerateDirectories(dirPath);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (long FreeBytes, long TotalBytes) DefaultVolumeSpaceProvider(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    return (drive.AvailableFreeSpace, drive.TotalSize);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return (0L, 0L);
    }
}
