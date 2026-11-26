using System;
using System.Collections.Generic;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public enum CleanupTier { Regenerable, Personal }
public enum DeleteMode { RecycleBin, Permanent }

public enum CleanupCategoryId
{
    NpmCache,
    BunCache,
    YarnCache,
    UvCache,
    PipCache,
    NodeModules,
    DockerWslData,
    DuplicateInstallers
}

public sealed record CatalogTarget(
    CleanupCategoryId CategoryId,
    string DisplayName,
    CleanupTier Tier,
    IReadOnlyList<string> AbsolutePaths,
    string RebuildNote);

public sealed record CleanupCandidate(
    string Id,
    CleanupCategoryId CategoryId,
    CleanupTier Tier,
    string DisplayName,
    string TargetPath,
    long SizeBytes,
    FileStamp ScanStamp,
    bool PreSelected,
    bool IsBlocked,
    string? BlockedReason,
    DateTimeOffset? LastActivityUtc = null,
    bool IsActiveWithin30Days = false,
    string? KeptDuplicatePath = null,
    FileStamp? KeptDuplicateStamp = null);

public sealed record MeasuredCacheItem(
    CleanupCategoryId CategoryId,
    string DisplayName,
    string TargetPath,
    long SizeBytes,
    FileStamp Stamp,
    string RebuildNote,
    CleanupCandidate Candidate);

public sealed record FolderSizeEntry(
    string Name,
    string FullPath,
    long SizeBytes,
    bool HandOffToLean);

public sealed record MeasureReport(
    long FreeDiskBytes,
    long TotalDiskBytes,
    IReadOnlyList<MeasuredCacheItem> RegenerableCaches,
    IReadOnlyList<FolderSizeEntry> LargestHomeFolders);

public sealed record NodeModulesItem(
    string ProjectName,
    string NodeModulesPath,
    long SizeBytes,
    FileStamp Stamp,
    DateTimeOffset LastActivityUtc,
    bool IsActiveWithin30Days,
    CleanupCandidate Candidate);

public sealed record DockerWslItem(
    string DataPath,
    long SizeBytes,
    FileStamp Stamp,
    bool IsBlocked,
    string? BlockedReason,
    IReadOnlyList<string> RunningDockerOrWslProcesses,
    CleanupCandidate Candidate);

public sealed record DuplicateInstallerItem(
    string DuplicateFilePath,
    string KeptNewestFilePath,
    long SizeBytes,
    FileStamp DuplicateStamp,
    FileStamp KeptStamp,
    CleanupCandidate Candidate);

public sealed record ApprovalScanResult(
    IReadOnlyList<NodeModulesItem> NodeModules,
    DockerWslItem? DockerWsl,
    IReadOnlyList<DuplicateInstallerItem> DuplicateInstallers);

public enum ItemCleanOutcome
{
    DeletedToRecycleBin,
    DeletedPermanently,
    SkippedKeptCopyMissingOrChanged,
    SkippedSafetyGateRefused,
    SkippedInUse,
    LostInRecycleBin
}

public sealed record CleanupItemResult(
    string CandidateId,
    string TargetPath,
    CleanupTier Tier,
    DeleteMode RequestedMode,
    DeleteMode EffectiveMode,
    bool ModeDowngradedToRecycleBin,
    ItemCleanOutcome Outcome,
    long BytesReclaimed,
    RefusalReason? GateRefusalReason,
    IReadOnlyList<string> BlockingProcesses,
    string? Detail);

public sealed record CleanupRunReport(
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    long FreeBytesBefore,
    long FreeBytesAfter,
    bool SessionAbortedOnLostItem,
    string? SessionRefusalReason,
    IReadOnlyList<CleanupItemResult> Items);
