using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalQuestReply { FullProjection, AckOnly, Suppressed }

public sealed record LocalQuestTriggerReplay(byte Trigger,uint Remaining,long CharacterRevision,long AccountRevision,
    string ObjectiveHash,Guid DungeonRunId,byte RoomX,byte RoomY);

// Transient policy owned by GameSession, never a durable quest receipt or proof
// that an ACK reached the client. Each collection retains at most 20 active IDs.
public sealed record LocalQuestAcceptReplay(Guid OwnerGuid,long Epoch,ushort CharacterId,
    ImmutableHashSet<ushort> SuppressedIds) : IModuleState
{
    public ImmutableDictionary<ushort,LocalQuestTriggerReplay> ConfirmedTriggers { get; init; }=ImmutableDictionary<ushort,LocalQuestTriggerReplay>.Empty;
    public static LocalQuestAcceptReplay Empty { get; }=new(Guid.Empty,0,0,ImmutableHashSet<ushort>.Empty);
    public bool Current(LocalAccountSnapshot account)=>OwnerGuid==account.OwnerGuid && Epoch==account.Epoch
        && account.Selected is {} character && CharacterId==character.Id;

    internal static LocalQuestAcceptReplay For(LocalAccountSnapshot account,LocalQuestAcceptReplay? previous)
    {
        var character=account.Selected??throw new InvalidDataException("Quest replay policy requires a selected character");
        if(character.Gameplay.Quests.Active.Count>LocalQuestsRules.MaximumActiveWithGrowthGuide)throw new InvalidDataException("Active quest capacity is exceeded");
        var ids=previous?.Current(account)==true
            ? previous.SuppressedIds.Intersect(character.Gameplay.Quests.Active.Keys) : ImmutableHashSet<ushort>.Empty;
        var triggers=previous?.Current(account)==true
            ? previous.ConfirmedTriggers.Where(p=>character.Gameplay.Quests.Active.ContainsKey(p.Key)
                &&p.Value.CharacterRevision==character.Revision&&p.Value.AccountRevision==account.AssetRevision).ToImmutableDictionary()
            : ImmutableDictionary<ushort,LocalQuestTriggerReplay>.Empty;
        return new(account.OwnerGuid,account.Epoch,character.Id,ids){ConfirmedTriggers=triggers};
    }

    internal LocalQuestAcceptReplay Forget(ushort id)=>this with
        {SuppressedIds=SuppressedIds.Remove(id),ConfirmedTriggers=ConfirmedTriggers.Remove(id)};

    internal (LocalQuestAcceptReplay Replay,LocalQuestReply Reply) Confirm(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalQuestDefinition quest,byte trigger,uint remaining,LocalDungeonState? run)
    {
        var current=For(account,this);
        var fact=new LocalQuestTriggerReplay(trigger,remaining,account.Selected!.Revision,assets.AccountRevision,quest.Hash,
            run?.RunId??Guid.Empty,run?.Room?.X??0,run?.Room?.Y??0);
        bool repeated=current.ConfirmedTriggers.TryGetValue(quest.Id,out var prior)&&prior==fact;
        return(current with {ConfirmedTriggers=current.ConfirmedTriggers.SetItem(quest.Id,fact)},
            repeated?LocalQuestReply.Suppressed:LocalQuestReply.AckOnly);
    }
}
