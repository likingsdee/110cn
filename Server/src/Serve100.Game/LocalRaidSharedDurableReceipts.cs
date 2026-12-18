namespace Serve100.Game;

/// <summary>Server-only recovery of a frozen transaction's permanent proof.
/// This authorizes no session, character selection, run or replacement owner.</summary>
public interface ILocalRaidSharedDurableReceiptReader
{
    Task<LocalRaidSharedAdmissionReceipt?> ReadCommittedAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token);
    Task<bool> ReadCommittedRevivalAsync(LocalRaidSharedRevivalPlan plan,CancellationToken token);
}
