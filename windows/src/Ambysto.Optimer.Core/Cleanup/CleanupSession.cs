using System;
using System.Collections.Generic;
using System.Linq;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed class CleanupApproval
{
    public CleanupApproval(Guid sessionId, Guid tokenId, IReadOnlyList<string> approvedCandidateIds)
    {
        SessionId = sessionId;
        TokenId = tokenId;
        ApprovedCandidateIds = approvedCandidateIds ?? throw new ArgumentNullException(nameof(approvedCandidateIds));
    }

    public Guid SessionId { get; }
    public Guid TokenId { get; }
    public IReadOnlyList<string> ApprovedCandidateIds { get; }
}

public sealed class CleanupSession
{
    private readonly List<CleanupCandidate> _candidates = [];
    private readonly Dictionary<string, CleanupCandidate> _candidatesById = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _consumedOrInvalidatedTokens = [];
    private CleanupApproval? _activeApproval;

    public Guid SessionId { get; } = Guid.NewGuid();
    public DeleteMode CurrentDeleteMode { get; set; } = DeleteMode.RecycleBin;
    public IReadOnlyList<CleanupCandidate> Candidates => _candidates;

    public void SetCandidates(IEnumerable<CleanupCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        _candidates.Clear();
        _candidatesById.Clear();
        _activeApproval = null;

        foreach (var candidate in candidates)
        {
            _candidates.Add(candidate);
            _candidatesById[candidate.Id] = candidate;
        }
    }

    public CleanupApproval Approve(IReadOnlyList<string> shownCandidateIds)
    {
        ArgumentNullException.ThrowIfNull(shownCandidateIds);
        if (shownCandidateIds.Count == 0)
        {
            throw new InvalidOperationException("Cannot approve an empty cleanup candidate list.");
        }

        var approvedIds = new List<string>(shownCandidateIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in shownCandidateIds)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                throw new InvalidOperationException($"Duplicate or empty candidate ID '{id}' in approval request.");
            }

            if (!_candidatesById.TryGetValue(id, out var candidate))
            {
                throw new InvalidOperationException($"Unknown cleanup candidate ID '{id}'.");
            }

            if (candidate.IsBlocked)
            {
                throw new InvalidOperationException($"Candidate '{id}' is currently blocked: {candidate.BlockedReason}");
            }

            approvedIds.Add(id);
        }

        var approval = new CleanupApproval(SessionId, Guid.NewGuid(), approvedIds);
        _activeApproval = approval;
        return approval;
    }

    public bool TryConsumeApproval(
        CleanupApproval? approval,
        IReadOnlyList<string> requestedCandidateIds,
        out string? refusalReason)
    {
        if (approval is null)
        {
            refusalReason = "Cleanup requires an explicit user approval token.";
            return false;
        }

        if (approval.SessionId != SessionId)
        {
            refusalReason = "Approval token belongs to a different cleanup session.";
            return false;
        }

        if (_consumedOrInvalidatedTokens.Contains(approval.TokenId)
            || _activeApproval is null
            || _activeApproval.TokenId != approval.TokenId)
        {
            refusalReason = "Approval token has already been used or invalidated.";
            return false;
        }

        // Single-use token: consume/invalidate immediately on first consumption attempt.
        _activeApproval = null;
        _consumedOrInvalidatedTokens.Add(approval.TokenId);

        if (requestedCandidateIds is null
            || requestedCandidateIds.Count == 0
            || !approval.ApprovedCandidateIds.SequenceEqual(requestedCandidateIds, StringComparer.Ordinal))
        {
            refusalReason = "Requested candidates do not match the approved candidates in exact order.";
            return false;
        }

        foreach (var id in requestedCandidateIds)
        {
            if (!_candidatesById.TryGetValue(id, out var candidate) || candidate.IsBlocked)
            {
                refusalReason = $"Candidate '{id}' is unknown or blocked.";
                return false;
            }
        }

        refusalReason = null;
        return true;
    }

    public void ResetDeleteMode() => CurrentDeleteMode = DeleteMode.RecycleBin;
}
