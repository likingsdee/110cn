using System.Collections.Immutable;

namespace Serve100.Game;

// Each row is an eligible character's committed phase, independent of card delivery.
public sealed record LocalSirocoQuestPhase(Guid RaidId,byte StageIndex,DateTimeOffset CompletedAt)
{
    public string Key=>$"siroco-phase:{RaidId:N}:{StageIndex}";
}
public interface ILocalSirocoQuestStore
{
    ValueTask<ImmutableArray<LocalSirocoQuestPhase>> ReadRecentSirocoPhasesAsync(LocalAccountSnapshot account,CancellationToken token);
}

public static class LocalSirocoQuestRules
{
    internal static bool Admitted(SessionSnapshot snapshot,LocalAccountSnapshot account,LocalDungeonState? run)
    {
        var projection=snapshot.Get<LocalRaidSharedPlayerProjection>();
        return run is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready,Death:null}&&run.Current(account)
            &&run.RunId!=Guid.Empty&&account.Selected is {Gameplay.Initialized:true,Gameplay.Progression.Hp:>0}
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&projection is {Runtime:{Phase:LocalRaidSharedRuntimePhase.Running,Admission:not null} runtime,
                Raid:{RaidType:6,Phase:LocalRaidPhase.Running} raid,Run:{Entered:true} shared}
            &&projection.Current(account,snapshot.Get<LocalChannelState>())&&runtime.RaidId==raid.RaidId
            &&shared.RunId==run.RunId&&runtime.Runs.TryGetValue(shared.PartyId,out var published)&&ReferenceEquals(published,shared)
            &&shared.Members.Any(m=>m.Identity==projection.Identity&&m.Life is LocalRaidSharedMemberLife.Loading or LocalRaidSharedMemberLife.Ready);
    }

    // Only a newly committed phase can wake the town heartbeat. Login and hand-in
    // also consult the permanent ledger so delivery/reconnect order is immaterial.
    public static bool HasNewSettlement(LocalAccountSnapshot account,LocalRaidSharedPlayerProjection? projection,LocalChannelState? channel)
    {
        if(account.Selected?.Gameplay.Quests.Active.GetValueOrDefault((ushort)8746) is not {RaidAcceptedAt:{} since,Remaining.Length:2} active
            ||projection?.Runtime is not {} runtime||!projection.Current(account,channel))return false;
        return runtime.SettledCompletions.Values.Any(c=>c.RaidType==6&&c.StageIndex<2&&active.Remaining[c.StageIndex]>0
            &&c.CompletedAt>since&&c.Members.Any(m=>m.Eligible&&m.Member.Account==account.Account&&m.Member.Uid==account.Selected.Id)
            &&!active.Receipts.Contains(new LocalSirocoQuestPhase(c.RaidId,c.StageIndex,c.CompletedAt).Key));
    }

    internal static async ValueTask<LocalCharacter> Refresh(ILocalAssetsStore store,LocalAccountSnapshot account,LocalCharacter character,
        LocalQuestDefinition q,CancellationToken token)
    {
        if(store is not ILocalSirocoQuestStore ledger)throw new InvalidDataException("Siroco phase settlement store is unavailable");
        if(!character.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Siroco quest is not active");
        LocalQuestsRules.ValidateActive(q,active);
        var facts=await ledger.ReadRecentSirocoPhasesAsync(account,token);
        var receipts=ImmutableHashSet.CreateBuilder<string>();
        uint[] remaining=[2,2];
        foreach(var fact in facts)
        {
            if(fact.RaidId==Guid.Empty||fact.StageIndex>1)throw new InvalidDataException("Invalid settled Siroco phase");
            if(fact.CompletedAt>active.RaidAcceptedAt&&remaining[fact.StageIndex]>0&&receipts.Add(fact.Key))
                remaining[fact.StageIndex]--;
        }
        if(active.Remaining.SequenceEqual(remaining)&&active.Receipts.SetEquals(receipts))return character;
        var state=character.Gameplay.Quests;
        return character with {Gameplay=character.Gameplay with {Quests=state with
            {Active=state.Active.SetItem(q.Id,active with {Remaining=remaining.ToImmutableArray(),Receipts=receipts.ToImmutable()})}}};
    }
}
