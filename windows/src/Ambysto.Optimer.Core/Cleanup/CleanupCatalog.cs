using System;
using System.Collections.Generic;
using System.IO;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed class CleanupCatalog
{
    public CleanupCatalog(string userProfilePath, string localAppDataPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userProfilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localAppDataPath);

        UserProfilePath = Path.TrimEndingDirectorySeparator(userProfilePath);
        LocalAppDataPath = Path.TrimEndingDirectorySeparator(localAppDataPath);
        DockerWslPath = Path.Combine(LocalAppDataPath, "Docker", "wsl");
        DownloadsPath = Path.Combine(UserProfilePath, "Downloads");

        RegenerableTargets =
        [
            new CatalogTarget(
                CleanupCategoryId.NpmCache,
                "npm cache",
                CleanupTier.Regenerable,
                [
                    Path.Combine(LocalAppDataPath, "npm-cache", "_cacache"),
                    Path.Combine(LocalAppDataPath, "npm-cache", "_npx")
                ],
                "npm rebuilds its package and npx caches automatically on the next install."),
            new CatalogTarget(
                CleanupCategoryId.BunCache,
                "Bun cache",
                CleanupTier.Regenerable,
                [Path.Combine(UserProfilePath, ".bun", "install", "cache")],
                "Bun re-downloads cached packages automatically on the next install."),
            new CatalogTarget(
                CleanupCategoryId.YarnCache,
                "Yarn cache",
                CleanupTier.Regenerable,
                [Path.Combine(LocalAppDataPath, "Yarn", "Cache")],
                "Yarn repopulates its local cache on the next install."),
            new CatalogTarget(
                CleanupCategoryId.UvCache,
                "uv cache",
                CleanupTier.Regenerable,
                [Path.Combine(LocalAppDataPath, "uv", "cache")],
                "uv re-downloads wheels and source distributions on demand."),
            new CatalogTarget(
                CleanupCategoryId.PipCache,
                "pip cache",
                CleanupTier.Regenerable,
                [Path.Combine(LocalAppDataPath, "pip", "Cache")],
                "pip re-downloads HTTP and wheel cache entries on the next install.")
        ];
    }

    public string UserProfilePath { get; }
    public string LocalAppDataPath { get; }
    public IReadOnlyList<CatalogTarget> RegenerableTargets { get; }
    public string DockerWslPath { get; }
    public string DownloadsPath { get; }

    public SafetyContext CreateSafetyContext()
    {
        var optimerDataFolder = Path.Combine(LocalAppDataPath, "Ambysto", "Optimer");
        try
        {
            Directory.CreateDirectory(optimerDataFolder);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return SafetyContext.ForCurrentUser([optimerDataFolder]);
    }
}
