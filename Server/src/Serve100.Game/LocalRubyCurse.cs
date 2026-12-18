using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalRubyFloor(byte Floor,uint Next,uint NativeNext);
public sealed record LocalRubyEntry(string Policy,ushort Character,Guid Run,uint Requested,uint Dungeon,byte Floor,long Week,uint Seed,string Hash)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? FromClear {get;init;}
}
public sealed record LocalRubyClear(string Policy,ushort Character,Guid Run,uint Dungeon,byte Floor,long Week,string Hash,string Death)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public LocalRubyAdvance? Advance {get;init;}
}
public readonly record struct LocalRubyProgress(long Week,byte Cleared);

public static class LocalRubyCurse
{
    public const int Gate=180;
    public const string Policy="LocalRubySequentialFloors/v1";
    public static readonly ImmutableArray<uint> Ids=[..Enumerable.Range(9700,50).Select(id=>(uint)id),..Enumerable.Range(100000630,10).Select(id=>(uint)id)];
    public static bool Supported(uint id)=>id is >=9700 and <=9749 or >=100000630 and <=100000650;
    public static byte Floor(uint id)=>checked((byte)(Ids.IndexOf(id)+1));
    public static bool Allowed(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=100;
    public static string EntryKey(Guid run)=>$"ruby-entry:{run:N}";
    public static string ClearKey(long week,byte floor)=>$"ruby-clear:{week}:{floor}";
    public static string ClearKey(LocalRubyEntry entry)=>LocalRubyRoutes.Hidden(entry.Dungeon)?$"ruby-hidden-clear:{entry.Week}:{entry.Floor}":ClearKey(entry.Week,entry.Floor);
    public static IEnumerable<LocalRubyClear> Clears(LocalAssetsSnapshot assets)=>assets.Receipts.Values
        .Where(row=>row.Key.StartsWith("ruby-clear:",StringComparison.Ordinal)||row.Key.StartsWith("ruby-hidden-clear:",StringComparison.Ordinal))
        .Select(row=>JsonSerializer.Deserialize<LocalRubyClear>(row.Input)??throw new InvalidDataException("Ruby clear is absent"));
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static LocalRubyEntry ReadEntry(LocalAssetsSnapshot assets,Guid run)
    {
        if(!assets.Receipts.TryGetValue(EntryKey(run),out var receipt)||receipt.Key!=EntryKey(run)||receipt.Revision<=0
            ||receipt.Revision>assets.Revision||receipt.Result!="admitted"||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Ruby floor has no permanent admission");
        var input=JsonSerializer.Deserialize<LocalRubyEntry>(receipt.Input)??throw new InvalidDataException("Ruby admission is absent");
        if(input.Policy!=Policy||input.Run!=run||run==Guid.Empty||input.Character!=assets.CharacterId||!Supported(input.Requested)
            ||!Supported(input.Dungeon)||input.Floor is <1 or >60||!LocalRubyRoutes.Hidden(input.Dungeon)&&input.Floor!=Floor(input.Dungeon)
            ||!Hash(input.Hash)||input.Week<20000101
            ||receipt.Input!=JsonSerializer.Serialize(input))throw new InvalidDataException("Ruby admission identity changed");
        return input;
    }
    public static LocalRubyProgress Progress(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        long week=LocalOculusEntryRules.Periods(now).Week;var floors=new Dictionary<long,HashSet<byte>>();
        foreach(var receipt in assets.Receipts.Values.Where(row=>row.Key.StartsWith("ruby-entry:",StringComparison.Ordinal)))
        {
            var input=JsonSerializer.Deserialize<LocalRubyEntry>(receipt.Input)??throw new InvalidDataException("Ruby admission history is absent");
            var valid=ReadEntry(assets,input.Run);week=Math.Max(week,valid.Week);
        }
        foreach(var receipt in assets.Receipts.Values.Where(row=>row.Key.StartsWith("ruby-clear:",StringComparison.Ordinal)||row.Key.StartsWith("ruby-hidden-clear:",StringComparison.Ordinal)))
        {
            var input=JsonSerializer.Deserialize<LocalRubyClear>(receipt.Input)??throw new InvalidDataException("Ruby clear history is absent");
            var entry=ReadEntry(assets,input.Run);
            if(input.Policy!=Policy||input.Character!=assets.CharacterId||input.Dungeon!=entry.Dungeon||input.Floor!=entry.Floor
                ||input.Week!=entry.Week||input.Hash!=entry.Hash||receipt.Key!=ClearKey(entry)
                ||receipt.Input!=JsonSerializer.Serialize(input)||receipt.Result!="cleared;special-rewards-disabled"||!receipt.Grants.IsEmpty
                ||receipt.Revision<=assets.Receipts[EntryKey(input.Run)].Revision||receipt.Revision>assets.Revision
                ||!assets.Receipts.TryGetValue(input.Death,out var death)||death.Key!=input.Death||death.Revision!=receipt.Revision)
                throw new InvalidDataException("Ruby progress differs from its committed floor and death");
            var source=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input)??throw new InvalidDataException("Ruby clear death is absent");
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result)??throw new InvalidDataException("Ruby clear result is absent");
            if(source.RunId!=input.Run||source.Dungeon!=input.Dungeon||source.Character!=input.Character||source.ResourceHash!=input.Hash
                ||!LocalDungeonCombatRules.SupportedDeathSource(source)||!result.DungeonCleared||!result.RoomCleared)
                throw new InvalidDataException("Ruby progress has no matching terminal combat receipt");
            if(input.Advance is {} advance&&(advance.Policy!=LocalRubyRoutes.Policy||advance.First!=input.Floor||advance.Last<input.Floor||advance.Last>60
                ||advance.Last-input.Floor>3||advance.Boxes.IsDefault||advance.Boxes.Length>2||advance.Next!=0&&!Supported(advance.Next)))
                throw new InvalidDataException("Ruby frozen transition is invalid");
            if(LocalRubyRoutes.Hidden(input.Dungeon))
            {
                if(entry.FromClear is null||!assets.Receipts.TryGetValue(entry.FromClear,out var previous)
                    ||JsonSerializer.Deserialize<LocalRubyClear>(previous.Input) is not {} origin||origin.Week!=input.Week
                    ||origin.Advance?.Next!=input.Dungeon||input.Floor!=origin.Advance.Last||input.Advance is null||input.Advance.Last!=input.Floor)
                    throw new InvalidDataException("Ruby hidden clear lacks its authorized preceding floor");
            }
            else
            {
                if(!floors.TryGetValue(input.Week,out var completed))floors.Add(input.Week,completed=[]);
                for(int floor=input.Floor;floor<=(input.Advance?.Last??input.Floor);floor++)
                    if(!completed.Add((byte)floor))throw new InvalidDataException("Ruby floor progress is repeated");
            }
            week=Math.Max(week,input.Week);
        }
        foreach(var completed in floors.Values)
            if(completed.Count!=completed.Max())throw new InvalidDataException("Ruby floor history has a gap");
        return new(week,floors.TryGetValue(week,out var current)?current.Max():(byte)0);
    }
    public static uint Next(LocalAssetsSnapshot assets,uint requested,DateTimeOffset now)
    {
        var progress=Progress(assets,now);
        if(progress.Cleared>=60)throw new InvalidDataException("Ruby weekly floor progression is complete");
        uint next=Ids[progress.Cleared];
        var last=Clears(assets).Where(row=>row.Week==progress.Week&&(row.Advance?.Last??row.Floor)==progress.Cleared)
            .OrderBy(row=>LocalRubyRoutes.Hidden(row.Dungeon)?1:0).LastOrDefault();
        if(last?.Advance is {} route)next=route.Next;
        uint consecutive=last is null?next:Ids[Math.Min(last.Floor,(byte)59)];
        // The shipped23F DGN links back to8F. The parameter's ordered floor
        // table remains authoritative; accept that exact native alias only.
        if(requested!=next&&requested!=Ids[0]&&requested!=consecutive&&!(last?.Floor==23&&requested==9707))
            throw new InvalidDataException("Ruby entry cannot skip or repeat a committed floor");
        return next;
    }
    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var input=ReadEntry(assets,run.RunId);
        if(input!=run.RubyEntry||input.Dungeon!=run.Definition?.Id||!LocalRubyRoutes.Hidden(input.Dungeon)&&input.Floor!=run.Definition.RubyFloor?.Floor
            ||input.Seed!=run.Seed||input.Hash!=run.Definition.ResourceHash||input.Requested!=run.RequestedDungeon)
            throw new InvalidDataException("Ruby run differs from its durable admission");
    }
    public static LocalRubyEntry CreateEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var progress=Progress(assets,DateTimeOffset.UtcNow);var definition=run.Definition!;
        var origin=LocalRubyRoutes.Hidden(definition.Id)?Clears(assets).Single(row=>row.Week==progress.Week
            &&row.Advance?.Next==definition.Id&&row.Advance.Last==progress.Cleared):null;
        return new(Policy,run.CharacterId,run.RunId,run.RequestedDungeon,definition.Id,
            origin?.Advance!.Last??definition.RubyFloor!.Floor,progress.Week,run.Seed,definition.ResourceHash)
            {FromClear=origin is null?null:ClearKey(origin.Week,origin.Floor)};
    }
    public static LocalAssetsSnapshot AttachClear(LocalAssetsSnapshot assets,LocalDungeonState run,string death)
    {
        RequireEntry(assets,run);var entry=run.RubyEntry!;
        var input=new LocalRubyClear(Policy,run.CharacterId,run.RunId,run.Definition!.Id,entry.Floor,entry.Week,entry.Hash,death)
            {Advance=run.Definition.RubyResources is null?null:LocalRubyRoutes.Plan(assets,run)};
        string key=ClearKey(entry);
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Ruby floor was already committed");
        return LocalReceiptChanges.Add(assets,new(key,JsonSerializer.Serialize(input),"cleared;special-rewards-disabled"));
    }
    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        RequireEntry(assets,run);
        if(!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||!run.DungeonCleared
            ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))||room.X!=run.Definition!.BossX||room.Y!=run.Definition.BossY
            ||!LocalDungeonCombatRules.RoomCleared(run,room)||!assets.Receipts.TryGetValue(ClearKey(run.RubyEntry!),out var receipt)
            ||JsonSerializer.Deserialize<LocalRubyClear>(receipt.Input)?.Run!=run.RunId)
            throw new InvalidDataException("Ruby floor lacks its current committed clear");
        _=Progress(assets,DateTimeOffset.UtcNow);
        ushort first=LocalDungeonNavigation.ActorBase(run),boss=0;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(room.Monsters[i].Type!=3)continue;
            ushort actor=checked((ushort)(first+i));_=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);boss=actor;
        }
        return boss!=0?boss:throw new InvalidDataException("Ruby clear has no committed boss");
    }
}
