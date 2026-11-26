using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed partial class Cleaner
{
    private readonly CleanupCatalog _catalog;
    private readonly ISafetyGate _safetyGate;
    private readonly IInUseChecker _inUseChecker;
    private readonly IShellRecycler _shellRecycler;
    private readonly Func<string, long> _freeDiskBytesProvider;
    private readonly IDockerWslProcessChecker _dockerWslProcessChecker;

    public Cleaner(
        CleanupCatalog catalog,
        SafetyGate safetyGate,
        InUseChecker inUseChecker,
        IShellRecycler shellRecycler,
        Func<string, long>? freeDiskBytesProvider = null,
        IDockerWslProcessChecker? dockerWslProcessChecker = null)
        : this(
            catalog,
            new SafetyGateAdapter(safetyGate ?? throw new ArgumentNullException(nameof(safetyGate))),
            new InUseCheckerAdapter(inUseChecker ?? throw new ArgumentNullException(nameof(inUseChecker))),
            shellRecycler,
            freeDiskBytesProvider,
            dockerWslProcessChecker)
    {
    }

    public Cleaner(
        CleanupCatalog catalog,
        ISafetyGate safetyGate,
        IInUseChecker inUseChecker,
        IShellRecycler shellRecycler,
        Func<string, long>? freeDiskBytesProvider = null,
        IDockerWslProcessChecker? dockerWslProcessChecker = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(safetyGate);
        ArgumentNullException.ThrowIfNull(inUseChecker);
        ArgumentNullException.ThrowIfNull(shellRecycler);

        _catalog = catalog;
        _safetyGate = safetyGate;
        _inUseChecker = inUseChecker;
        _shellRecycler = shellRecycler;
        _freeDiskBytesProvider = freeDiskBytesProvider ?? DefaultFreeDiskBytesProvider;
        _dockerWslProcessChecker = dockerWslProcessChecker ?? new ApprovalScanner.LiveDockerWslProcessChecker();
    }

    public CleanupRunReport Clean(
        CleanupSession session,
        CleanupApproval? approval,
        IReadOnlyList<string> selectedCandidateIds,
        DeleteMode requestedMode)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(selectedCandidateIds);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var freeBefore = _freeDiskBytesProvider(_catalog.UserProfilePath);

        try
        {
            if (!session.TryConsumeApproval(approval, selectedCandidateIds, out var refusalReason))
            {
                return new CleanupRunReport(
                    StartedAtUtc: startedAtUtc,
                    FinishedAtUtc: DateTimeOffset.UtcNow,
                    FreeBytesBefore: freeBefore,
                    FreeBytesAfter: freeBefore,
                    SessionAbortedOnLostItem: false,
                    SessionRefusalReason: refusalReason ?? "Invalid cleanup approval token.",
                    Items: []);
            }

            var candidateById = session.Candidates.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var itemResults = new List<CleanupItemResult>(selectedCandidateIds.Count);
            bool abortedOnLostItem = false;

            foreach (var candidateId in selectedCandidateIds)
            {
                var candidate = candidateById[candidateId];
                bool modeDowngraded = requestedMode == DeleteMode.Permanent && candidate.Tier == CleanupTier.Personal;
                var effectiveMode = candidate.Tier == CleanupTier.Personal
                    ? DeleteMode.RecycleBin
                    : requestedMode;

                // 1. Duplicate installers: re-verify the newest kept copy still exists and matches its scan stamp
                if (candidate.CategoryId == CleanupCategoryId.DuplicateInstallers)
                {
                    if (string.IsNullOrWhiteSpace(candidate.KeptDuplicatePath)
                        || candidate.KeptDuplicateStamp is null
                        || !VerifyKeptCopyUnchanged(candidate.KeptDuplicatePath, candidate.KeptDuplicateStamp.Value))
                    {
                        itemResults.Add(new CleanupItemResult(
                            CandidateId: candidate.Id,
                            TargetPath: candidate.TargetPath,
                            Tier: candidate.Tier,
                            RequestedMode: requestedMode,
                            EffectiveMode: effectiveMode,
                            ModeDowngradedToRecycleBin: modeDowngraded,
                            Outcome: ItemCleanOutcome.SkippedKeptCopyMissingOrChanged,
                            BytesReclaimed: 0L,
                            GateRefusalReason: null,
                            BlockingProcesses: [],
                            Detail: "Kept newest installer copy was removed or modified after scan."));
                        continue;
                    }
                }

                // 2. Docker WSL data: re-verify no Docker or WSL processes started after scan
                if (candidate.CategoryId == CleanupCategoryId.DockerWslData)
                {
                    var runningDocker = _dockerWslProcessChecker.GetRunningDockerOrWslProcesses();
                    if (runningDocker.Count > 0)
                    {
                        itemResults.Add(new CleanupItemResult(
                            CandidateId: candidate.Id,
                            TargetPath: candidate.TargetPath,
                            Tier: candidate.Tier,
                            RequestedMode: requestedMode,
                            EffectiveMode: effectiveMode,
                            ModeDowngradedToRecycleBin: modeDowngraded,
                            Outcome: ItemCleanOutcome.SkippedInUse,
                            BytesReclaimed: 0L,
                            GateRefusalReason: null,
                            BlockingProcesses: runningDocker,
                            Detail: "Docker Desktop or WSL is running."));
                        continue;
                    }
                }

                // 3. Mandatory Ambysto.Kit.Safety.SafetyGate check immediately before deletion
                var gateResult = _safetyGate.Check(new GateRequest(candidate.TargetPath, candidate.ScanStamp));
                if (!gateResult.IsApproved || gateResult.Approved is null)
                {
                    itemResults.Add(new CleanupItemResult(
                        CandidateId: candidate.Id,
                        TargetPath: candidate.TargetPath,
                        Tier: candidate.Tier,
                        RequestedMode: requestedMode,
                        EffectiveMode: effectiveMode,
                        ModeDowngradedToRecycleBin: modeDowngraded,
                        Outcome: ItemCleanOutcome.SkippedSafetyGateRefused,
                        BytesReclaimed: 0L,
                        GateRefusalReason: gateResult.Reason,
                        BlockingProcesses: [],
                        Detail: gateResult.Detail));
                    continue;
                }

                var approved = gateResult.Approved;

                // 4. Mandatory Ambysto.Kit.Safety.InUseChecker check immediately before deletion
                var inUseResult = _inUseChecker.Check(approved);
                if (inUseResult.Holders.Count > 0)
                {
                    var holderLabels = inUseResult.Holders
                        .Select(h => $"{h.ImageName ?? "process"} (PID {h.ProcessId})")
                        .ToList();
                    itemResults.Add(new CleanupItemResult(
                        CandidateId: candidate.Id,
                        TargetPath: candidate.TargetPath,
                        Tier: candidate.Tier,
                        RequestedMode: requestedMode,
                        EffectiveMode: effectiveMode,
                        ModeDowngradedToRecycleBin: modeDowngraded,
                        Outcome: ItemCleanOutcome.SkippedInUse,
                        BytesReclaimed: 0L,
                        GateRefusalReason: null,
                        BlockingProcesses: holderLabels,
                        Detail: $"Item is in use by {string.Join(", ", holderLabels)}."));
                    continue;
                }

                // 5. Execute deletion
                if (effectiveMode == DeleteMode.RecycleBin)
                {
                    var recycleRes = _shellRecycler.MoveToRecycleBinAndVerify(approved);
                    if (recycleRes.Status == RecycleVerifyStatus.LostItemMissingOrMismatched)
                    {
                        itemResults.Add(new CleanupItemResult(
                            CandidateId: candidate.Id,
                            TargetPath: candidate.TargetPath,
                            Tier: candidate.Tier,
                            RequestedMode: requestedMode,
                            EffectiveMode: effectiveMode,
                            ModeDowngradedToRecycleBin: modeDowngraded,
                            Outcome: ItemCleanOutcome.LostInRecycleBin,
                            BytesReclaimed: 0L,
                            GateRefusalReason: null,
                            BlockingProcesses: [],
                            Detail: recycleRes.Detail));
                        abortedOnLostItem = true;
                        break;
                    }

                    if (recycleRes.Status != RecycleVerifyStatus.RecycledAndVerified)
                    {
                        itemResults.Add(new CleanupItemResult(
                            CandidateId: candidate.Id,
                            TargetPath: candidate.TargetPath,
                            Tier: candidate.Tier,
                            RequestedMode: requestedMode,
                            EffectiveMode: effectiveMode,
                            ModeDowngradedToRecycleBin: modeDowngraded,
                            Outcome: ItemCleanOutcome.SkippedSafetyGateRefused,
                            BytesReclaimed: 0L,
                            GateRefusalReason: null,
                            BlockingProcesses: [],
                            Detail: recycleRes.Detail));
                        continue;
                    }

                    itemResults.Add(new CleanupItemResult(
                        CandidateId: candidate.Id,
                        TargetPath: candidate.TargetPath,
                        Tier: candidate.Tier,
                        RequestedMode: requestedMode,
                        EffectiveMode: effectiveMode,
                        ModeDowngradedToRecycleBin: modeDowngraded,
                        Outcome: ItemCleanOutcome.DeletedToRecycleBin,
                        BytesReclaimed: candidate.SizeBytes,
                        GateRefusalReason: null,
                        BlockingProcesses: [],
                        Detail: modeDowngraded
                            ? "Personal item downgraded from permanent delete to Recycle Bin."
                            : null));
                }
                else
                {
                    bool deletedOk = DeleteRegenerableItemPermanently(approved.CanonicalPath);
                    itemResults.Add(new CleanupItemResult(
                        CandidateId: candidate.Id,
                        TargetPath: candidate.TargetPath,
                        Tier: candidate.Tier,
                        RequestedMode: requestedMode,
                        EffectiveMode: effectiveMode,
                        ModeDowngradedToRecycleBin: false,
                        Outcome: deletedOk ? ItemCleanOutcome.DeletedPermanently : ItemCleanOutcome.SkippedSafetyGateRefused,
                        BytesReclaimed: deletedOk ? candidate.SizeBytes : 0L,
                        GateRefusalReason: null,
                        BlockingProcesses: [],
                        Detail: deletedOk ? null : "Permanent delete could not remove all cache entries."));
                }
            }

            var freeAfter = _freeDiskBytesProvider(_catalog.UserProfilePath);
            return new CleanupRunReport(
                StartedAtUtc: startedAtUtc,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                FreeBytesBefore: freeBefore,
                FreeBytesAfter: freeAfter,
                SessionAbortedOnLostItem: abortedOnLostItem,
                SessionRefusalReason: null,
                Items: itemResults);
        }
        finally
        {
            session.ResetDeleteMode();
        }
    }

    private static bool VerifyKeptCopyUnchanged(string keptPath, FileStamp expectedStamp)
    {
        var facts = FileFacts.Read(keptPath);
        return facts.Succeeded
            && !facts.IsCloudNotOpened
            && facts.Stamp is not null
            && facts.Stamp.Value.Equals(expectedStamp);
    }

    private static bool DeleteRegenerableItemPermanently(string canonicalPath)
    {
        try
        {
            if (File.Exists(canonicalPath))
            {
                ClearReadOnlyAttribute(canonicalPath);
                return DeleteFileW(canonicalPath);
            }

            if (!Directory.Exists(canonicalPath))
            {
                return false;
            }

            return DeleteDirectoryTreeBottomUpWithoutCrossingReparse(canonicalPath);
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

    private static bool DeleteDirectoryTreeBottomUpWithoutCrossingReparse(string directoryPath)
    {
        var attrs = File.GetAttributes(directoryPath);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            ClearReadOnlyAttribute(directoryPath);
            return RemoveDirectoryW(directoryPath);
        }

        foreach (var file in Directory.EnumerateFiles(directoryPath))
        {
            ClearReadOnlyAttribute(file);
            if (!DeleteFileW(file))
            {
                return false;
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(directoryPath))
        {
            var subAttrs = File.GetAttributes(subDir);
            if ((subAttrs & FileAttributes.ReparsePoint) != 0)
            {
                // Never descend into a junction or directory symlink; remove only the link directory itself.
                ClearReadOnlyAttribute(subDir);
                if (!RemoveDirectoryW(subDir))
                {
                    return false;
                }

                continue;
            }

            if (!DeleteDirectoryTreeBottomUpWithoutCrossingReparse(subDir))
            {
                return false;
            }
        }

        ClearReadOnlyAttribute(directoryPath);
        return RemoveDirectoryW(directoryPath);
    }

    private static void ClearReadOnlyAttribute(string path)
    {
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
    }

    private static long DefaultFreeDiskBytesProvider(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    return drive.AvailableFreeSpace;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return 0L;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "DeleteFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteFileW(string lpFileName);

    [LibraryImport("kernel32.dll", EntryPoint = "RemoveDirectoryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectoryW(string lpPathName);

    private sealed class SafetyGateAdapter(SafetyGate gate) : ISafetyGate
    {
        public GateResult Check(GateRequest request) => gate.Check(request);
    }

    internal sealed class InUseCheckerAdapter(InUseChecker checker) : IInUseChecker
    {
        public InUseResult Check(ApprovedItem item) => checker.Check(item);
    }
}
