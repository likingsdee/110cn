using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalAdventureState
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalStormWrathWeek? StormWrathWeek {get;init;}
}

public sealed record LocalStormWrathWeek(long Week,ImmutableArray<ushort> Bound,ImmutableArray<ushort> Cleared)
{
    public bool Same(LocalStormWrathWeek? other)
        =>other is not null&&Week==other.Week&&Bound.SequenceEqual(other.Bound)&&Cleared.SequenceEqual(other.Cleared);
}

public static class LocalStormWrathWeeklyRules
{
    private const string Prefix="storm-wrath-weekly:";
    public const int CharacterLimit=10;
    public const ushort FirstEntryFatigue=30;
    public const uint ExtraEntryTicketAction507=334;

    public static bool Supports(uint dungeon)=>dungeon is 100003221u or 100003220u or 100003294u;

    public static bool Claimed(LocalAssetsSnapshot assets,DateTimeOffset now)
        =>assets.Receipts.ContainsKey(Key(LocalOculusEntryRules.Periods(now).Week,true));

    public static bool CanResetWeeklyReward(LocalAccountSnapshot account,DateTimeOffset now)
    {
        var state=account.Adventure.StormWrathWeek;
        if(state is null||account.Selected is not {} character)return false;
        Validate(state);
        long week=LocalOculusEntryRules.Periods(now).Week;
        return state.Week==week&&state.Bound.Contains(character.Id)&&state.Cleared.Contains(character.Id);
    }

    public static void RequireAdmission(LocalAccountSnapshot account,LocalDungeonState run)
    {
        var state=account.Adventure.StormWrathWeek;
        if(run.StormWrathWeek==0||state?.Week!=run.StormWrathWeek||!state.Bound.Contains(run.CharacterId)||state.Cleared.Contains(run.CharacterId))
            throw new InvalidDataException("Storm's Wrath requires current committed weekly admission");
    }

    public static void Validate(LocalStormWrathWeek? state)
    {
        if(state is null)return;
        if(state.Week<19991230||state.Bound.IsDefaultOrEmpty||state.Bound.Length>CharacterLimit||state.Bound.Contains((ushort)0)
            ||state.Bound.Distinct().Count()!=state.Bound.Length||state.Cleared.IsDefault
            ||state.Cleared.Distinct().Count()!=state.Cleared.Length||state.Cleared.Any(id=>!state.Bound.Contains(id)))
            throw new InvalidDataException("Invalid saved Storm's Wrath weekly bindings");
    }

    public static (long Week,ushort Cost) Admission(LocalAccountSnapshot account,DateTimeOffset now)
    {
        var state=account.Adventure.StormWrathWeek;
        Validate(state);
        long week=LocalOculusEntryRules.Periods(now).Week;
        if(state is null||state.Week<week)return (week,FirstEntryFatigue);
        ushort id=account.Selected?.Id??throw new LocalEntryLeaseException();
        if(state.Cleared.Contains(id))
            throw new InvalidDataException("本角色本周已领取风暴逆鳞奖励。");
        if(state.Bound.Contains(id))return (state.Week,0);
        if(state.Bound.Length>=CharacterLimit)
            throw new InvalidDataException("本账号本周参与风暴逆鳞的角色已达10个。");
        return (state.Week,FirstEntryFatigue);
    }

    private static string Key(long week,bool clear)=>FormattableString.Invariant($"{Prefix}{week}:{(clear?"clear":"bind")}");
    private static string ExtraClearKey(long week,Guid runId)=>FormattableString.Invariant($"{Prefix}{week}:clear:{runId:N}");
    private static string ResetKey(long week,Guid ticketInstanceId,long revision)=>FormattableString.Invariant($"{Prefix}{week}:reset:{ticketInstanceId:N}:{revision}");

    public static LocalAssetsSnapshot Attach(LocalAssetsSnapshot assets,LocalDungeonState run,string? deathKey=null)
    {
        bool clear=deathKey is not null;
        var change=new Change(run.StormWrathWeek,run.Definition!.Id,run.RunId,deathKey);
        string key=clear&&assets.Receipts.ContainsKey(Key(change.Week,true))
            ?ExtraClearKey(change.Week,change.Run)
            :Key(change.Week,clear);
        return LocalReceiptChanges.Add(assets,new(key,JsonSerializer.Serialize(change),clear?"cleared":"bound"){NoAssetGrants=true});
    }

    public static LocalAssetsSnapshot AttachReset(LocalAssetsSnapshot assets,long week,uint ticketTemplateId,Guid ticketInstanceId)
    {
        if(week<19991230||ticketTemplateId==0||ticketInstanceId==Guid.Empty)
            throw new InvalidDataException("Invalid Storm's Wrath weekly reset ticket proof");
        var change=new Change(week,0,Guid.Empty,null,ticketTemplateId,ticketInstanceId);
        return LocalReceiptChanges.Add(assets,new(ResetKey(week,ticketInstanceId,assets.Revision),JsonSerializer.Serialize(change),"reset"){NoAssetGrants=true});
    }

    internal static LocalAdventureState Apply(LocalAdventureState adventure,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(ReferenceEquals(before.Receipts,next.Receipts)||before.Receipts.Count==next.Receipts.Count)return adventure;
        var rows=LocalReceiptChanges.NewReceipts(before,next).Where(row=>row.Key.StartsWith(Prefix,StringComparison.Ordinal)).ToArray();
        if(rows.Length==0)return adventure;
        if(rows.Length!=1)throw new InvalidDataException("Storm's Wrath requires one weekly transition");
        var receipt=rows[0];
        var change=JsonSerializer.Deserialize<Change>(receipt.Input)??throw new InvalidDataException("Missing Storm's Wrath weekly transition");
        var state=adventure.StormWrathWeek;
        Validate(state);
        ushort id=before.CharacterId;
        if(receipt.Result=="reset")
        {
            if(change.Week<19991230||id==0||!receipt.MetadataOnly||change.ResetTicket is null or 0
                ||change.ResetInstance is null||change.ResetInstance==Guid.Empty
                ||receipt.Key!=ResetKey(change.Week,change.ResetInstance.Value,before.Revision)
                ||state?.Week!=change.Week||!state.Bound.Contains(id)||!state.Cleared.Contains(id))
                throw new InvalidDataException("Invalid Storm's Wrath weekly reset transition");
            var beforeTicket=LocalItemRules.All(before).SingleOrDefault(x=>x.InstanceId==change.ResetInstance.Value);
            var nextTicket=LocalItemRules.All(next).SingleOrDefault(x=>x.InstanceId==change.ResetInstance.Value);
            if(beforeTicket is null||beforeTicket.Template.TemplateId!=change.ResetTicket.Value
                ||(nextTicket is null?beforeTicket.Count!=1:nextTicket.Count+1!=beforeTicket.Count))
                throw new InvalidDataException("Storm's Wrath weekly reset requires consuming one matching ticket");
            return adventure with {StormWrathWeek=state with {Cleared=state.Cleared.Remove(id)}};
        }
        bool clear=change.DeathKey is not null;
        bool validKey=clear
            ?receipt.Key==Key(change.Week,true)||receipt.Key==ExtraClearKey(change.Week,change.Run)
            :receipt.Key==Key(change.Week,false);
        if(change.Week<19991230||!Supports(change.Dungeon)||change.Run==Guid.Empty||id==0
            ||!validKey||!receipt.MetadataOnly||receipt.Result!=(clear?"cleared":"bound")
            ||state is not null&&change.Week<state.Week)
            throw new InvalidDataException("Invalid Storm's Wrath weekly transition");
        if(clear)
        {
            if(state?.Week!=change.Week||!state.Bound.Contains(id)||state.Cleared.Contains(id)
                ||!change.DeathKey!.StartsWith($"dungeon-death:{change.Run:N}:",StringComparison.Ordinal)
                ||before.Receipts.ContainsKey(change.DeathKey)||!next.Receipts.TryGetValue(change.DeathKey,out var death)
                ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input) is not {} proof
                ||proof.RunId!=change.Run||proof.Dungeon!=change.Dungeon||proof.Character!=id
                ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result) is not {DungeonCleared:true,RoomCleared:true} result
                ||proof.Actor!=result.Actor)
                throw new InvalidDataException("Storm's Wrath reward requires a new committed dungeon clear");
            return adventure with {StormWrathWeek=state with {Cleared=state.Cleared.Add(id)}};
        }
        if(state?.Week!=change.Week)return adventure with {StormWrathWeek=new(change.Week,[id],[])};
        if(state.Bound.Contains(id)||state.Bound.Length>=CharacterLimit)
            throw new InvalidDataException("Storm's Wrath weekly character slots are unavailable");
        return adventure with {StormWrathWeek=state with {Bound=state.Bound.Add(id)}};
    }

    private sealed record Change(long Week,uint Dungeon,Guid Run,string? DeathKey,uint? ResetTicket=null,Guid? ResetInstance=null);
}
