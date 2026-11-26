using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed class DuplicateInstallerScanner
{
#pragma warning disable CA1822 // Public instance contract
    public IReadOnlyList<DuplicateInstallerItem> ScanDownloads(string downloadsPath)
#pragma warning restore CA1822
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadsPath);
        if (!Directory.Exists(downloadsPath) || DiskMeasurer.IsReparseOrCloudAttributes(downloadsPath))
        {
            return [];
        }

        var seenIdentities = new HashSet<FileIdentity>();
        var candidates = new List<InstallerEntry>();

        foreach (var filePath in DiskMeasurer.EnumerateFilesSafe(downloadsPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (DiskMeasurer.IsReparseOrCloudAttributes(filePath))
            {
                continue;
            }

            var ext = Path.GetExtension(filePath);
            if (!string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var facts = FileFacts.Read(filePath);
            var maybeStamp = facts.Stamp;
            if (!facts.Succeeded
                || facts.IsCloudNotOpened
                || maybeStamp is null
                || maybeStamp.Value.Length is null
                || maybeStamp.Value.Length.Value <= 0)
            {
                continue;
            }

            var stamp = maybeStamp.Value;
            long byteLength = stamp.Length!.Value;

            // Skip hard links sharing the same FileIdentity on the volume
            if (!seenIdentities.Add(stamp.Identity))
            {
                continue;
            }

            candidates.Add(new InstallerEntry(filePath, byteLength, stamp));
        }

        var results = new List<DuplicateInstallerItem>();

        foreach (var sizeGroup in candidates.GroupBy(c => (c.SizeBytes, Ext: Path.GetExtension(c.FullPath).ToUpperInvariant())))
        {
            var sameSizeList = sizeGroup.ToList();
            if (sameSizeList.Count < 2)
            {
                continue;
            }

            var byHash = new Dictionary<string, List<InstallerEntry>>(StringComparer.Ordinal);
            foreach (var entry in sameSizeList)
            {
                var hash = TryComputeSha256Hex(entry.FullPath);
                if (hash is null)
                {
                    continue;
                }

                if (!byHash.TryGetValue(hash, out var bucket))
                {
                    bucket = [];
                    byHash[hash] = bucket;
                }

                bucket.Add(entry);
            }

            foreach (var hashGroup in byHash.Values)
            {
                if (hashGroup.Count < 2)
                {
                    continue;
                }

                var clusters = PartitionByExactBytes(hashGroup);
                foreach (var cluster in clusters)
                {
                    if (cluster.Count < 2)
                    {
                        continue;
                    }

                    var ordered = cluster
                        .OrderByDescending(e => e.Stamp.LastWriteTimeUtcTicks)
                        .ThenBy(e => e.FullPath, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var newest = ordered[0];
                    for (int i = 1; i < ordered.Count; i++)
                    {
                        var duplicate = ordered[i];
                        var candidate = new CleanupCandidate(
                            Id: $"dup:{duplicate.FullPath}",
                            CategoryId: CleanupCategoryId.DuplicateInstallers,
                            Tier: CleanupTier.Personal,
                            DisplayName: Path.GetFileName(duplicate.FullPath),
                            TargetPath: duplicate.FullPath,
                            SizeBytes: duplicate.SizeBytes,
                            ScanStamp: duplicate.Stamp,
                            PreSelected: false,
                            IsBlocked: false,
                            BlockedReason: null,
                            KeptDuplicatePath: newest.FullPath,
                            KeptDuplicateStamp: newest.Stamp);

                        results.Add(new DuplicateInstallerItem(
                            DuplicateFilePath: duplicate.FullPath,
                            KeptNewestFilePath: newest.FullPath,
                            SizeBytes: duplicate.SizeBytes,
                            DuplicateStamp: duplicate.Stamp,
                            KeptStamp: newest.Stamp,
                            Candidate: candidate));
                    }
                }
            }
        }

        return results;
    }

    private static List<List<InstallerEntry>> PartitionByExactBytes(List<InstallerEntry> entries)
    {
        var clusters = new List<List<InstallerEntry>>();
        foreach (var entry in entries)
        {
            bool placed = false;
            foreach (var cluster in clusters)
            {
                if (AreFilesByteIdentical(cluster[0].FullPath, entry.FullPath))
                {
                    cluster.Add(entry);
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                clusters.Add([entry]);
            }
        }

        return clusters;
    }

    private static bool AreFilesByteIdentical(string pathA, string pathB)
    {
        const int BufferSize = 64 * 1024;
        try
        {
            using var streamA = new FileStream(pathA, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize);
            using var streamB = new FileStream(pathB, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize);
            if (streamA.Length != streamB.Length)
            {
                return false;
            }

            var bufA = new byte[BufferSize];
            var bufB = new byte[BufferSize];

            while (true)
            {
                int readA = ReadChunk(streamA, bufA);
                int readB = ReadChunk(streamB, bufB);
                if (readA != readB)
                {
                    return false;
                }

                if (readA == 0)
                {
                    return true;
                }

                if (!bufA.AsSpan(0, readA).SequenceEqual(bufB.AsSpan(0, readB)))
                {
                    return false;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int ReadChunk(Stream stream, byte[] buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int n = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (n == 0)
            {
                break;
            }

            totalRead += n;
        }

        return totalRead;
    }

    private static string? TryComputeSha256Hex(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    private sealed record InstallerEntry(string FullPath, long SizeBytes, FileStamp Stamp);
}
