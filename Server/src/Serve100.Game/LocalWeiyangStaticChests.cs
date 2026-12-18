using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangStaticChestQualification(uint Dungeon,byte Maze,byte RoomX,byte RoomY,uint MapId,
    int StaticIndex,LocalDungeonMonster Monster,string Categories,LocalWeiyangDungeonSource MonsterSource);
public interface ILocalWeiyangStaticChestCatalog
{
    ImmutableArray<LocalDungeonDefinition> PreparedStaticChestDefinitions {get;}
    LocalDungeonDefinition? Get(uint dungeon,byte maze);
}
public interface ILocalWeiyangStaticChestDropCatalog
{
    bool SupportsStaticChest(LocalDungeonState run,ushort actor,LocalDungeonMonster monster);
}
public sealed record LocalWeiyangStaticChestProof(string Policy,Guid RunId,string RunPlanHash,ushort Actor,
    string QualificationHash,string SourceDefinitionHash,ushort ShadowActorFirst,string NativeDropHash,string Rewards);
public sealed record LocalWeiyangStaticChestProjection(LocalDungeonState Shadow,LocalDungeonMonster Monster,
    LocalWeiyangStaticChestQualification Qualification);

public static class LocalWeiyangStaticChestRules
{
    public const string Policy="WeiyangNativeStaticFixture/v1";
    private static string Hash<T>(T value)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    public static LocalWeiyangStaticChestQualification? Qualification(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster)
    {
        if(run.WeiyangEntry is not {} entry)return null;
        if(LocalWeiyangGroundRewards.GetDomain(run,room,actor,monster).Role!="static")return null;
        var projection=entry.RunPlan.Resources.StaticProjections.Single(p=>p.Definition.MazeIndex==run.Definition!.MazeIndex);
        if(projection.StaticChests.IsDefaultOrEmpty)return null;
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        var value=projection.StaticChests.SingleOrDefault(q=>q.RoomX==room.X&&q.RoomY==room.Y&&q.StaticIndex==index);
        if(value is null)return null;
        if(value.Dungeon!=run.Definition!.Id||value.Maze!=run.Definition.MazeIndex||value.MapId!=room.MapId
            ||value.Monster!=monster||monster is not {Type:0,NativeSpawnIndex:null,AiScriptIndex:null,HellPhase:0,Dummy:false,BlocksRoom:true}
            ||!value.Categories.Split(' ',StringSplitOptions.RemoveEmptyEntries).Contains("[fixture]",StringComparer.Ordinal)
            ||string.IsNullOrWhiteSpace(value.MonsterSource.Path)||!LocalWeiyangSampling.IsHash(value.MonsterSource.Sha256))
            throw new InvalidDataException("Weiyang static fixture differs from its complete frozen monster source");
        return value;
    }
    private static LocalDungeonDefinition FrozenSource(LocalDungeonState run)
        =>run.WeiyangEntry!.RunPlan.Resources.StaticProjections.Single(p=>p.Definition.MazeIndex==run.Definition!.MazeIndex).Definition
            with {UsesOrdinaryRewards=true,UsesOrdinaryMonsterDrops=true};
    private static LocalWeiyangStaticChestProjection Project(LocalDungeonState run,LocalDungeonRoom room,ushort actor,
        LocalDungeonMonster monster,LocalDungeonDefinition definition)
    {
        var qualification=Qualification(run,room,actor,monster)??throw new InvalidDataException("Weiyang static fixture has no frozen qualification");
        if(!LocalWeiyangGroundRewards.SameJson(FrozenSource(run),definition))throw new InvalidDataException("Weiyang static source differs from its prepared definition");
        var target=definition.Rooms.Single(r=>r.X==room.X&&r.Y==room.Y);
        if(qualification.StaticIndex<0||qualification.StaticIndex>=target.Monsters.Length||target.Monsters[qualification.StaticIndex]!=monster)
            throw new InvalidDataException("Weiyang static source actor index changed");
        var shadow=run with {Definition=definition,Room=target,ActorFirst=402,WeiyangEntry=null};
        int canonical=LocalDungeonNavigation.ActorBase(shadow)+qualification.StaticIndex;
        int offset=actor-canonical+402;
        if(offset<402||offset>ushort.MaxValue)throw new InvalidDataException("Weiyang static source cannot preserve its actual actor identity");
        shadow=shadow with {ActorFirst=checked((ushort)offset)};
        if(LocalDungeonNavigation.ActorBase(shadow)+qualification.StaticIndex!=actor)throw new InvalidDataException("Weiyang static actor projection changed its network identity");
        return new(shadow,monster,qualification);
    }
    public static LocalWeiyangStaticChestProjection Project(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,ILocalWeiyangStaticChestCatalog catalog)
        =>Project(run,run.Room??run.Definition!.Start,actor,monster,
            catalog.Get(run.Definition!.Id,run.Definition.MazeIndex)??throw new InvalidDataException("Weiyang static source was not prepared"));
    public static LocalWeiyangStaticChestProof Freeze(LocalDungeonState run,ushort actor,LocalWeiyangStaticChestProjection projection,
        string nativeHash,ImmutableArray<LocalDungeonDropReward> rewards)
        =>new(Policy,run.RunId,run.WeiyangEntry!.RunPlan.Hash,actor,Hash(projection.Qualification),Hash(projection.Shadow.Definition),
            projection.Shadow.ActorFirst,nativeHash,JsonSerializer.Serialize(rewards));
    public static void ValidateCommitted(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,
        LocalWeiyangStaticChestProof? proof,ImmutableArray<LocalDungeonGroundDrop> drops)
    {
        if(proof is null)
        {
            if(!drops.IsEmpty)throw new InvalidDataException("Weiyang static rewards lack their native source proof");
            return;
        }
        var projection=Project(run,room,actor,monster,FrozenSource(run));
        if(proof.Policy!=Policy||proof.RunId!=run.RunId||proof.RunPlanHash!=run.WeiyangEntry!.RunPlan.Hash||proof.Actor!=actor
            ||proof.QualificationHash!=Hash(projection.Qualification)||proof.SourceDefinitionHash!=Hash(projection.Shadow.Definition)
            ||proof.ShadowActorFirst!=projection.Shadow.ActorFirst||!LocalWeiyangSampling.IsHash(proof.NativeDropHash)
            ||proof.Rewards!=JsonSerializer.Serialize(drops.Select(d=>d.Reward).ToImmutableArray())
            ||drops.Any(d=>d.Reward.Weiyang is not null))
            throw new InvalidDataException("Weiyang static reward proof differs from its frozen source and actor projection");
    }
}
