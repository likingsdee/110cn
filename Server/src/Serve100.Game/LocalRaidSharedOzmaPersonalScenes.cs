using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidSharedPersonalSceneKind { NormalEgo,SpecialEgo,Counter }
public enum LocalRaidSharedPersonalScenePhase { Loading,Ready,Returned,Retired }
public enum LocalRaidSharedPersonalSceneAction { Loaded,MonsterDeath,PlayerDeath }
public sealed record LocalRaidSharedPersonalSceneFence(LocalRaidSharedRunFence Parent,Guid SceneId,long Generation,LocalRaidSharedAdmissionIdentity Member);
public sealed record LocalRaidSharedPersonalSceneInput(LocalRaidSharedPersonalSceneFence Fence,LocalRaidSharedPersonalSceneAction Action,
    ushort Actor,ushort Sequence):LocalRaidSharedRuntimeInput
{public LocalRaidSharedDeathReport? Report {get;init;}}
public sealed record LocalRaidSharedPersonalScene(LocalRaidSharedPersonalSceneFence Fence,long Version,Guid EnterOperation,
    LocalRaidSharedPersonalSceneKind Kind,LocalRaidSharedPersonalScenePhase Phase,LocalDungeonRoom ParentRoom,LocalDungeonRoom BaseRoom,
    LocalDungeonRoom Room,ushort ActorFirst,int ActorHighWater,ImmutableHashSet<ushort> DeadActors,long EnteredAtTick,long DeadlineTick,
    long MercyUntilTick,int SpawnX,int SpawnY,string BindingIdentity)
{
    public bool Active=>Phase is LocalRaidSharedPersonalScenePhase.Loading or LocalRaidSharedPersonalScenePhase.Ready;
    public bool ParentLoaded {get;init;}
    public bool AwaitingParentLoad=>Phase==LocalRaidSharedPersonalScenePhase.Returned&&!ParentLoaded;
    public long MercyDurationTicks {get;init;}
    public int ClearSanityAmount {get;init;}
}
public sealed record LocalRaidSharedPersonalSceneEnteredEffect(StageExecutionScope Scope,Guid EvidenceId,LocalRaidSharedPersonalScene Scene)
    :LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedPersonalSceneReturnedEffect(StageExecutionScope Scope,Guid EvidenceId,LocalRaidSharedPersonalScene Scene,string Reason)
    :LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedPersonalSanityEffect(StageExecutionScope Scope,Guid EvidenceId,LocalRaidSharedPersonalSceneFence Scene,
    OzmaSanityMember Before,OzmaSanityMember After):LocalRaidSharedSourceEffect(Scope,EvidenceId);
// Actual provider products. Victim is a dynamic source-declared spawn; BaseRoom remains the unmodified prepared map.
public sealed record LocalRaidSharedOzmaVictimInput(LocalDungeonMonster Monster,string MobEntrySha256)
{public string? DefinitionIdentity {get;init;}}
public sealed record LocalRaidSharedOzmaPersonalRoom(LocalRaidDungeonDefinition Prepared,LocalDungeonRoom BaseRoom,
    LocalDungeonMonster? Victim,int SpawnX,int SpawnY);
public interface ILocalRaidSharedPersonalSceneServices
{LocalRaidSharedOzmaPersonalBindings? GetPersonalBindings(StageProgram program);}

public sealed class LocalRaidSharedOzmaPersonalBindings
{
    public const string Policy="SharedSourcePersonalEgoV1";
    public string SourceIdentity {get;}
    public string Identity {get;}
    private readonly ImmutableDictionary<(uint,LocalRaidSharedPersonalSceneKind,byte),LocalRaidSharedOzmaPersonalRoom> rooms;
    public int NormalSeconds {get;} public int SpecialSeconds {get;} public int ClearSanity {get;} public int MercyMilliseconds {get;}
    private LocalRaidSharedOzmaPersonalBindings(StageProgram program,ImmutableDictionary<(uint,LocalRaidSharedPersonalSceneKind,byte),LocalRaidSharedOzmaPersonalRoom> rooms,
        ImmutableArray<LocalRaidSharedOzmaVictimInput> victims)
    {
        SourceIdentity=StageRuntimeKernel.SourceIdentity(program);this.rooms=rooms;
        var fields=OzmaSanityDefinition.Freeze(program).Fields;
        NormalSeconds=fields["EGO IN CHAOS MAP TIME"][0];SpecialSeconds=fields["SPECIAL EGO IN CHAOS MAP TIME"][0];
        ClearSanity=fields["EGO IN CHAOS MAP CLEAR"][0];MercyMilliseconds=fields["EGO IN CHAOS MAP RETURN MERCY TIME"][0];
        if(NormalSeconds<=0||SpecialSeconds<=0||ClearSanity<=0||MercyMilliseconds<0)throw new InvalidDataException("Invalid exact personal ego source times");
        Identity=OzmaSanityIdentity.Hash(w=>
        {
            w.Write(Policy);w.Write(SourceIdentity);
            foreach(var pair in rooms.OrderBy(pair=>pair.Key.Item1).ThenBy(pair=>pair.Key.Item2).ThenBy(pair=>pair.Key.Item3))
            {w.Write(pair.Key.Item1);w.Write((int)pair.Key.Item2);w.Write(pair.Key.Item3);w.Write(pair.Value.Prepared.SourceHash);w.Write(pair.Value.Prepared.Layout.ResourceHash);w.Write(pair.Value.BaseRoom.MapId);w.Write(pair.Value.SpawnX);w.Write(pair.Value.SpawnY);}
            foreach(var value in victims.OrderBy(value=>value.Monster.Code)){w.Write(value.Monster.Code);w.Write(value.Monster.Level);w.Write(value.Monster.Type);w.Write(value.MobEntrySha256);w.Write(value.DefinitionIdentity??"");w.Write(value.Monster.NativeSpawnIndex??0);}
        });
    }
    public LocalRaidSharedOzmaPersonalRoom Get(LocalRaidSharedRun run,LocalRaidSharedPersonalSceneKind kind,byte slot)
        =>rooms.TryGetValue((run.Prepared.Dungeon,kind,slot),out var room)&&room.Prepared.Mode==run.Prepared.Mode&&room.Prepared.SourceHash==run.Prepared.SourceHash
            &&room.Prepared.Layout.ResourceHash==run.Prepared.Layout.ResourceHash?room:throw new InvalidDataException("No exact prepared member ego room/source");
    public static LocalRaidSharedOzmaPersonalBindings Freeze(StageProgram program,ImmutableArray<LocalRaidDungeonDefinition> prepared,
        ImmutableArray<LocalRaidSharedOzmaVictimInput> victims)
    {
        InvalidDataException Bad(string reason)=>new("Personal ego binding: "+reason);
        bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
        if(program.RaidType!=7||program.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide)||prepared.IsDefaultOrEmpty||victims.IsDefault||victims.Length!=2||victims.Any(value=>value is null
            ||value.Monster is null||value.Monster.Dummy||value.Monster.Level==0||!value.Monster.BlocksRoom||value.Monster.Type>3
            ||value.Monster.AiScriptIndex is not null||value.Monster.NativeSpawnIndex is null or <10000 or >=20000
            ||!Digest(value.MobEntrySha256)||value.DefinitionIdentity is not null&&!Digest(value.DefinitionIdentity)))throw Bad("Actual indexed dynamic victim definitions required");
        var fields=OzmaSanityDefinition.Freeze(program).Fields;
        uint normal=checked((uint)fields["EGO IN VICTIM MONSTER INDEX"][0]),special=checked((uint)fields["SPECIAL EGO IN VICTIM MONSTER INDEX"][0]);
        if(normal==special||!victims.Select(value=>value.Monster.Code).ToHashSet().SetEquals(new[]{normal,special}))throw Bad("Victims differ from the two exact source declarations");
        var maps=OzmaDomainDefinition.Freeze(program).Move.ToDictionary(value=>(uint)value.Map.Value,value=>value.RawGate);
        var result=ImmutableDictionary.CreateBuilder<(uint,LocalRaidSharedPersonalSceneKind,byte),LocalRaidSharedOzmaPersonalRoom>();
        foreach(var dungeon in prepared)
        {
            if(dungeon.RaidType!=7||dungeon.Mode!=program.Mode||dungeon.StageIndex>1||dungeon.Layout.Id!=dungeon.Dungeon||!Digest(dungeon.SourceHash)||!Digest(dungeon.Layout.ResourceHash))throw Bad("Actual selected-mode prepared dungeon required");
            foreach(var (tag,kind,gate,code) in new[]{("EGO IN CHAOS MAP GRID",LocalRaidSharedPersonalSceneKind.NormalEgo,0,normal),
                ("SPECIAL EGO IN CHAOS MAP GRID",LocalRaidSharedPersonalSceneKind.SpecialEgo,1,special)})
            {
                bool guide=program.Mode==LocalRaidMode.Guide;
                var rows=program.Common.PreludeOpaque.Where(row=>row.Tag==(guide?"SINGLE EGO IN CHAOS MAP GRID":tag)).ToArray();
                if(rows.Length!=1||rows[0].Atoms.Length!=(guide?8:16)||rows[0].Atoms.Any(atom=>atom is not StageRawInteger))throw Bad("Exact selected-mode source grid/spawn tuples required");
                var raw=rows[0].Atoms.Cast<StageRawInteger>().Select(atom=>atom.Value).ToArray();
                for(byte slot=0;slot<(guide?1:4);slot++)
                {
                    int at=guide?(kind==LocalRaidSharedPersonalSceneKind.NormalEgo?0:4):slot*4;
                    if(raw[at] is <0 or >255||raw[at+1] is <0 or >255||raw[at+2]<0||raw[at+3]<0)throw Bad("Invalid source personal grid tuple");
                    var matching=LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(dungeon.Layout)).Where(room=>room.X==raw[at]&&room.Y==raw[at+1]
                        &&maps.GetValueOrDefault(room.MapId,-1)==(guide?gate+2:gate)).ToArray();
                    if(matching.Length==0)continue;if(matching.Length!=1)throw Bad("Ambiguous prepared personal map");
                    var room=matching[0];var actor=victims.Single(value=>value.Monster.Code==code).Monster;
                    result.Add((dungeon.Dungeon,kind,slot),new(dungeon,room,actor,raw[at+2],raw[at+3]));
                    if(kind==LocalRaidSharedPersonalSceneKind.NormalEgo)result.Add((dungeon.Dungeon,LocalRaidSharedPersonalSceneKind.Counter,slot),new(dungeon,room,null,raw[at+2],raw[at+3]));
                }
            }
        }
        if(!result.Keys.Any(key=>key.Item2==LocalRaidSharedPersonalSceneKind.NormalEgo)||!result.Keys.Any(key=>key.Item2==LocalRaidSharedPersonalSceneKind.SpecialEgo))throw Bad("No actual normal/special ego room set");
        return new(program,result.ToImmutable(),victims);
    }
}
