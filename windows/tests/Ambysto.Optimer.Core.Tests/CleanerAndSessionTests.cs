using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ambysto.Kit.Safety;
using Ambysto.Optimer.Core.Cleanup;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.Core.Tests;

[TestClass]
public sealed class CleanerAndSessionTests
{
    [TestMethod]
    public void CleanupSessionApprovalIsSingleUseOrderSensitiveAndRefusesBlockedOrUnknownCandidates()
    {
        // Criterion 4 & Hand Mutation (e)
        var session = new CleanupSession();
        var stamp = new FileStamp(new FileIdentity(1, 100), 123456L, 1024L);

        var candA = new CleanupCandidate(
            Id: "cand-a",
            CategoryId: CleanupCategoryId.NpmCache,
            Tier: CleanupTier.Regenerable,
            DisplayName: "npm cache A",
            TargetPath: @"C:\Users\alice\AppData\Local\npm-cache\_cacache",
            SizeBytes: 1024,
            ScanStamp: stamp,
            PreSelected: true,
            IsBlocked: false,
            BlockedReason: null);

        var candB = candA with
        {
            Id = "cand-b",
            TargetPath = @"C:\Users\alice\AppData\Local\npm-cache\_npx"
        };

        var candBlocked = candA with
        {
            Id = "cand-blocked",
            CategoryId = CleanupCategoryId.DockerWslData,
            Tier = CleanupTier.Personal,
            IsBlocked = true,
            BlockedReason = "Docker is running"
        };

        session.SetCandidates([candA, candB, candBlocked]);

        // Empty approval list is refused
        Assert.ThrowsExactly<InvalidOperationException>(() => session.Approve([]));

        // Unknown candidate ID is refused
        Assert.ThrowsExactly<InvalidOperationException>(() => session.Approve(["cand-unknown"]));

        // Blocked candidate ID is refused
        Assert.ThrowsExactly<InvalidOperationException>(() => session.Approve(["cand-a", "cand-blocked"]));

        // Null approval is refused by TryConsumeApproval
        Assert.IsFalse(session.TryConsumeApproval(null, ["cand-a"], out var nullReason));
        Assert.IsFalse(string.IsNullOrWhiteSpace(nullReason));

        // Approval from another session is refused
        var otherSession = new CleanupSession();
        otherSession.SetCandidates([candA]);
        var otherApproval = otherSession.Approve(["cand-a"]);
        Assert.IsFalse(session.TryConsumeApproval(otherApproval, ["cand-a"], out var crossSessionReason));
        Assert.IsFalse(string.IsNullOrWhiteSpace(crossSessionReason));

        // Order mismatch is refused and invalidates the token
        var orderApproval = session.Approve(["cand-a", "cand-b"]);
        Assert.IsFalse(session.TryConsumeApproval(orderApproval, ["cand-b", "cand-a"], out var orderReason));
        Assert.IsFalse(string.IsNullOrWhiteSpace(orderReason));
        Assert.IsFalse(session.TryConsumeApproval(orderApproval, ["cand-a", "cand-b"], out _));

        // Exact ordered match succeeds once, and a second use of the same token is refused
        var validApproval = session.Approve(["cand-a", "cand-b"]);
        Assert.IsTrue(session.TryConsumeApproval(validApproval, ["cand-a", "cand-b"], out var okReason));
        Assert.IsNull(okReason);

        Assert.IsFalse(session.TryConsumeApproval(validApproval, ["cand-a", "cand-b"], out var reuseReason));
        Assert.IsFalse(string.IsNullOrWhiteSpace(reuseReason));
    }

    [TestMethod]
    public void CleanerRefusesNullCrossSessionMismatchedReusedOrBlockedApprovalsWithoutDeleting()
    {
        // Criterion 4 & Hand Mutation (e) directly on Cleaner.Clean
        using var temp = new TempTestDirectory("optimer-cleaner-token-guard");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        var dirA = temp.CreateSubdirectory(@"Profile\AppData\Local\npm-cache\_cacache");
        var fileA = temp.WriteFile(@"Profile\AppData\Local\npm-cache\_cacache\a.bin", new byte[1024]);
        var dirB = temp.CreateSubdirectory(@"Profile\AppData\Local\npm-cache\_npx");
        var fileB = temp.WriteFile(@"Profile\AppData\Local\npm-cache\_npx\b.bin", new byte[1024]);

        var stampA = FileFacts.Read(dirA).Stamp!.Value;
        var stampB = FileFacts.Read(dirB).Stamp!.Value;

        var candA = new CleanupCandidate("cand-a", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "cacache", dirA, 1024, stampA, true, false, null);
        var candB = new CleanupCandidate("cand-b", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "npx", dirB, 1024, stampB, true, false, null);
        var candBlocked = candA with
        {
            Id = "cand-blocked",
            CategoryId = CleanupCategoryId.DockerWslData,
            Tier = CleanupTier.Personal,
            IsBlocked = true,
            BlockedReason = "Docker is running"
        };

        var catalog = new CleanupCatalog(profile, localAppData);
        var fakeRecycler = new FakeShellRecycler();
        var cleaner = new Cleaner(catalog, new FakeSafetyGate(), new FakeInUseChecker(), fakeRecycler, _ => 100_000_000L);

        var session = new CleanupSession();
        session.SetCandidates([candA, candB, candBlocked]);

        // (a) Null approval
        var nullReport = cleaner.Clean(session, approval: null, ["cand-a"], DeleteMode.RecycleBin);
        Assert.IsFalse(string.IsNullOrWhiteSpace(nullReport.SessionRefusalReason));
        Assert.AreEqual(0, nullReport.Items.Count);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        Assert.IsTrue(File.Exists(fileA));

        // (b) Cross-session approval
        var otherSession = new CleanupSession();
        otherSession.SetCandidates([candA]);
        var otherApproval = otherSession.Approve(["cand-a"]);
        var crossReport = cleaner.Clean(session, otherApproval, ["cand-a"], DeleteMode.RecycleBin);
        Assert.IsFalse(string.IsNullOrWhiteSpace(crossReport.SessionRefusalReason));
        Assert.AreEqual(0, crossReport.Items.Count);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        Assert.IsTrue(File.Exists(fileA));

        // (c) Mismatched candidate order
        var orderApproval = session.Approve(["cand-a", "cand-b"]);
        var orderReport = cleaner.Clean(session, orderApproval, ["cand-b", "cand-a"], DeleteMode.RecycleBin);
        Assert.IsFalse(string.IsNullOrWhiteSpace(orderReport.SessionRefusalReason));
        Assert.AreEqual(0, orderReport.Items.Count);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        Assert.IsTrue(File.Exists(fileA));
        Assert.IsTrue(File.Exists(fileB));

        // (d) Reused approval token after a first run
        var singleUseApproval = session.Approve(["cand-a"]);
        var firstReport = cleaner.Clean(session, singleUseApproval, ["cand-a"], DeleteMode.RecycleBin);
        Assert.IsNull(firstReport.SessionRefusalReason);
        Assert.AreEqual(1, firstReport.Items.Count);
        Assert.AreEqual(1, fakeRecycler.RecycledPaths.Count);

        fakeRecycler.RecycledPaths.Clear();
        var secondReport = cleaner.Clean(session, singleUseApproval, ["cand-a"], DeleteMode.RecycleBin);
        Assert.IsFalse(string.IsNullOrWhiteSpace(secondReport.SessionRefusalReason));
        Assert.AreEqual(0, secondReport.Items.Count);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);

        // (e) Blocked candidate injected into session after approval
        var blockedApproval = new CleanupApproval(session.SessionId, Guid.NewGuid(), ["cand-blocked"]);
        var blockedReport = cleaner.Clean(session, blockedApproval, ["cand-blocked"], DeleteMode.RecycleBin);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        Assert.IsTrue(!string.IsNullOrWhiteSpace(blockedReport.SessionRefusalReason) || blockedReport.Items.Count == 0);
    }

    [TestMethod]
    public void ShellRecyclerPreDeleteAnswerRequiresRecycleFlagAndAbortsPermanentDelete()
    {
        // Hand Mutation (a): PreDeleteAnswer MUST return S_OK (0) only when 0x0080 (TSF_DELETE_RECYCLE_IF_POSSIBLE) is set
        uint recycleFlag = ShellRecycler.RecycleIfPossible;
        Assert.AreEqual(0x0080u, recycleFlag);

        Assert.AreEqual(0, ShellRecycler.PreDeleteAnswer(recycleFlag));
        Assert.AreEqual(0, ShellRecycler.PreDeleteAnswer(recycleFlag | 0x0001u));

        int abortNoFlags = ShellRecycler.PreDeleteAnswer(0u);
        int abortOtherFlags = ShellRecycler.PreDeleteAnswer(0x0040u);
        Assert.IsTrue(abortNoFlags < 0, $"Expected negative HRESULT (E_ABORT) when 0x0080 is absent, got 0x{abortNoFlags:X8}.");
        Assert.AreEqual(unchecked((int)0x80004004), abortNoFlags);
        Assert.AreEqual(unchecked((int)0x80004004), abortOtherFlags);
    }

    [TestMethod]
    public void ShellRecyclerVerifyRecycledItemChecksFileIdentityLogicalBytesAndFileCount()
    {
        // Criterion 3 & Hand Mutation (b)
        using var temp = new TempTestDirectory("optimer-verify-recycle");
        var fileA = temp.WriteFile("item-a.bin", new byte[4096]);
        var fileB = temp.WriteFile("item-b.bin", new byte[4096]);

        var approvedFileA = SafetyTestFactory.CreateApprovedItemFromDisk(fileA);

        // Missing or null recycled path -> LostItemMissingOrMismatched
        Assert.AreEqual(RecycleVerifyStatus.LostItemMissingOrMismatched, ShellRecycler.VerifyRecycledItem(approvedFileA, null).Status);
        Assert.AreEqual(RecycleVerifyStatus.LostItemMissingOrMismatched, ShellRecycler.VerifyRecycledItem(approvedFileA, Path.Combine(temp.RootPath, "missing.bin")).Status);

        // Matching file identity and byte length -> RecycledAndVerified
        var verifiedFile = ShellRecycler.VerifyRecycledItem(approvedFileA, fileA);
        Assert.AreEqual(RecycleVerifyStatus.RecycledAndVerified, verifiedFile.Status);

        // Different FileId (fileB has same length 4096 but different FileId) -> LostItemMissingOrMismatched
        var wrongIdResult = ShellRecycler.VerifyRecycledItem(approvedFileA, fileB);
        Assert.AreEqual(RecycleVerifyStatus.LostItemMissingOrMismatched, wrongIdResult.Status);

        // Mismatched LogicalBytes on file -> LostItemMissingOrMismatched
        var mismatchedFileBytes = SafetyTestFactory.CreateApprovedItem(
            approvedFileA.CanonicalPath,
            approvedFileA.Stamp,
            allocatedBytes: 8192,
            logicalBytes: 8192,
            fileCount: 1,
            approvedFileA.Facts);
        Assert.AreEqual(RecycleVerifyStatus.LostItemMissingOrMismatched, ShellRecycler.VerifyRecycledItem(mismatchedFileBytes, fileA).Status);

        // Directory verification: checks Identity, LogicalBytes, and FileCount
        var dirPath = temp.CreateSubdirectory("cache-dir");
        temp.WriteFile(@"cache-dir\f1.dat", new byte[1000]);
        temp.WriteFile(@"cache-dir\sub\f2.dat", new byte[2500]);

        var approvedDir = SafetyTestFactory.CreateApprovedItemFromDisk(dirPath);
        Assert.AreEqual(3500L, approvedDir.LogicalBytes);
        Assert.AreEqual(2, approvedDir.FileCount);

        var verifiedDir = ShellRecycler.VerifyRecycledItem(approvedDir, dirPath);
        Assert.AreEqual(RecycleVerifyStatus.RecycledAndVerified, verifiedDir.Status);

        // Directory with wrong expected LogicalBytes -> LostItemMissingOrMismatched
        var wrongDirBytes = SafetyTestFactory.CreateApprovedItem(
            approvedDir.CanonicalPath,
            approvedDir.Stamp,
            allocatedBytes: 3500,
            logicalBytes: 9999,
            fileCount: 2,
            approvedDir.Facts);
        Assert.AreEqual(RecycleVerifyStatus.LostItemMissingOrMismatched, ShellRecycler.VerifyRecycledItem(wrongDirBytes, dirPath).Status);

        // Directory with wrong expected FileCount -> LostItemMissingOrMismatched
        var wrongDirCount = SafetyTestFactory.CreateApprovedItem(
            approvedDir.CanonicalPath,
            approvedDir.Stamp,
            allocatedBytes: 3500,
            logicalBytes: 3500,
            fileCount: 3,
            approvedDir.Facts);
        Assert.AreEqual(RecycleVerifyStatus.LostItemMissingOrMismatched, ShellRecycler.VerifyRecycledItem(wrongDirCount, dirPath).Status);
    }

    [TestMethod]
    public void CleanerDowngradesPermanentModeToRecycleBinForPersonalItems()
    {
        // Criterion 3 & Hand Mutation (d)
        using var temp = new TempTestDirectory("optimer-cleaner-downgrade");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        var nmDir = temp.CreateSubdirectory(@"Profile\work\app\node_modules");
        temp.WriteFile(@"Profile\work\app\node_modules\pkg.js", new byte[2048]);

        var catalog = new CleanupCatalog(profile, localAppData);
        var nmFacts = FileFacts.Read(nmDir);
        Assert.IsTrue(nmFacts.Succeeded && nmFacts.Stamp.HasValue);

        var candidate = new CleanupCandidate(
            Id: "nm-1",
            CategoryId: CleanupCategoryId.NodeModules,
            Tier: CleanupTier.Personal,
            DisplayName: "app/node_modules",
            TargetPath: nmDir,
            SizeBytes: 2048,
            ScanStamp: nmFacts.Stamp.Value,
            PreSelected: false,
            IsBlocked: false,
            BlockedReason: null);

        var session = new CleanupSession();
        session.SetCandidates([candidate]);
        var approval = session.Approve(["nm-1"]);

        var fakeGate = new FakeSafetyGate();
        var fakeInUse = new FakeInUseChecker();
        var fakeRecycler = new FakeShellRecycler();

        var cleaner = new Cleaner(catalog, fakeGate, fakeInUse, fakeRecycler, _ => 100_000_000L);
        var report = cleaner.Clean(session, approval, ["nm-1"], DeleteMode.Permanent);

        Assert.IsNull(report.SessionRefusalReason);
        Assert.IsFalse(report.SessionAbortedOnLostItem);
        Assert.AreEqual(1, report.Items.Count);

        var item = report.Items[0];
        Assert.AreEqual(DeleteMode.Permanent, item.RequestedMode);
        Assert.AreEqual(DeleteMode.RecycleBin, item.EffectiveMode);
        Assert.IsTrue(item.ModeDowngradedToRecycleBin);
        Assert.AreEqual(ItemCleanOutcome.DeletedToRecycleBin, item.Outcome);
        Assert.AreEqual(1, fakeRecycler.RecycledPaths.Count);
    }

    [TestMethod]
    public void CleanerDeletesRegenerableCachePermanentlyWithoutEnteringReparsePoint()
    {
        // Criterion 3: Permanent delete runs only on regenerable caches and never enters a reparse point
        using var temp = new TempTestDirectory("optimer-cleaner-perm");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");

        var cacheDir = temp.CreateSubdirectory(@"Profile\AppData\Local\uv\cache");
        var cacheFile = temp.WriteFile(@"Profile\AppData\Local\uv\cache\wheel\pkg.whl", new byte[4096]);

        // External target directory linked via a junction inside the cache
        var externalProtected = temp.CreateSubdirectory("ExternalKeep");
        var externalFile = temp.WriteFile(@"ExternalKeep\must-survive.txt", [1, 2, 3, 4, 5]);
        var junctionInCache = Path.Combine(cacheDir, "linked-junction");
        SafetyTestFactory.CreateDirectoryJunction(junctionInCache, externalProtected);

        var catalog = new CleanupCatalog(profile, localAppData);
        var cacheFacts = FileFacts.Read(cacheDir);
        Assert.IsTrue(cacheFacts.Succeeded && cacheFacts.Stamp.HasValue);

        var candidate = new CleanupCandidate(
            Id: "uv-cache",
            CategoryId: CleanupCategoryId.UvCache,
            Tier: CleanupTier.Regenerable,
            DisplayName: "uv cache",
            TargetPath: cacheDir,
            SizeBytes: 4096,
            ScanStamp: cacheFacts.Stamp.Value,
            PreSelected: true,
            IsBlocked: false,
            BlockedReason: null);

        var session = new CleanupSession();
        session.SetCandidates([candidate]);
        var approval = session.Approve(["uv-cache"]);

        var fakeGate = new FakeSafetyGate();
        var fakeInUse = new FakeInUseChecker();
        var fakeRecycler = new FakeShellRecycler();

        var cleaner = new Cleaner(catalog, fakeGate, fakeInUse, fakeRecycler, _ => 100_000_000L);
        var report = cleaner.Clean(session, approval, ["uv-cache"], DeleteMode.Permanent);

        Assert.AreEqual(1, report.Items.Count);
        var item = report.Items[0];
        Assert.AreEqual(ItemCleanOutcome.DeletedPermanently, item.Outcome);
        Assert.AreEqual(DeleteMode.Permanent, item.EffectiveMode);
        Assert.IsFalse(item.ModeDowngradedToRecycleBin);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count, "Permanent delete must not call IShellRecycler.");

        // Cache file and directory are removed, while the external file behind the junction is untouched!
        Assert.IsFalse(File.Exists(cacheFile));
        Assert.IsTrue(File.Exists(externalFile), "File inside junction target outside cache must never be deleted!");
    }

    [TestMethod]
    public void CleanerStopsSessionImmediatelyWhenRecycleBinVerificationReportsLostItem()
    {
        // Criterion 3 & Hand Mutation (c)
        using var temp = new TempTestDirectory("optimer-cleaner-lost");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");

        var dir1 = temp.CreateSubdirectory(@"Profile\AppData\Local\npm-cache\_cacache");
        var file1 = temp.WriteFile(@"Profile\AppData\Local\npm-cache\_cacache\a.bin", new byte[1024]);
        var dir2 = temp.CreateSubdirectory(@"Profile\AppData\Local\npm-cache\_npx");
        var file2 = temp.WriteFile(@"Profile\AppData\Local\npm-cache\_npx\b.bin", new byte[1024]);

        var stamp1 = FileFacts.Read(dir1).Stamp!.Value;
        var stamp2 = FileFacts.Read(dir2).Stamp!.Value;

        var cand1 = new CleanupCandidate("c1", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "cacache", dir1, 1024, stamp1, true, false, null);
        var cand2 = new CleanupCandidate("c2", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "npx", dir2, 1024, stamp2, true, false, null);

        var session = new CleanupSession();
        session.SetCandidates([cand1, cand2]);
        var approval = session.Approve(["c1", "c2"]);

        var fakeGate = new FakeSafetyGate();
        var fakeInUse = new FakeInUseChecker();
        var fakeRecycler = new FakeShellRecycler
        {
            StatusToReturn = RecycleVerifyStatus.LostItemMissingOrMismatched
        };

        var cleaner = new Cleaner(catalog: new CleanupCatalog(profile, localAppData), fakeGate, fakeInUse, fakeRecycler, _ => 100_000_000L);
        var report = cleaner.Clean(session, approval, ["c1", "c2"], DeleteMode.RecycleBin);

        Assert.IsTrue(report.SessionAbortedOnLostItem);
        Assert.AreEqual(1, report.Items.Count, "Session must stop immediately after item 1 is lost; item 2 must not be processed.");
        Assert.AreEqual("c1", report.Items[0].CandidateId);
        Assert.AreEqual(ItemCleanOutcome.LostInRecycleBin, report.Items[0].Outcome);
        Assert.AreEqual(1, fakeRecycler.RecycledPaths.Count);
        Assert.IsTrue(File.Exists(file2));
        Assert.IsTrue(File.Exists(file1));
    }

    [TestMethod]
    public void CleanerSkipsDuplicateInstallerWhenKeptCopyWasRemovedOrModifiedAfterScan()
    {
        // Criterion 5 & Hand Mutation (f)
        using var temp = new TempTestDirectory("optimer-cleaner-dup");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        temp.CreateSubdirectory(@"Profile\Downloads");

        byte[] content = [10, 20, 30, 40, 50, 60, 70, 80];
        var dupFile = temp.WriteFile(@"Profile\Downloads\installer-old.msi", content, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        var keptFile = temp.WriteFile(@"Profile\Downloads\installer-new.msi", content, new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc));

        var dupStamp = FileFacts.Read(dupFile).Stamp!.Value;
        var keptStamp = FileFacts.Read(keptFile).Stamp!.Value;

        var candidate = new CleanupCandidate(
            Id: "dup-1",
            CategoryId: CleanupCategoryId.DuplicateInstallers,
            Tier: CleanupTier.Personal,
            DisplayName: "installer-old.msi",
            TargetPath: dupFile,
            SizeBytes: content.Length,
            ScanStamp: dupStamp,
            PreSelected: false,
            IsBlocked: false,
            BlockedReason: null,
            KeptDuplicatePath: keptFile,
            KeptDuplicateStamp: keptStamp);

        // Modify the kept copy after scan before running Clean
        File.WriteAllBytes(keptFile, [10, 20, 30, 40, 50, 60, 70, 99]);

        var session = new CleanupSession();
        session.SetCandidates([candidate]);
        var approval = session.Approve(["dup-1"]);

        var fakeRecycler = new FakeShellRecycler();
        var cleaner = new Cleaner(new CleanupCatalog(profile, localAppData), new FakeSafetyGate(), new FakeInUseChecker(), fakeRecycler, _ => 100_000_000L);

        var report = cleaner.Clean(session, approval, ["dup-1"], DeleteMode.RecycleBin);
        Assert.AreEqual(1, report.Items.Count);
        Assert.AreEqual(ItemCleanOutcome.SkippedKeptCopyMissingOrChanged, report.Items[0].Outcome);
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        Assert.IsTrue(File.Exists(dupFile), "Duplicate file must not be deleted when kept copy changed.");
    }

    [TestMethod]
    public void CleanerSkipsDockerWslWhenDockerProcessStartsAfterScanAndSkipsInUseItems()
    {
        using var temp = new TempTestDirectory("optimer-cleaner-docker-inuse");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        var dockerDir = temp.CreateSubdirectory(@"Profile\AppData\Local\Docker\wsl");
        temp.WriteFile(@"Profile\AppData\Local\Docker\wsl\ext4.vhdx", new byte[2048]);

        var dockerStamp = FileFacts.Read(dockerDir).Stamp!.Value;
        var dockerCand = new CleanupCandidate(
            Id: "docker-wsl",
            CategoryId: CleanupCategoryId.DockerWslData,
            Tier: CleanupTier.Personal,
            DisplayName: "Docker WSL",
            TargetPath: dockerDir,
            SizeBytes: 2048,
            ScanStamp: dockerStamp,
            PreSelected: false,
            IsBlocked: false,
            BlockedReason: null);

        var session = new CleanupSession();
        session.SetCandidates([dockerCand]);
        var approval = session.Approve(["docker-wsl"]);

        var fakeRecycler = new FakeShellRecycler();
        var dockerChecker = new FakeDockerWslChecker(["vmmemWSL"]);
        var cleaner = new Cleaner(
            new CleanupCatalog(profile, localAppData),
            new FakeSafetyGate(),
            new FakeInUseChecker(),
            fakeRecycler,
            _ => 100_000_000L,
            dockerChecker);

        var report = cleaner.Clean(session, approval, ["docker-wsl"], DeleteMode.RecycleBin);
        Assert.AreEqual(1, report.Items.Count);
        Assert.AreEqual(ItemCleanOutcome.SkippedInUse, report.Items[0].Outcome);
        Assert.IsTrue(report.Items[0].BlockingProcesses.Any(p => p.Contains("vmmemWSL", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
    }

    [TestMethod]
    public void CleanerRefusesEverySafetyGateRefusalReasonAndSkipsWhenInUseCheckerReportsHolders()
    {
        // Criterion 2: every Ambysto.Kit.Safety RefusalReason row is refused before any delete, and in-use items name blocking process
        using var temp = new TempTestDirectory("optimer-cleaner-gate-reasons");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        var cacheDir = temp.CreateSubdirectory(@"Profile\AppData\Local\pip\Cache");
        temp.WriteFile(@"Profile\AppData\Local\pip\Cache\http.bin", new byte[512]);
        var stamp = FileFacts.Read(cacheDir).Stamp!.Value;

        var candidate = new CleanupCandidate(
            Id: "pip-cache",
            CategoryId: CleanupCategoryId.PipCache,
            Tier: CleanupTier.Regenerable,
            DisplayName: "pip cache",
            TargetPath: cacheDir,
            SizeBytes: 512,
            ScanStamp: stamp,
            PreSelected: true,
            IsBlocked: false,
            BlockedReason: null);

        var catalog = new CleanupCatalog(profile, localAppData);
        var fakeRecycler = new FakeShellRecycler();

        foreach (var reason in Enum.GetValues<RefusalReason>())
        {
            var session = new CleanupSession();
            session.SetCandidates([candidate]);
            var approval = session.Approve(["pip-cache"]);

            var refusingGate = new FakeSafetyGate { RefusalToReturn = reason };
            var cleaner = new Cleaner(catalog, refusingGate, new FakeInUseChecker(), fakeRecycler, _ => 100_000_000L);
            var report = cleaner.Clean(session, approval, ["pip-cache"], DeleteMode.RecycleBin);

            Assert.AreEqual(1, report.Items.Count);
            Assert.AreEqual(ItemCleanOutcome.SkippedSafetyGateRefused, report.Items[0].Outcome, $"Failed for reason {reason}");
            Assert.AreEqual(reason, report.Items[0].GateRefusalReason);
            Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        }

        // InUseChecker reports blocking process -> SkippedInUse with process name and PID
        var inUseSession = new CleanupSession();
        inUseSession.SetCandidates([candidate]);
        var inUseApproval = inUseSession.Approve(["pip-cache"]);

        var inUseChecker = new FakeInUseChecker
        {
            Holders = [new InUseHolder(4242, "python.exe", "open file")]
        };
        var inUseCleaner = new Cleaner(catalog, new FakeSafetyGate(), inUseChecker, fakeRecycler, _ => 100_000_000L);
        var inUseReport = inUseCleaner.Clean(inUseSession, inUseApproval, ["pip-cache"], DeleteMode.RecycleBin);

        Assert.AreEqual(1, inUseReport.Items.Count);
        Assert.AreEqual(ItemCleanOutcome.SkippedInUse, inUseReport.Items[0].Outcome);
        Assert.IsTrue(inUseReport.Items[0].BlockingProcesses.Any(b => b.Contains("python.exe", StringComparison.OrdinalIgnoreCase) && b.Contains("4242", StringComparison.Ordinal)));
        Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
    }

    [TestMethod]
    public void CleanupStoreResetsDeleteModeAfterRunAndOnWindowClose()
    {
        using var temp = new TempTestDirectory("optimer-store");
        var profile = temp.CreateSubdirectory("Profile");
        var localAppData = temp.CreateSubdirectory(@"Profile\AppData\Local");
        temp.WriteFile(@"Profile\AppData\Local\yarn\Cache\v6\pkg.tgz", new byte[1024]);

        var catalog = new CleanupCatalog(profile, localAppData);
        var measurer = new DiskMeasurer(catalog, _ => (100_000_000L, 500_000_000L));
        var fakeInUse = new FakeInUseChecker();
        var scanner = new ApprovalScanner(catalog, fakeInUse, new FakeDockerWslChecker([]));
        var cleaner = new Cleaner(catalog, new FakeSafetyGate(), fakeInUse, new FakeShellRecycler(), _ => 100_001_024L);

        var store = new CleanupStore(catalog, measurer, scanner, cleaner);
        var measureReport = store.RunMeasure();
        Assert.AreEqual(1, measureReport.RegenerableCaches.Count);

        store.Session.CurrentDeleteMode = DeleteMode.Permanent;
        var candidateId = measureReport.RegenerableCaches[0].Candidate.Id;
        var runReport = store.ApproveAndClean([candidateId], DeleteMode.Permanent);

        Assert.IsNotNull(store.LatestRunReport);
        Assert.AreEqual(1, runReport.Items.Count);
        Assert.AreEqual(DeleteMode.RecycleBin, store.Session.CurrentDeleteMode, "DeleteMode must reset to RecycleBin after every run.");

        store.Session.CurrentDeleteMode = DeleteMode.Permanent;
        store.OnWindowClosed();
        Assert.AreEqual(DeleteMode.RecycleBin, store.Session.CurrentDeleteMode, "DeleteMode must reset to RecycleBin when Cleanup window closes.");
    }

    [TestMethod]
    public void RealSafetyGateRefusesSessionZeroWhenNotInteractive()
    {
        using var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
        if (currentProcess.SessionId != 0)
        {
            return;
        }

        var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var realLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var catalog = new CleanupCatalog(realProfile, realLocal);
        var context = catalog.CreateSafetyContext();
        var gate = new SafetyGate(context, new OptimerAllowedRootRule(catalog));

        var tempCacheDir = Path.Combine(realLocal, "npm-cache", "_cacache");
        Directory.CreateDirectory(tempCacheDir);
        var testFile = Path.Combine(tempCacheDir, $"session0-probe-{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(testFile, [1, 2, 3, 4]);
        try
        {
            var stamp = FileFacts.Read(testFile).Stamp!.Value;
            var res = gate.Check(new GateRequest(testFile, stamp));
            Assert.IsFalse(res.IsApproved);
            Assert.AreEqual(RefusalReason.NotInteractive, res.Reason);

            var cand = new CleanupCandidate(
                Id: "s0-cand",
                CategoryId: CleanupCategoryId.NpmCache,
                Tier: CleanupTier.Regenerable,
                DisplayName: "npm cache",
                TargetPath: testFile,
                SizeBytes: 4,
                ScanStamp: stamp,
                PreSelected: true,
                IsBlocked: false,
                BlockedReason: null);

            var session = new CleanupSession();
            session.SetCandidates([cand]);
            var approval = session.Approve(["s0-cand"]);

            var fakeRecycler = new FakeShellRecycler();
            var realCleaner = new Cleaner(catalog, gate, new InUseChecker(), fakeRecycler, _ => 100_000_000L);
            var report = realCleaner.Clean(session, approval, ["s0-cand"], DeleteMode.RecycleBin);

            Assert.AreEqual(1, report.Items.Count);
            Assert.AreEqual(ItemCleanOutcome.SkippedSafetyGateRefused, report.Items[0].Outcome);
            Assert.AreEqual(RefusalReason.NotInteractive, report.Items[0].GateRefusalReason);
            Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);
        }
        finally
        {
            if (File.Exists(testFile))
            {
                File.Delete(testFile);
            }
        }
    }

    [TestMethod]
    [TestCategory("Console")]
    public void RealCleanerInConsoleSessionRefusesSafetyViolationsAndSkipsInUseItems()
    {
        var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var realLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var catalog = new CleanupCatalog(realProfile, realLocal);
        var context = catalog.CreateSafetyContext();
        var gate = new SafetyGate(context, new OptimerAllowedRootRule(catalog));
        var fakeRecycler = new FakeShellRecycler();
        var cleaner = new Cleaner(catalog, gate, new InUseChecker(), fakeRecycler, _ => 100_000_000L);

        var cacheRoot = Path.Combine(realLocal, "npm-cache", "_cacache");
        Directory.CreateDirectory(cacheRoot);
        var runDir = Path.Combine(cacheRoot, $"console-gate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runDir);

        var protectedOptimerDir = Path.Combine(realLocal, "Ambysto", "Optimer");
        Directory.CreateDirectory(protectedOptimerDir);
        var protectedFile = Path.Combine(protectedOptimerDir, $"protected-{Guid.NewGuid():N}.dat");
        File.WriteAllBytes(protectedFile, [1, 2, 3, 4]);

        var docsDir = Path.Combine(realProfile, "Documents");
        Directory.CreateDirectory(docsDir);
        var outsideAllowedFile = Path.Combine(docsDir, $"outside-allowed-{Guid.NewGuid():N}.txt");
        File.WriteAllBytes(outsideAllowedFile, [5, 6, 7, 8]);

        var changedFile = Path.Combine(runDir, "changed-after-scan.bin");
        File.WriteAllBytes(changedFile, [1, 2, 3, 4]);

        var longSubDir = Path.Combine(runDir, new string('a', 120), new string('b', 120));
        Directory.CreateDirectory($@"\\?\{longSubDir}");
        var longFile = Path.Combine(longSubDir, "longfile.bin");
        File.WriteAllBytes($@"\\?\{longFile}", [9, 10]);

        var junctionTarget = Path.Combine(runDir, "junction-target");
        Directory.CreateDirectory(junctionTarget);
        var junctionLink = Path.Combine(runDir, "junction-link");
        SafetyTestFactory.CreateDirectoryJunction(junctionLink, junctionTarget);

        var inUseDir = Path.Combine(runDir, "inuse-sub");
        Directory.CreateDirectory(inUseDir);
        var inUseFile = Path.Combine(inUseDir, "held.bin");
        File.WriteAllBytes(inUseFile, [42, 43, 44]);

        System.Diagnostics.Process? holderProc = null;
        try
        {
            // 1. Direct gate check on junction refuses with LinkOrSpecialFile
            var dummyStamp = FileFacts.Read(junctionTarget).Stamp!.Value;
            var junctionGateRes = gate.Check(new GateRequest(junctionLink, dummyStamp));
            Assert.IsFalse(junctionGateRes.IsApproved);
            Assert.AreEqual(RefusalReason.LinkOrSpecialFile, junctionGateRes.Reason);

            // 2. Cleaner with real SafetyGate + InUseChecker on protected, outside-allowed, changed-since-scan, path-too-long, and in-use
            var protectedStamp = FileFacts.Read(protectedFile).Stamp!.Value;
            var outsideStamp = FileFacts.Read(outsideAllowedFile).Stamp!.Value;
            var changedStamp = FileFacts.Read(changedFile).Stamp!.Value;
            var longDirRoot = Path.Combine(runDir, new string('a', 120));
            var longStamp = FileFacts.Read(longDirRoot).Stamp!.Value;
            var inUseStamp = FileFacts.Read(inUseDir).Stamp!.Value;

            // Modify changedFile after recording its scan stamp
            File.WriteAllBytes(changedFile, [1, 2, 3, 4, 5, 6, 7, 8, 9]);

            var holderPsi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
            {
                WorkingDirectory = inUseDir,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            holderProc = System.Diagnostics.Process.Start(holderPsi);
            Assert.IsNotNull(holderProc);

            var candidates = new List<CleanupCandidate>
            {
                new("c-prot", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "prot", protectedFile, 4, protectedStamp, true, false, null),
                new("c-out", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "out", outsideAllowedFile, 4, outsideStamp, true, false, null),
                new("c-chg", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "chg", changedFile, 4, changedStamp, true, false, null),
                new("c-long", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "long", longDirRoot, 2, longStamp, true, false, null),
                new("c-inuse", CleanupCategoryId.NpmCache, CleanupTier.Regenerable, "inuse", inUseDir, 3, inUseStamp, true, false, null),
            };

            var session = new CleanupSession();
            session.SetCandidates(candidates);
            var ids = new[] { "c-prot", "c-out", "c-chg", "c-long", "c-inuse" };
            var approval = session.Approve(ids);

            var report = cleaner.Clean(session, approval, ids, DeleteMode.RecycleBin);
            Assert.AreEqual(5, report.Items.Count);
            Assert.AreEqual(0, fakeRecycler.RecycledPaths.Count);

            var byId = report.Items.ToDictionary(i => i.CandidateId, StringComparer.Ordinal);
            Assert.AreEqual(RefusalReason.Protected, byId["c-prot"].GateRefusalReason);
            Assert.AreEqual(RefusalReason.NotAllowed, byId["c-out"].GateRefusalReason);
            Assert.AreEqual(RefusalReason.ChangedSinceScan, byId["c-chg"].GateRefusalReason);
            Assert.AreEqual(RefusalReason.PathTooLong, byId["c-long"].GateRefusalReason);

            Assert.AreEqual(ItemCleanOutcome.SkippedInUse, byId["c-inuse"].Outcome);
            Assert.IsTrue(byId["c-inuse"].BlockingProcesses.Count > 0, "Expected InUseChecker to report external child process holding working directory.");
        }
        finally
        {
            if (holderProc is not null)
            {
                try
                {
                    if (!holderProc.HasExited)
                    {
                        holderProc.Kill(entireProcessTree: true);
                        holderProc.WaitForExit(3000);
                    }
                }
                catch (InvalidOperationException)
                {
                }
                finally
                {
                    holderProc.Dispose();
                }
            }
            if (File.Exists(protectedFile))
            {
                File.Delete(protectedFile);
            }

            if (File.Exists(outsideAllowedFile))
            {
                File.Delete(outsideAllowedFile);
            }

            if (Directory.Exists(junctionLink))
            {
                Directory.Delete(junctionLink, recursive: false);
            }

            if (File.Exists($@"\\?\{longFile}"))
            {
                File.Delete($@"\\?\{longFile}");
            }

            if (Directory.Exists($@"\\?\{longSubDir}"))
            {
                Directory.Delete($@"\\?\{longSubDir}", recursive: false);
            }

            var midLong = Path.Combine(runDir, new string('a', 120));
            if (Directory.Exists($@"\\?\{midLong}"))
            {
                Directory.Delete($@"\\?\{midLong}", recursive: false);
            }

            if (Directory.Exists(runDir))
            {
                Directory.Delete(runDir, recursive: true);
            }
        }
    }

    [TestMethod]
    [TestCategory("Admin")]
    public void RealSafetyGateRefusesWhenRunningElevated()
    {
        var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var realLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var catalog = new CleanupCatalog(realProfile, realLocal);
        var context = catalog.CreateSafetyContext();
        var gate = new SafetyGate(context, new OptimerAllowedRootRule(catalog));

        var tempCacheDir = Path.Combine(realLocal, "npm-cache", "_cacache");
        Directory.CreateDirectory(tempCacheDir);
        var testFile = Path.Combine(tempCacheDir, $"admin-probe-{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(testFile, [1, 2, 3, 4]);
        try
        {
            var stamp = FileFacts.Read(testFile).Stamp!.Value;
            var res = gate.Check(new GateRequest(testFile, stamp));
            Assert.IsFalse(res.IsApproved);
            Assert.AreEqual(RefusalReason.Elevated, res.Reason);
        }
        finally
        {
            if (File.Exists(testFile))
            {
                File.Delete(testFile);
            }
        }
    }

    [TestMethod]
    [TestCategory("Console")]
    public void RealShellRecyclerMovesApprovedCatalogFileToRecycleBinAndVerifiesDollarRItemInConsoleSession()
    {
        var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var realLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var catalog = new CleanupCatalog(realProfile, realLocal);
        var context = catalog.CreateSafetyContext();
        var gate = new SafetyGate(context, new OptimerAllowedRootRule(catalog));

        var cacheDir = Path.Combine(realLocal, "npm-cache", "_cacache");
        Directory.CreateDirectory(cacheDir);
        var testFile = Path.Combine(cacheDir, $"console-recycle-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(testFile, new byte[2048]);
        string? recycledPath = null;

        try
        {
            var facts = FileFacts.Read(testFile);
            Assert.IsTrue(facts.Succeeded && facts.Stamp.HasValue);

            var gateResult = gate.Check(new GateRequest(testFile, facts.Stamp.Value));
            Assert.IsTrue(gateResult.IsApproved, $"SafetyGate refused in console session: {gateResult.Reason} {gateResult.Detail}");
            Assert.IsNotNull(gateResult.Approved);

            var recycler = new ShellRecycler();
            var recycleResult = recycler.MoveToRecycleBinAndVerify(gateResult.Approved);
            recycledPath = recycleResult.RecycledPath;

            Assert.AreEqual(RecycleVerifyStatus.RecycledAndVerified, recycleResult.Status, recycleResult.Detail);
            Assert.IsFalse(File.Exists(testFile));
            Assert.IsNotNull(recycledPath);
            Assert.IsTrue(File.Exists(recycledPath));
        }
        finally
        {
            if (File.Exists(testFile))
            {
                File.Delete(testFile);
            }

            if (!string.IsNullOrEmpty(recycledPath))
            {
                if (File.Exists(recycledPath))
                {
                    File.Delete(recycledPath);
                }

                var dir = Path.GetDirectoryName(recycledPath);
                var name = Path.GetFileName(recycledPath);
                if (!string.IsNullOrEmpty(dir) && name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
                {
                    var dollarI = Path.Combine(dir, string.Concat("$I", name.AsSpan(2)));
                    if (File.Exists(dollarI))
                    {
                        File.Delete(dollarI);
                    }
                }
            }
        }
    }

    private sealed class FakeSafetyGate : ISafetyGate
    {
        public RefusalReason? RefusalToReturn { get; set; }

        public GateResult Check(GateRequest request)
        {
            if (RefusalToReturn is RefusalReason refusal)
            {
                return SafetyTestFactory.CreateRefusedGateResult(refusal, "Refused in test");
            }

            var approved = SafetyTestFactory.CreateApprovedItemFromDisk(request.Path);
            return SafetyTestFactory.CreateApprovedGateResult(approved);
        }
    }

    private sealed class FakeInUseChecker : IInUseChecker
    {
        public IReadOnlyList<InUseHolder> Holders { get; set; } = [];

        public InUseResult Check(ApprovedItem item) =>
            SafetyTestFactory.CreateInUseResult(Holders);
    }

    private sealed class FakeShellRecycler : IShellRecycler
    {
        public RecycleVerifyStatus StatusToReturn { get; set; } = RecycleVerifyStatus.RecycledAndVerified;
        public List<string> RecycledPaths { get; } = [];

        public RecycleOperationResult MoveToRecycleBinAndVerify(ApprovedItem approved)
        {
            RecycledPaths.Add(approved.CanonicalPath);
            return new RecycleOperationResult(StatusToReturn, approved.CanonicalPath, null);
        }
    }

    private sealed class FakeDockerWslChecker : IDockerWslProcessChecker
    {
        private readonly IReadOnlyList<string> _processes;

        public FakeDockerWslChecker(IReadOnlyList<string> processes) => _processes = processes;

        public IReadOnlyList<string> GetRunningDockerOrWslProcesses() => _processes;
    }
}
