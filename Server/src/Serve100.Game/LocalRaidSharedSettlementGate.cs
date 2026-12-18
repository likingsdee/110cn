namespace Serve100.Game;

/// <summary>Source clear is a pending qualification until its complete permanent
/// all-member transaction has returned an opaque confirmation.</summary>
public static class LocalRaidSharedSettlementGate
{
    public static bool Pending(LocalRaidSharedRuntime runtime)=>runtime.CompletedPhases.Keys.Any(phase=>!runtime.SettledRewardPhases.ContainsKey(phase));
    public static LocalRaidSharedRuntime? ForIdentity(LocalRaidRecruitingState state,LocalPlayerIdentity identity)
        =>state.Runtimes.Values.FirstOrDefault(runtime=>Pending(runtime)
            &&!(runtime.Phase==LocalRaidSharedRuntimePhase.Running
                &&runtime.DisconnectedMembers.TryGetValue(identity.Account,out var slot)&&slot.Uid==identity.Uid)
            &&(runtime.Reservation.Raid.Members.Any(member=>member.Identity==identity)
                ||state.Raids.TryGetValue(runtime.RaidId,out var raid)&&raid.Members.Any(member=>member.Identity==identity)
                ||state.RuntimeProjectionBindings.GetValueOrDefault(identity)==runtime.RaidId
                    &&runtime.Reservation.Raid.Members.Any(member=>member.Identity.Account==identity.Account&&member.Identity.Uid==identity.Uid)));
}
