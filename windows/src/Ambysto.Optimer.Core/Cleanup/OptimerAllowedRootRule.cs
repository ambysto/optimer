using System;
using System.IO;
using System.Linq;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed class OptimerAllowedRootRule : IAllowedRootRule
{
    private readonly CleanupCatalog _catalog;
    private readonly string _normalizedProfile;
    private readonly string _normalizedOptimerData;
    private readonly string _normalizedDockerWsl;
    private readonly string _normalizedDownloads;
    private readonly string[] _normalizedCacheRoots;

    public OptimerAllowedRootRule(CleanupCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _normalizedProfile = NormalizePath(catalog.UserProfilePath);
        _normalizedOptimerData = NormalizePath(Path.Combine(catalog.LocalAppDataPath, "Ambysto", "Optimer"));
        _normalizedDockerWsl = NormalizePath(catalog.DockerWslPath);
        _normalizedDownloads = NormalizePath(catalog.DownloadsPath);
        _normalizedCacheRoots = catalog.RegenerableTargets
            .SelectMany(t => t.AbsolutePaths)
            .Select(NormalizePath)
            .ToArray();
    }

    public AllowedRootDecision Evaluate(ItemFacts item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsSystemLocation)
        {
            return AllowedRootDecision.Refuse("System locations are never allowed.");
        }

        if (item.VolumeSerial != item.SystemVolumeSerial)
        {
            return AllowedRootDecision.Refuse("Target must reside on the system volume.");
        }

        if (item.Owners is null || item.Owners.Count == 0 || !item.Owners[0].OwnedByCurrentUser)
        {
            return AllowedRootDecision.Refuse("Target is not owned by the current user.");
        }

        foreach (var owner in item.Owners)
        {
            var ownerPath = NormalizePath(owner.Path);
            if (ownerPath.StartsWith(_normalizedProfile + "\\", StringComparison.OrdinalIgnoreCase) && !owner.OwnedByCurrentUser)
            {
                return AllowedRootDecision.Refuse("Target is not owned by the current user.");
            }
        }

        var path = NormalizePath(item.CanonicalPath);
        if (string.IsNullOrEmpty(path))
        {
            return AllowedRootDecision.Refuse("Target path is empty.");
        }

        // Never touch Optimer's own data folder
        if (IsSameOrChildPath(path, _normalizedOptimerData))
        {
            return AllowedRootDecision.Refuse("Ambysto Optimer's own application data folder is protected.");
        }

        // 1. Regenerable cache roots (exact root or child inside it)
        foreach (var cacheRoot in _normalizedCacheRoots)
        {
            if (IsSameOrChildPath(path, cacheRoot))
            {
                return AllowedRootDecision.Allow();
            }
        }

        // 2. Docker Desktop WSL data directory (exact root or child inside it)
        if (IsSameOrChildPath(path, _normalizedDockerWsl))
        {
            return AllowedRootDecision.Allow();
        }

        // 3. Direct .msi or .exe file inside %USERPROFILE%\Downloads
        var parentDir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parentDir)
            && string.Equals(NormalizePath(parentDir), _normalizedDownloads, StringComparison.OrdinalIgnoreCase))
        {
            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
            {
                return AllowedRootDecision.Allow();
            }
        }

        // 4. node_modules directory under %USERPROFILE% at depth 2..6 (excluding AppData and hidden dot-folders)
        if (IsAllowedNodeModulesPath(path))
        {
            return AllowedRootDecision.Allow();
        }

        return AllowedRootDecision.Refuse("Target path is outside the Ambysto Optimer cleanup catalog.");
    }

    public AllowedRootDecision EvaluateRestore(ItemFacts destinationParent)
    {
        ArgumentNullException.ThrowIfNull(destinationParent);
        return AllowedRootDecision.Refuse("Ambysto Optimer does not perform restore operations.");
    }

    private bool IsAllowedNodeModulesPath(string normalizedPath)
    {
        var prefix = _normalizedProfile + "\\";
        if (!normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var relative = normalizedPath[prefix.Length..];
        var segments = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);

        // Must be depth 2..6 and end with node_modules
        if (segments.Length is < 2 or > 6)
        {
            return false;
        }

        if (!string.Equals(segments[^1], "node_modules", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (int i = 0; i < segments.Length - 1; i++)
        {
            var seg = segments[i];
            if (string.Equals(seg, "AppData", StringComparison.OrdinalIgnoreCase)
                || seg.StartsWith('.')
                || string.Equals(seg, "node_modules", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSameOrChildPath(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)
        || candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var p = rawPath.Trim().Replace('/', '\\');
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        return Path.TrimEndingDirectorySeparator(p);
    }
}
