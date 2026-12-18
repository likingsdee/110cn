using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Native kind41/event42 reports the resource movie ID through an ordinary
// six-byte quest33 callback. This is a bounded client report, not proof of playback.
public static class LocalQuestCinematic
{
    private sealed record Fact(Guid Owner,long Epoch,ushort Character,Guid Run,ushort Quest,string ObjectiveHash,
        uint Dungeon,byte Maze,uint Map,byte X,byte Y,string DungeonHash,uint Movie,string MovieHash);
    private const string Result="native-movie-end-reported:v1";
    private static string Prefix(LocalQuestDefinition q)=>$"dungeon-cinematic:{q.Data[0]}:";
    private static string Key(LocalQuestDefinition q,LocalDungeonState run)=>$"{Prefix(q)}{run.RunId:N}:{q.Id}";
    private static string Input(LocalQuestDefinition q,LocalDungeonState run)=>JsonSerializer.Serialize(new Fact(run.Owner,run.Epoch,run.CharacterId,
        run.RunId,q.Id,q.Hash,run.Definition!.Id,run.Definition.MazeIndex,run.Scene!.MapId,run.Scene.X,run.Scene.Y,
        run.Definition.ResourceHash,q.DungeonCinematicTarget!.Movie,q.DungeonCinematicTarget.ResourceHash));
    public static void RequireDefinition(LocalQuestDefinition q,LocalDungeonState run)
    {
        if(q.Kind!=LocalQuestKind.Cinematic||q.Subtype!=-1||q.Data.Length!=1||q.Data[0]<=0
            ||q.DungeonCinematicTarget is not {} target||target.Movie!=q.Data[0]||target.Map==0
            ||target.ResourceHash is not {Length:64}||!target.ResourceHash.All(Uri.IsHexDigit)||q.TownCinematicTarget is not null
            ||!q.Materials.IsEmpty||q.AwakeningAward is not null||run.Definition is not {} definition
            ||!q.DestinationDungeons.Contains(checked((int)definition.Id))
            ||!LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(definition)).Any(room=>room.MapId==target.Map))
            throw new InvalidDataException("Cinematic movie does not belong to this frozen dungeon definition");
    }
    private static void RequireCurrent(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,LocalDungeonState? run,LocalAccountSnapshot? account)
    {
        if(run is null||account is null||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty
            ||!assets.Current(account)||c.Id!=run.CharacterId||c.Gameplay.Progression.Hp==0||run.Death is not null
            ||run.Scene is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))
            ||run.InCinematicLayer&&!run.InitializedLayers.Contains((room.X,room.Y)))
            throw new InvalidDataException("Movie callback requires the current living owner in a loaded dungeon room");
        RequireDefinition(q,run);
        // 电影舞台层（能源熔炉193 maze3 的70487）里 run.Room 仍是基础房，按 Scene 判定。
        if(run.Scene!.MapId!=q.DungeonCinematicTarget!.Map)
            throw new InvalidDataException("Movie callback is outside its resource map");
    }
    public static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        if(q.Subtype!=-1||q.Data.Length!=1||q.Data[0]<=0||q.DungeonCinematicTarget is not {} target
            ||target.Movie!=q.Data[0]||target.Map==0||q.DestinationDungeons.IsEmpty||q.TownCinematicTarget is not null
            ||active.Remaining[0]>1||active.Remaining[0]==1&&!active.Receipts.IsEmpty
            ||active.Remaining[0]==0&&(active.Receipts.Count!=1||!active.Receipts.Single().StartsWith(Prefix(q),StringComparison.Ordinal)))
            throw new InvalidDataException("Saved dungeon movie objective has no matching callback fact");
    }
    public static LocalCharacter Trigger(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,byte trigger,
        LocalDungeonState? run,LocalAccountSnapshot? account,bool explicitTrigger)
    {
        if(trigger!=0||explicitTrigger)throw new InvalidDataException("Movie callback requires the native implicit zero trigger");
        RequireCurrent(c,assets,q,run,account);
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Movie quest is not active");
        LocalQuestsRules.ValidateActive(q,active);
        if(active.Remaining[0]==0){RequireCompleted(c,assets,q,run,account);return c;}
        string key=Key(q,run!);
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Movie callback fact conflicts with pending progress");
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.SetItem(q.Id,active with {Remaining=[0],Receipts=ImmutableHashSet.Create(key)})}}};
    }
    public static LocalAssetsSnapshot Record(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalCharacter c,
        LocalQuestDefinition q,LocalDungeonState run)
        =>LocalAssetsRules.PlanChange(account,assets,[],[],new(),new(Key(q,run),Input(q,run),Result),c);
    public static void RequireCompleted(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        LocalDungeonState? run,LocalAccountSnapshot? account,bool claimed=false)
    {
        // The callback is bound to its original run, but its committed fact
        // survives logout. Claiming consumes saved progress under the new owner.
        if(account is null||!assets.Current(account)||assets.CharacterId!=c.Id||account.Selected!.Revision!=c.Revision
            ||q.Kind!=LocalQuestKind.Cinematic||q.Subtype!=-1||q.Data.Length!=1||q.Data[0]<=0
            ||q.DungeonCinematicTarget is not {} target||target.Movie!=q.Data[0]||target.Map==0
            ||target.ResourceHash is not {Length:64}||!target.ResourceHash.All(Uri.IsHexDigit)
            ||q.TownCinematicTarget is not null||q.DestinationDungeons.IsEmpty)
            throw new InvalidDataException("Movie completion requires current character assets and a frozen movie objective");
        IEnumerable<string> keys;
        if(!claimed)
        {
            if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Movie quest is not active");
            LocalQuestsRules.ValidateActive(q,active);
            if(active.Remaining[0]!=0)throw new InvalidDataException("Movie has no saved completion report");
            keys=active.Receipts;
        }
        else
        {
            if(c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==0)throw new InvalidDataException("Movie quest has no saved claim");
            keys=assets.Receipts.Keys.Where(key=>key.StartsWith(Prefix(q),StringComparison.Ordinal)
                &&key.EndsWith($":{q.Id}",StringComparison.Ordinal));
        }
        bool found=false;
        foreach(string key in keys)
        {
            if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision
                ||receipt.Result!=Result)
                throw new InvalidDataException("Movie completion lacks its committed callback receipt");
            Fact? fact;
            try{fact=JsonSerializer.Deserialize<Fact>(receipt.Input);}
            catch(JsonException error){throw new InvalidDataException("Movie completion receipt is malformed",error);}
            if(fact is null||fact.Owner==Guid.Empty||fact.Epoch<=0||fact.Run==Guid.Empty||fact.Character!=c.Id
                ||fact.Quest!=q.Id||fact.ObjectiveHash!=q.Hash||fact.Movie!=target.Movie||fact.MovieHash!=target.ResourceHash
                ||fact.Map!=target.Map||!q.DestinationDungeons.Any(id=>id>0&&(uint)id==fact.Dungeon)
                ||fact.DungeonHash is not {Length:64}||!fact.DungeonHash.All(Uri.IsHexDigit)
                ||key!=$"{Prefix(q)}{fact.Run:N}:{q.Id}")
                throw new InvalidDataException("Movie completion receipt differs from its character, quest, map or movie resource");
            found=true;
        }
        if(!found)throw new InvalidDataException("Movie completion has no permanent callback fact");
    }
}
