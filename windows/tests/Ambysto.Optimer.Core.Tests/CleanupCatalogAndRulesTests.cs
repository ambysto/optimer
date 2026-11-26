using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ambysto.Kit.Safety;
using Ambysto.Optimer.Core.Cleanup;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.Core.Tests;

[TestClass]
public sealed class CleanupCatalogAndRulesTests
{
    [TestMethod]
    public void CleanupCatalogExposesFiveRegenerableTargetsDockerWslDownloadsAndSafetyContext()
    {
        using var temp = new TempTestDirectory("optimer-catalog");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");

        var catalog = new CleanupCatalog(profile, localAppData);
        Assert.AreEqual(profile, catalog.UserProfilePath);
        Assert.AreEqual(localAppData, catalog.LocalAppDataPath);
        Assert.AreEqual(Path.Combine(localAppData, "Docker", "wsl"), catalog.DockerWslPath);
        Assert.AreEqual(Path.Combine(profile, "Downloads"), catalog.DownloadsPath);

        Assert.AreEqual(5, catalog.RegenerableTargets.Count);

        var npm = catalog.RegenerableTargets.Single(t => t.CategoryId == CleanupCategoryId.NpmCache);
        Assert.AreEqual(CleanupTier.Regenerable, npm.Tier);
        Assert.AreEqual(2, npm.AbsolutePaths.Count);
        CollectionAssert.Contains(npm.AbsolutePaths.ToArray(), Path.Combine(localAppData, "npm-cache", "_cacache"));
        CollectionAssert.Contains(npm.AbsolutePaths.ToArray(), Path.Combine(localAppData, "npm-cache", "_npx"));

        var bun = catalog.RegenerableTargets.Single(t => t.CategoryId == CleanupCategoryId.BunCache);
        CollectionAssert.Contains(bun.AbsolutePaths.ToArray(), Path.Combine(profile, ".bun", "install", "cache"));

        var yarn = catalog.RegenerableTargets.Single(t => t.CategoryId == CleanupCategoryId.YarnCache);
        CollectionAssert.Contains(yarn.AbsolutePaths.ToArray(), Path.Combine(localAppData, "Yarn", "Cache"));

        var uv = catalog.RegenerableTargets.Single(t => t.CategoryId == CleanupCategoryId.UvCache);
        CollectionAssert.Contains(uv.AbsolutePaths.ToArray(), Path.Combine(localAppData, "uv", "cache"));

        var pip = catalog.RegenerableTargets.Single(t => t.CategoryId == CleanupCategoryId.PipCache);
        CollectionAssert.Contains(pip.AbsolutePaths.ToArray(), Path.Combine(localAppData, "pip", "Cache"));

        var realLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var realCatalog = new CleanupCatalog(realProfile, realLocal);
        var safetyContext = realCatalog.CreateSafetyContext();
        var expectedProtected = Path.Combine(realLocal, "Ambysto", "Optimer");
        Assert.IsTrue(
            safetyContext.NeverTouchFolders.Any(p => p.EndsWith(@"Ambysto\Optimer", StringComparison.OrdinalIgnoreCase)),
            $"Expected SafetyContext.NeverTouchFolders to contain '{expectedProtected}'.");
    }

    [TestMethod]
    public void OptimerAllowedRootRuleApprovesOnlyCatalogRootsAndRefusesEverythingElse()
    {
        // Hand Mutation (h): OptimerAllowedRootRule must approve catalog targets and refuse any path outside them
        var profile = @"C:\Users\alice";
        var localAppData = @"C:\Users\alice\AppData\Local";
        var catalog = new CleanupCatalog(profile, localAppData);
        var rule = new OptimerAllowedRootRule(catalog);

        string[] allowedPaths =
        [
            @"C:\Users\alice\AppData\Local\npm-cache\_cacache",
            @"C:\Users\alice\AppData\Local\npm-cache\_npx",
            @"C:\Users\alice\.bun\install\cache",
            @"C:\Users\alice\AppData\Local\Yarn\Cache",
            @"C:\Users\alice\AppData\Local\uv\cache",
            @"C:\Users\alice\AppData\Local\pip\Cache",
            @"C:\Users\alice\proj\node_modules", // depth 2
            @"C:\Users\alice\work\my-app\node_modules", // depth 3
            @"C:\Users\alice\a\b\c\d\e\node_modules", // depth 6 (max allowed)
            @"C:\Users\alice\AppData\Local\Docker\wsl",
            @"C:\Users\alice\Downloads\AmbystoOptimer-0.1.0.msi",
            @"C:\Users\alice\Downloads\Setup.exe"
        ];

        foreach (var path in allowedPaths)
        {
            var facts = SafetyTestFactory.CreateItemFacts(path, profile);
            var decision = rule.Evaluate(facts);
            Assert.IsTrue(decision.IsAllowed, $"Expected '{path}' to be allowed by OptimerAllowedRootRule, but got refused: {decision.Message}");
            Assert.IsFalse(rule.EvaluateRestore(facts).IsAllowed, "Optimer never restores items; EvaluateRestore must refuse.");
        }

        string[] refusedPaths =
        [
            @"C:\Users\alice",
            @"C:\Users\alice\node_modules", // depth 1 (< 2 components below home)
            @"C:\Users\alice\Documents\report.docx",
            @"C:\Users\alice\Downloads",
            @"C:\Users\alice\Downloads\notes.txt",
            @"C:\Users\alice\Downloads\archive.zip",
            @"C:\Users\alice\Downloads\nested\Setup.msi",
            @"C:\Users\alice\AppData\Local\Ambysto\Optimer\license.key",
            @"C:\Users\alice\AppData\Local\SomeApp\node_modules",
            @"C:\Users\alice\.hidden\proj\node_modules",
            @"C:\Users\alice\a\b\c\d\e\f\node_modules", // depth 7 (> 6)
            @"C:\Windows\System32\cmd.exe"
        ];

        foreach (var path in refusedPaths)
        {
            var facts = SafetyTestFactory.CreateItemFacts(path, profile);
            var decision = rule.Evaluate(facts);
            Assert.IsFalse(decision.IsAllowed, $"Expected '{path}' to be refused by OptimerAllowedRootRule.");
        }

        // ItemFacts property checks on an otherwise valid catalog path
        var validCatalogPath = @"C:\Users\alice\AppData\Local\uv\cache";

        var systemLocationFacts = SafetyTestFactory.CreateItemFacts(validCatalogPath, profile, isSystemLocation: true);
        Assert.IsFalse(rule.Evaluate(systemLocationFacts).IsAllowed);

        var differentVolumeFacts = SafetyTestFactory.CreateItemFacts(validCatalogPath, profile, volumeSerial: 2002UL, systemVolumeSerial: 1001UL);
        Assert.IsFalse(rule.Evaluate(differentVolumeFacts).IsAllowed);

        var emptyOwnersFacts = SafetyTestFactory.CreateItemFacts(validCatalogPath, profile, owners: []);
        Assert.IsFalse(rule.Evaluate(emptyOwnersFacts).IsAllowed);

        var notOwnedByCurrentUserFacts = SafetyTestFactory.CreateItemFacts(
            validCatalogPath,
            profile,
            owners: [new OwnerFact(validCatalogPath, "S-1-5-32-544", OwnedByCurrentUser: false)]);
        Assert.IsFalse(rule.Evaluate(notOwnedByCurrentUserFacts).IsAllowed);
    }

    [TestMethod]
    public void DiskMeasurerEmitsOneCandidatePerExistingCachePathSkipsReparsePointsAndDeletesNothing()
    {
        using var temp = new TempTestDirectory("optimer-measure");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");

        var cacacheFile = temp.WriteFile(@"Profile\AppData\Local\npm-cache\_cacache\entry1.bin", new byte[2048]);
        var npxFile = temp.WriteFile(@"Profile\AppData\Local\npm-cache\_npx\entry2.bin", new byte[1024]);
        var uvFile = temp.WriteFile(@"Profile\AppData\Local\uv\cache\wheel.whl", new byte[4096]);
        var docFile = temp.WriteFile(@"Profile\Documents\spec.md", new byte[8192]);

        // External folder with a large file linked via directory junction inside Documents
        var externalTarget = temp.CreateSubdirectory("ExternalTarget");
        File.WriteAllBytes(Path.Combine(externalTarget, "huge.bin"), new byte[100_000]);
        var junctionInsideDocs = Path.Combine(profile, "Documents", "linked-external");
        SafetyTestFactory.CreateDirectoryJunction(junctionInsideDocs, externalTarget);

        var catalog = new CleanupCatalog(profile, localAppData);
        var measurer = new DiskMeasurer(catalog, _ => (FreeBytes: 120_000_000_000L, TotalBytes: 500_000_000_000L));

        var report = measurer.Measure();
        Assert.AreEqual(120_000_000_000L, report.FreeDiskBytes);
        Assert.AreEqual(500_000_000_000L, report.TotalDiskBytes);

        // npm-cache has 2 existing directories (_cacache and _npx) -> 2 separate MeasuredCacheItem / CleanupCandidate entries
        var npmItems = report.RegenerableCaches.Where(c => c.CategoryId == CleanupCategoryId.NpmCache).ToList();
        Assert.AreEqual(2, npmItems.Count);
        Assert.IsTrue(npmItems.All(i => i.Candidate.PreSelected && i.Candidate.Tier == CleanupTier.Regenerable));
        Assert.IsTrue(npmItems.Any(i => i.TargetPath.EndsWith("_cacache", StringComparison.OrdinalIgnoreCase) && i.SizeBytes == 2048));
        Assert.IsTrue(npmItems.Any(i => i.TargetPath.EndsWith("_npx", StringComparison.OrdinalIgnoreCase) && i.SizeBytes == 1024));

        var uvItem = report.RegenerableCaches.Single(c => c.CategoryId == CleanupCategoryId.UvCache);
        Assert.AreEqual(4096, uvItem.SizeBytes);

        // Documents folder size must NOT include the 100,000-byte file behind the junction
        var docsEntry = report.LargestHomeFolders.Single(f => string.Equals(f.Name, "Documents", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(8192, docsEntry.SizeBytes);
        Assert.IsTrue(docsEntry.HandOffToLean);

        // Measure deletes nothing
        Assert.IsTrue(File.Exists(cacacheFile));
        Assert.IsTrue(File.Exists(npxFile));
        Assert.IsTrue(File.Exists(uvFile));
        Assert.IsTrue(File.Exists(docFile));
    }

    [TestMethod]
    public void DuplicateInstallerScannerFindsOnlyByteIdenticalInstallersKeepsNewestSkipsHardLinksAndCloudFiles()
    {
        // Criterion 5 & Hand Mutation (f)
        using var temp = new TempTestDirectory("optimer-dup-scan");
        var downloads = temp.CreateSubdirectory("Downloads");

        var tOld = new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc);
        var tMid = new DateTime(2026, 10, 10, 10, 0, 0, DateTimeKind.Utc);
        var tNew = new DateTime(2026, 10, 20, 10, 0, 0, DateTimeKind.Utc);

        byte[] payloadA = new byte[16_384];
        new Random(42).NextBytes(payloadA);

        // Three byte-identical .msi files with different timestamps -> tNew must be kept, tOld and tMid offered
        var msiOld = temp.WriteFile(@"Downloads\installer-v1-copy1.msi", payloadA, tOld);
        var msiMid = temp.WriteFile(@"Downloads\installer-v1-copy2.msi", payloadA, tMid);
        var msiNew = temp.WriteFile(@"Downloads\installer-v1-latest.msi", payloadA, tNew);

        // Same-size .exe files that differ by ONLY the last byte -> must NOT be paired! (Hand Mutation (f))
        byte[] payloadB1 = (byte[])payloadA.Clone();
        byte[] payloadB2 = (byte[])payloadA.Clone();
        payloadB2[^1] ^= 0xFF;
        temp.WriteFile(@"Downloads\setup-a.exe", payloadB1, tOld);
        temp.WriteFile(@"Downloads\setup-b.exe", payloadB2, tNew);

        // Non-installer byte-identical .zip files -> ignored
        temp.WriteFile(@"Downloads\archive-1.zip", payloadA, tOld);
        temp.WriteFile(@"Downloads\archive-2.zip", payloadA, tNew);

        // Hard link to a single .exe file -> shares FileIdentity, must NOT be paired!
        byte[] hardLinkPayload = new byte[8192];
        new Random(99).NextBytes(hardLinkPayload);
        var originalExe = temp.WriteFile(@"Downloads\hardlink-orig.exe", hardLinkPayload, tOld);
        var linkedExe = Path.Combine(downloads, "hardlink-alias.exe");
        Assert.IsTrue(SafetyTestFactory.CreateHardLink(linkedExe, originalExe, nint.Zero));

        // Offline / cloud placeholder .msi file with same size -> must be skipped without hydrating
        byte[] offlinePayload = new byte[4096];
        new Random(77).NextBytes(offlinePayload);
        temp.WriteFile(@"Downloads\cloud-local.msi", offlinePayload, tNew);
        var cloudOffline = temp.WriteFile(@"Downloads\cloud-offline.msi", offlinePayload, tOld);
        File.SetAttributes(cloudOffline, File.GetAttributes(cloudOffline) | FileAttributes.Offline);

        var scanner = new DuplicateInstallerScanner();
        var results = scanner.ScanDownloads(downloads);

        Assert.AreEqual(2, results.Count);
        var dupPaths = results.Select(r => r.DuplicateFilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.IsTrue(dupPaths.Contains(msiOld));
        Assert.IsTrue(dupPaths.Contains(msiMid));
        Assert.IsFalse(dupPaths.Contains(msiNew));

        foreach (var item in results)
        {
            Assert.AreEqual(msiNew, item.KeptNewestFilePath);
            Assert.IsFalse(item.Candidate.PreSelected);
            Assert.AreEqual(CleanupTier.Personal, item.Candidate.Tier);
            Assert.AreEqual(CleanupCategoryId.DuplicateInstallers, item.Candidate.CategoryId);
            Assert.AreEqual(msiNew, item.Candidate.KeptDuplicatePath);
            Assert.IsNotNull(item.Candidate.KeptDuplicateStamp);
        }
    }

    [TestMethod]
    public void ApprovalScannerFindsNodeModulesReadsGitHeadLogsAndBlocksDockerWslWhenRunning()
    {
        using var temp = new TempTestDirectory("optimer-approval-scan");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        temp.CreateSubdirectory(@"Profile\Downloads");

        var now = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

        // Active project: .git\logs\HEAD modified 5 days ago
        temp.WriteFile(@"Profile\work\active-app\node_modules\pkg\index.js", new byte[1024], now.AddDays(-60).UtcDateTime);
        temp.WriteFile(@"Profile\work\active-app\.git\logs\HEAD", new byte[128], now.AddDays(-5).UtcDateTime);

        // Inactive project: no .git\logs\HEAD, node_modules modified 45 days ago
        var inactiveNm = temp.CreateSubdirectory(@"Profile\work\old-app\node_modules");
        temp.WriteFile(@"Profile\work\old-app\node_modules\pkg\index.js", new byte[2048], now.AddDays(-45).UtcDateTime);
        Directory.SetLastWriteTimeUtc(inactiveNm, now.AddDays(-45).UtcDateTime);

        // Excluded paths: under AppData and under a hidden directory
        temp.WriteFile(@"Profile\AppData\Local\skipped\node_modules\a.js", new byte[512]);
        var hiddenDir = temp.CreateSubdirectory(@"Profile\.hidden");
        File.SetAttributes(hiddenDir, File.GetAttributes(hiddenDir) | FileAttributes.Hidden);
        temp.WriteFile(@"Profile\.hidden\proj\node_modules\b.js", new byte[512]);

        // Docker WSL directory
        temp.WriteFile(@"Profile\AppData\Local\Docker\wsl\data\ext4.vhdx", new byte[4096]);

        var catalog = new CleanupCatalog(profile, localAppData);
        var fakeInUse = new FakeInUseChecker();
        var fakeDocker = new FakeDockerWslChecker(["vmmemWSL", "com.docker.backend.exe"]);

        var scanner = new ApprovalScanner(catalog, fakeInUse, fakeDocker);
        var result = scanner.Scan(now);

        Assert.AreEqual(2, result.NodeModules.Count);

        var active = result.NodeModules.Single(n => n.NodeModulesPath.Contains("active-app", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(active.IsActiveWithin30Days);
        Assert.IsFalse(active.Candidate.PreSelected);
        Assert.AreEqual(CleanupTier.Personal, active.Candidate.Tier);

        var inactive = result.NodeModules.Single(n => n.NodeModulesPath.Contains("old-app", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(inactive.IsActiveWithin30Days);
        Assert.IsFalse(inactive.Candidate.PreSelected);

        Assert.IsNotNull(result.DockerWsl);
        Assert.IsTrue(result.DockerWsl.IsBlocked);
        Assert.IsTrue(result.DockerWsl.Candidate.IsBlocked);
        Assert.AreEqual(2, result.DockerWsl.RunningDockerOrWslProcesses.Count);

        // When no Docker/WSL processes are running and not in use -> DockerWsl is not blocked
        var idleScanner = new ApprovalScanner(catalog, fakeInUse, new FakeDockerWslChecker([]));
        var idleResult = idleScanner.Scan(now);
        Assert.IsNotNull(idleResult.DockerWsl);
        Assert.IsFalse(idleResult.DockerWsl.IsBlocked);
        Assert.IsFalse(idleResult.DockerWsl.Candidate.IsBlocked);
        Assert.IsFalse(idleResult.DockerWsl.Candidate.PreSelected);
    }

    [TestMethod]
    public void LeanHandOffResolvesInstalledPlainExecutableOrFallsBackToLandingPage()
    {
        // Criterion 12: LeanHandOff
        using var temp = new TempTestDirectory("optimer-lean-handoff");
        var localAppData = temp.CreateSubdirectory("LocalAppData");

        // 1. Not installed anywhere -> OpenLandingPage (https://lean.ambysto.com/)
        var missing = LeanHandOff.Resolve(localAppData);
        Assert.AreEqual(LeanHandOffTargetKind.OpenLandingPage, missing.Kind);
        Assert.IsNull(missing.ExecutablePath);
        Assert.AreEqual(new Uri("https://lean.ambysto.com/"), missing.LandingUri);

        // 2. Installed in %LOCALAPPDATA%\Programs\Ambysto Lean\AmbystoLean.exe as a plain file -> LaunchInstalledApp
        var defaultExe = temp.WriteFile(@"LocalAppData\Programs\Ambysto Lean\AmbystoLean.exe", [0x4D, 0x5A]);
        var installed = LeanHandOff.Resolve(localAppData);
        Assert.AreEqual(LeanHandOffTargetKind.LaunchInstalledApp, installed.Kind);
        Assert.AreEqual(defaultExe, installed.ExecutablePath);

        // 3. Installed via registry InstallLocation when default path is absent
        File.Delete(defaultExe);
        var customInstallDir = temp.CreateSubdirectory("CustomLeanInstall");
        var customExe = temp.WriteFile(@"CustomLeanInstall\AmbystoLean.exe", [0x4D, 0x5A]);
        var fromRegistry = LeanHandOff.Resolve(localAppData, [customInstallDir]);
        Assert.AreEqual(LeanHandOffTargetKind.LaunchInstalledApp, fromRegistry.Kind);
        Assert.AreEqual(customExe, fromRegistry.ExecutablePath);

        // 4. Reparse point / junction at the candidate path is refused and falls back to OpenLandingPage
        var fakeDir = temp.CreateSubdirectory("FakeLeanTarget");
        var reparseDir = Path.Combine(temp.RootPath, "ReparseLeanInstall");
        SafetyTestFactory.CreateDirectoryJunction(reparseDir, fakeDir);
        var reparseResult = LeanHandOff.Resolve(localAppData, [reparseDir]);
        Assert.AreEqual(LeanHandOffTargetKind.OpenLandingPage, reparseResult.Kind);
        Assert.IsNull(reparseResult.ExecutablePath);
    }

    [TestMethod]
    [TestCategory("Console")]
    public void AmbyCloudPlaceholdersAreSkippedWithoutHydrationAcrossScanMeasureAndSafetyGate()
    {
        if (!File.Exists(AmbyCloudTestScope.DefaultExePath))
        {
            Assert.Fail($"Expected AmbyCloud tool at '{AmbyCloudTestScope.DefaultExePath}'.");
        }

        using var temp = new TempTestDirectory("optimer-ambycloud");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        var downloadsSyncRoot = temp.CreateSubdirectory(@"Profile\Downloads");
        var logFile = Path.Combine(temp.RootPath, "ambycloud-fetch.log");

        const string manifestJson = """
        [
          { "path": "cloud-installer-1.msi", "size": 32768 },
          { "path": "cloud-installer-2.msi", "size": 32768 },
          { "path": "cloud-setup-1.exe", "size": 32768 }
        ]
        """;

        using var cloud = new AmbyCloudTestScope(downloadsSyncRoot, manifestJson, logFile);

        var dupScanner = new DuplicateInstallerScanner();
        var duplicates = dupScanner.ScanDownloads(downloadsSyncRoot);
        Assert.AreEqual(0, duplicates.Count, "Online-only Cloud Files placeholders must never be offered as duplicate installers.");
        Assert.AreEqual(0, cloud.CountFetchEvents(), "DuplicateInstallerScanner must never hydrate cloud placeholders.");

        var catalog = new CleanupCatalog(profile, localAppData);
        var measurer = new DiskMeasurer(catalog, _ => (100_000_000L, 500_000_000L));
        _ = measurer.Measure();
        Assert.AreEqual(0, cloud.CountFetchEvents(), "DiskMeasurer must never hydrate cloud placeholders.");

        var placeholderPath = Path.Combine(downloadsSyncRoot, "cloud-installer-1.msi");
        var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var realLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var realCatalog = new CleanupCatalog(realProfile, realLocal);
        var gate = new SafetyGate(realCatalog.CreateSafetyContext(), new OptimerAllowedRootRule(realCatalog));

        var placeholderFacts = FileFacts.Read(placeholderPath);
        if (placeholderFacts.Stamp.HasValue)
        {
            var gateRes = gate.Check(new GateRequest(placeholderPath, placeholderFacts.Stamp.Value));
            Assert.IsFalse(gateRes.IsApproved);
            Assert.IsTrue(
                gateRes.Reason is RefusalReason.CloudFile or RefusalReason.CloudSyncFolder,
                $"Expected CloudFile or CloudSyncFolder refusal, got {gateRes.Reason}");
        }

        Assert.AreEqual(0, cloud.CountFetchEvents(), "SafetyGate must never hydrate cloud placeholders.");
    }

    private sealed class FakeInUseChecker : IInUseChecker
    {
        public IReadOnlyList<InUseHolder> HoldersToReturn { get; set; } = [];

        public InUseResult Check(ApprovedItem item) =>
            SafetyTestFactory.CreateInUseResult(HoldersToReturn);
    }

    private sealed class FakeDockerWslChecker : IDockerWslProcessChecker
    {
        private readonly IReadOnlyList<string> _processes;

        public FakeDockerWslChecker(IReadOnlyList<string> processes) => _processes = processes;

        public IReadOnlyList<string> GetRunningDockerOrWslProcesses() => _processes;
    }
}
