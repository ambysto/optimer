using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public enum RecycleVerifyStatus
{
    RecycledAndVerified,
    RefusedByOperation,
    LostItemMissingOrMismatched
}

public sealed record RecycleOperationResult(
    RecycleVerifyStatus Status,
    string? RecycledPath,
    string? Detail);

public interface IShellRecycler
{
    RecycleOperationResult MoveToRecycleBinAndVerify(ApprovedItem approved);
}

public interface ISafetyGate
{
    GateResult Check(GateRequest request);
}

public interface IInUseChecker
{
    InUseResult Check(ApprovedItem item);
}
