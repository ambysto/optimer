using System;
using System.Collections.Generic;
using System.Linq;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed class CleanupStore
{
    private readonly CleanupCatalog _catalog;
    private readonly DiskMeasurer _measurer;
    private readonly ApprovalScanner _approvalScanner;
    private readonly Cleaner _cleaner;

    public CleanupStore(CleanupCatalog catalog)
        : this(
            catalog ?? throw new ArgumentNullException(nameof(catalog)),
            new DiskMeasurer(catalog),
            new ApprovalScanner(catalog, new InUseChecker()),
            new Cleaner(
                catalog,
                new SafetyGate(catalog.CreateSafetyContext(), new OptimerAllowedRootRule(catalog)),
                new InUseChecker(),
                new ShellRecycler()))
    {
    }

    public CleanupStore(
        CleanupCatalog catalog,
        DiskMeasurer measurer,
        ApprovalScanner approvalScanner,
        Cleaner cleaner)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(measurer);
        ArgumentNullException.ThrowIfNull(approvalScanner);
        ArgumentNullException.ThrowIfNull(cleaner);

        _catalog = catalog;
        _measurer = measurer;
        _approvalScanner = approvalScanner;
        _cleaner = cleaner;
    }

    public CleanupSession Session { get; } = new();
    public MeasureReport? LatestMeasure { get; private set; }
    public ApprovalScanResult? LatestScan { get; private set; }
    public CleanupRunReport? LatestRunReport { get; private set; }

    public MeasureReport RunMeasure()
    {
        _ = _catalog;
        LatestMeasure = _measurer.Measure();
        RebuildSessionCandidates();
        return LatestMeasure;
    }

    public ApprovalScanResult RunScan(DateTimeOffset? nowUtc = null)
    {
        LatestScan = _approvalScanner.Scan(nowUtc);
        RebuildSessionCandidates();
        return LatestScan;
    }

    public CleanupRunReport ApproveAndClean(IReadOnlyList<string> shownAndSelectedIds, DeleteMode requestedMode)
    {
        ArgumentNullException.ThrowIfNull(shownAndSelectedIds);
        try
        {
            var approval = Session.Approve(shownAndSelectedIds);
            LatestRunReport = _cleaner.Clean(Session, approval, shownAndSelectedIds, requestedMode);
            return LatestRunReport;
        }
        finally
        {
            Session.ResetDeleteMode();
        }
    }

    public void OnWindowClosed() => Session.ResetDeleteMode();

    private void RebuildSessionCandidates()
    {
        var all = new List<CleanupCandidate>();
        if (LatestMeasure is not null)
        {
            all.AddRange(LatestMeasure.RegenerableCaches.Select(c => c.Candidate));
        }

        if (LatestScan is not null)
        {
            all.AddRange(LatestScan.NodeModules.Select(n => n.Candidate));
            if (LatestScan.DockerWsl is not null)
            {
                all.Add(LatestScan.DockerWsl.Candidate);
            }

            all.AddRange(LatestScan.DuplicateInstallers.Select(d => d.Candidate));
        }

        Session.SetCandidates(all);
    }
}
