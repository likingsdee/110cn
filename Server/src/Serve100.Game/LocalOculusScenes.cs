using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalOculusSpawnBinding(byte X,byte Y,int CurrentIndex,int SourceIndex);
public sealed record LocalOculusSceneArchive(uint Generation,LocalDungeonState Run,ImmutableArray<LocalOculusSpawnBinding> Bindings);
public sealed record LocalOculusSceneState(LocalDungeonState Admission,uint Generation,
    ImmutableArray<LocalOculusSceneArchive> Previous,ImmutableArray<LocalOculusSpawnBinding> Bindings,
    LocalDungeonState? Parked,bool ResumeSelected);
public sealed record LocalOculusResumePlan(LocalDungeonState Run,LocalOculusSceneState Scenes,LocalDungeonActorSpace Actors);

/// <summary>One admission may own several freshly allocated scenes. Immutable
/// archives retain the exact definitions needed to verify earlier death receipts.
/// No spawn-plan column is interpreted by these rules.</summary>
public static class LocalOculusSceneRules
{
    public const string Policy="OculusRetainedScene/v1";
    // A local memory capacity, not an original-game challenge/retreat limit.
    public const int MaximumArchives=128;
    private readonly record struct Spawn(byte X,byte Y,int Index);

    public static LocalOculusSceneState Start(LocalDungeonState run)
    {
        Shape(run);
        if(run.Definition is not {} definition||run.Phase!=LocalDungeonPhase.Loading||run.RunId==Guid.Empty
            ||run.Room!=definition.Start||!run.DeadActors.IsEmpty||!run.DeadPassiveObjects.IsEmpty
            ||!run.GroundDrops.IsEmpty||!run.InitializedRooms.IsEmpty||!run.InitializedLayers.IsEmpty
            ||run.DungeonCleared||run.Death is not null||run.InCinematicLayer
            ||run.MonsterExperienceTotals.IsDefault||run.MonsterExperienceTotals.Length!=4
            ||run.MonsterExperienceTotals.Any(value=>value!=0))
            throw new InvalidDataException("Oculus scene history must begin at its unchanged fresh admission");
        _=LocalDungeonNavigation.ActorBase(run);
        return new(run,1,[],Bindings(definition,[]),null,false);
    }

    public static LocalDungeonState Admission(LocalOculusState party,LocalDungeonState run)=>party.Scenes?.Admission??run;
    public static LocalDungeonState? EffectiveRun(LocalOculusState? party,LocalDungeonState? active)
        =>active is {Phase:not LocalDungeonPhase.Idle}?active:party?.Scenes?.Parked;
    public static IEnumerable<LocalDungeonState> Sources(LocalOculusState party,LocalDungeonState current)
    {
        if(party.Scenes is {} scenes)
            foreach(var archive in scenes.Previous)yield return archive.Run;
        yield return current;
    }

    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalOculusState party,
        LocalOculusModeDefinition mode,LocalDungeonState run)
    {
        var admission=Admission(party,run);
        if(party.Scenes is not null)Shape(admission);
        _=LocalOculusEntryRules.ValidateRun(assets,account,party,mode,admission);
        if(assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(admission.RunId)))
            throw new InvalidDataException("An ended Oculus admission cannot own another scene");
        // Legacy hand-built fixtures have no continuation history. Production
        // first admission always installs Start before permitting a retreat.
        if(party.Scenes is not {} scenes)return;
        Shape(run);if(scenes.Parked is {} retained)Shape(retained);DefinitionShape(mode.Dungeon);
        if(!assets.Current(account)||!run.Current(account)||party.Owner!=account.OwnerGuid||party.Epoch!=account.Epoch
            ||party.CharacterId!=account.Selected?.Id||party.PartyId!=run.RunId||party.Mode!=mode.Mode
            ||party.SourceHash!=mode.SourceHash||scenes.Generation==0||scenes.Generation>MaximumArchives+1
            ||scenes.Previous.IsDefault||scenes.Previous.Length!=scenes.Generation-1
            ||scenes.Previous.Length>MaximumArchives||scenes.Bindings.IsDefault
            ||scenes.Parked is {} parked&&RunHash(parked)!=RunHash(run)
            ||scenes.ResumeSelected&&scenes.Parked is null)
            throw new InvalidDataException("Oculus scene history differs from its current admitted owner");
        _=Start(admission);
        if(DefinitionHash(admission.Definition!)!=DefinitionHash(mode.Dungeon))
            throw new InvalidDataException("Oculus original scene differs from its complete prepared definition");
        var killed=new Dictionary<Spawn,string>();var knownDeaths=new HashSet<string>(StringComparer.Ordinal);
        var knownPassive=new HashSet<string>(StringComparer.Ordinal);var awards=new ulong[4];
        var named=Named(mode.Rules);LocalDungeonState? previous=null;
        for(int index=0;index<=scenes.Previous.Length;index++)
        {
            bool archived=index<scenes.Previous.Length;
            var archive=archived?scenes.Previous[index]:null;
            if(archived&&(archive is null||archive.Run is null||archive.Generation!=index+1||archive.Run.Phase!=LocalDungeonPhase.Ready
                ||archive.Run.Death is not null||archive.Run.DungeonCleared||archive.Bindings.IsDefault))
                throw new InvalidDataException("Oculus scene archive is absent, reordered or not a completed retreat snapshot");
            var current=archived?archive!.Run:run;uint generation=checked((uint)(index+1));
            Shape(current);
            var bindings=archived?archive!.Bindings:scenes.Bindings;
            var expected=Definition(admission.Definition!,generation,killed);
            var expectedBindings=Bindings(admission.Definition!,killed.Keys);
            if(!bindings.SequenceEqual(expectedBindings)||current.Definition is null
                ||DefinitionHash(current.Definition)!=DefinitionHash(expected)
                ||current.Owner!=admission.Owner||current.Epoch!=admission.Epoch||current.CharacterId!=admission.CharacterId
                ||current.RunId!=admission.RunId||current.Gate!=admission.Gate||current.Seed!=admission.Seed
                ||current.RewardLevel!=admission.RewardLevel||current.StartedAtTimestamp!=admission.StartedAtTimestamp
                ||!current.Permissions.SequenceEqual(admission.Permissions)||current.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                ||generation==1&&current.ActorFirst!=admission.ActorFirst
                ||previous is {} prior&&(current.ActorFirst<ActorEnd(prior)||current.DeathCycle<prior.DeathCycle
                    ||current.NextGroundSlot<prior.NextGroundSlot))
                throw new InvalidDataException("Oculus scene definition, actor allocation or stable source binding was changed");
            ValidateScene(account,assets,current,bindings,named,killed,knownDeaths,knownPassive,awards);
            previous=current;
        }
        string deathPrefix=$"dungeon-death:{admission.RunId:N}:";
        string passivePrefix=$"dungeon-passive-death:{admission.RunId:N}:";
        if(assets.Receipts.Keys.Any(key=>key.StartsWith(deathPrefix,StringComparison.Ordinal)&&!knownDeaths.Contains(key)
            ||key.StartsWith(passivePrefix,StringComparison.Ordinal)&&!knownPassive.Contains(key)))
            throw new InvalidDataException("Oculus scene history omitted a permanently committed death");
    }

    public static LocalOculusResumePlan Resume(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalOculusState party,
        LocalOculusModeDefinition mode,LocalDungeonState parked,LocalDungeonActorSpace space)
    {
        Validate(account,assets,party,mode,parked);
        var scenes=party.Scenes;
        if(scenes is null||scenes.Parked is null||!scenes.ResumeSelected||party.Phase!=LocalOculusPhase.Running
            ||scenes.Previous.Length>=MaximumArchives||parked.Phase!=LocalDungeonPhase.Ready||parked.Death is not null
            ||parked.DungeonCleared||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||parked.Room is not {} room||!parked.InitializedRooms.Contains((room.X,room.Y))||mode.StartMaps.IsDefault)
            throw new InvalidDataException("Oculus continuation requires its selected living retained scene within local capacity");
        byte floor=new LocalOculusGridPosition(room.X,room.Y).Floor;
        var starts=mode.StartMaps.Where(start=>start.Floor==floor).ToArray();
        if(starts.Length!=1)throw new InvalidDataException("Oculus continuation has no unique prepared start for its current floor");
        var killed=new Dictionary<Spawn,string>();var named=Named(mode.Rules);
        foreach(var archive in scenes.Previous)
            CollectNamed(assets,archive.Run,archive.Bindings,named,killed);
        CollectNamed(assets,parked,scenes.Bindings,named,killed);
        uint generation=checked(scenes.Generation+1);
        var definition=Definition(scenes.Admission.Definition!,generation,killed);
        var target=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(candidate=>candidate.X==starts[0].X&&candidate.Y==starts[0].Y)
            ??throw new InvalidDataException("Oculus floor start is outside its unchanged prepared rooms");
        var allocation=space.Reserve(account.OwnerGuid,definition);
        var resumed=parked with {Phase=LocalDungeonPhase.Loading,Definition=definition,ActorFirst=allocation.First,Room=target,
            DeadActors=ImmutableHashSet<ushort>.Empty,DeadPassiveObjects=ImmutableHashSet<(byte,byte,uint)>.Empty,
            GroundDrops=ImmutableDictionary<uint,LocalDungeonGroundDrop>.Empty,
            ClearedRooms=LocalDungeonNavigation.OrderedRooms(definition).Where(candidate=>candidate.Monsters.All(monster=>!monster.BlocksRoom))
                .Select(candidate=>(candidate.X,candidate.Y)).ToImmutableHashSet(),
            DungeonCleared=false,ClearElapsedMilliseconds=0,Death=null,LastRevived=false,
            Visited=ImmutableHashSet.Create((target.X,target.Y)),InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty,
            InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty,InCinematicLayer=false,TransitionMode=0,LastLayerSequence=null};
        var next=new LocalOculusSceneState(scenes.Admission,generation,
            scenes.Previous.Add(new(scenes.Generation,parked,scenes.Bindings)),Bindings(scenes.Admission.Definition!,killed.Keys),null,false);
        Validate(account,assets,party with {Scenes=next},mode,resumed);
        return new(resumed,next,allocation.Next);
    }

    private static void ValidateScene(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        ImmutableArray<LocalOculusSpawnBinding> bindings,HashSet<uint> named,Dictionary<Spawn,string> killed,
        HashSet<string> knownDeaths,HashSet<string> knownPassive,ulong[] awards)
    {
        var rooms=LocalDungeonNavigation.OrderedRooms(run.Definition!);
        var positions=rooms.Select(room=>(room.X,room.Y)).ToHashSet();
        if(run.Room is not {} actual||!positions.Contains((actual.X,actual.Y))
            ||RoomHash(actual)!=RoomHash(rooms.Single(room=>room.X==actual.X&&room.Y==actual.Y))
            ||run.NextGroundSlot is <1 or >ushort.MaxValue||run.MonsterExperienceTotals.IsDefault||run.MonsterExperienceTotals.Length!=4
            ||run.InitializedRooms.Any(position=>!positions.Contains(position)||!run.Visited.Contains(position))
            ||run.Visited.Any(position=>!positions.Contains(position))||run.ClearedRooms.Any(position=>!positions.Contains(position))
            ||run.InitializedLayers.Any(position=>!rooms.Any(room=>room.X==position.X&&room.Y==position.Y&&room.CinematicLayer is not null))
            ||run.InCinematicLayer&&actual.CinematicLayer is null)
            throw new InvalidDataException("Oculus current room or scene lifecycle leaves its complete definition");
        int end=ActorEnd(run);
        if(LocalDungeonNavigation.Scenes(rooms).SelectMany(room=>room.PassiveObjectCodes)
            .Any(code=>code>=run.ActorFirst&&code<end))
            throw new InvalidDataException("Oculus actors overlap native passive object identities");
        var seen=new HashSet<ushort>();var drops=new Dictionary<uint,LocalDungeonGroundDrop>();
        bool clearProof=false;
        foreach(var room in rooms)
        {
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int index=0;index<room.Monsters.Length;index++)
            {
                ushort actor=checked((ushort)(first+index));if(!run.DeadActors.Contains(actor))continue;
                seen.Add(actor);
                if(!run.InitializedRooms.Contains((room.X,room.Y))||room.Monsters[index].Type>3)
                    throw new InvalidDataException("Oculus death is outside a confirmed loaded monster source");
                var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
                if(!knownDeaths.Add(key))throw new InvalidDataException("Oculus archives reuse an actor death identity");
                awards[room.Monsters[index].Type]+=death.ExperienceAward;
                foreach(var drop in death.Drops)
                    if(!drops.TryAdd(drop.ObjectKey,drop)||drop.SceneSlot>=run.NextGroundSlot)
                        throw new InvalidDataException("Oculus ground slots differ from their committed death source");
                if(death.DungeonCleared)
                {
                    if(death.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds)throw new InvalidDataException("Oculus clear clock differs from its committed death");
                    clearProof=true;
                }
                if(named.Contains(room.Monsters[index].Code))AddNamed(assets,run,room,index,bindings,killed);
            }
            if(run.ClearedRooms.Contains((room.X,room.Y))&&room.Monsters.Any(monster=>monster.BlocksRoom)
                &&(!run.InitializedRooms.Contains((room.X,room.Y))||!LocalDungeonCombatRules.RoomCleared(run,room)))
                throw new InvalidDataException("Oculus room clearance lacks all committed blocking deaths");
        }
        if(!seen.SetEquals(run.DeadActors)||!awards.Select(value=>(uint)Math.Min(uint.MaxValue,value)).SequenceEqual(run.MonsterExperienceTotals)
            ||run.DungeonCleared!=clearProof)
            throw new InvalidDataException("Oculus deaths, cumulative experience or completion differ from permanent receipts");
        foreach(var passive in run.DeadPassiveObjects)
        {
            var room=rooms.SingleOrDefault(candidate=>candidate.X==passive.X&&candidate.Y==passive.Y)
                ??throw new InvalidDataException("Oculus passive death leaves its prepared room");
            if(!run.InitializedRooms.Contains((room.X,room.Y))
                ||LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,passive.Code) is null)
                throw new InvalidDataException("Oculus passive death has no complete committed source");
            knownPassive.Add(LocalDungeonCombatRules.PassiveKey(run,room,passive.Code));
        }
        var groundSlots=new HashSet<ushort>();
        foreach(var pair in run.GroundDrops)
            if(pair.Value is null||pair.Key!=pair.Value.ObjectKey||!drops.TryGetValue(pair.Key,out var committed)
                ||JsonSerializer.Serialize(pair.Value)!=JsonSerializer.Serialize(committed)||!groundSlots.Add(pair.Value.SceneSlot))
                throw new InvalidDataException("Oculus live ground object lacks its unchanged death qualification");
    }

    private static void CollectNamed(LocalAssetsSnapshot assets,LocalDungeonState run,ImmutableArray<LocalOculusSpawnBinding> bindings,
        HashSet<uint> named,Dictionary<Spawn,string> killed)
    {
        foreach(var room in LocalDungeonNavigation.OrderedRooms(run.Definition!))
        {
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int index=0;index<room.Monsters.Length;index++)
                if(run.DeadActors.Contains(checked((ushort)(first+index)))&&named.Contains(room.Monsters[index].Code))
                    AddNamed(assets,run,room,index,bindings,killed);
        }
    }
    private static void AddNamed(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,int index,
        ImmutableArray<LocalOculusSpawnBinding> bindings,Dictionary<Spawn,string> killed)
    {
        var binding=bindings.SingleOrDefault(value=>value.X==room.X&&value.Y==room.Y&&value.CurrentIndex==index)
            ??throw new InvalidDataException("Oculus named death has no stable source index");
        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})+index));
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);var receipt=assets.Receipts[key];
        if(!killed.TryAdd(new(room.X,room.Y,binding.SourceIndex),Hash(key,receipt.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),receipt.Input,receipt.Result)))
            throw new InvalidDataException("Oculus named source was killed again in another scene");
    }
    private static HashSet<uint> Named(LocalOculusModeRules rules)=>rules.GrimSeekers.Select(value=>value.Id)
        .Concat(rules.Imposters.Select(value=>value.Id)).Concat(rules.Kaiju.Select(value=>value.Id))
        .Concat(rules.SoryunMonsterIds).Concat(rules.KillCoinLimitBonuses.Select(value=>value.Id))
        .Concat(rules.KillTimeoverBonuses.Select(value=>value.Id))
        .Concat(new[]{rules.BossMonsterId,rules.LuiseMonsterId,rules.RoseberyRonMonsterId,rules.ShopOpenMonsterId})
        .Where(id=>id!=0).ToHashSet();

    private static ImmutableArray<LocalOculusSpawnBinding> Bindings(LocalDungeonDefinition source,IEnumerable<Spawn> removed)
    {
        var killed=removed.ToHashSet();var result=ImmutableArray.CreateBuilder<LocalOculusSpawnBinding>();
        foreach(var room in LocalDungeonNavigation.OrderedRooms(source))
        {
            int current=0;
            for(int index=0;index<room.Monsters.Length;index++)
                if(!killed.Contains(new(room.X,room.Y,index)))result.Add(new(room.X,room.Y,current++,index));
        }
        return result.ToImmutable();
    }
    private static LocalDungeonDefinition Definition(LocalDungeonDefinition source,uint generation,Dictionary<Spawn,string> killed)
    {
        if(generation==1)return source;
        var rooms=LocalDungeonNavigation.OrderedRooms(source).ToDictionary(room=>(room.X,room.Y),room=>room with
            {Monsters=room.Monsters.Where((_,index)=>!killed.ContainsKey(new(room.X,room.Y,index))).ToImmutableArray()});
        // The shared navigation owner requires a repeated Start row to be the
        // same record, including the immutable monster-array identity.
        return source with {Start=rooms[(source.Start.X,source.Start.Y)],Rooms=source.Rooms.Select(room=>rooms[(room.X,room.Y)]).ToImmutableArray(),
            ResourceHash=Hash(Policy,DefinitionHash(source),generation.ToString(System.Globalization.CultureInfo.InvariantCulture),
                JsonSerializer.Serialize(killed.OrderBy(pair=>pair.Key.Y).ThenBy(pair=>pair.Key.X).ThenBy(pair=>pair.Key.Index)
                    .Select(pair=>new{pair.Key.X,pair.Key.Y,SourceIndex=pair.Key.Index,Death=pair.Value}).ToArray()))};
    }
    private static int ActorEnd(LocalDungeonState run)
    {
        _=LocalDungeonNavigation.ActorBase(run);
        return checked(run.ActorFirst+Math.Max(1,LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Definition!))
            .Sum(room=>room.Monsters.Length+room.Companions.Length)));
    }
    private static void Shape(LocalDungeonState run)
    {
        if(run is null||run.Definition is null||run.Permissions.IsDefault||run.DeadActors is null
            ||run.DeadPassiveObjects is null||run.GroundDrops is null||run.ClearedRooms is null||run.Visited is null
            ||run.InitializedRooms is null||run.InitializedLayers is null||run.MonsterExperienceTotals.IsDefault)
            throw new InvalidDataException("Oculus scene snapshot contains an absent collection or definition");
        DefinitionShape(run.Definition);
    }
    private static void DefinitionShape(LocalDungeonDefinition definition)
    {
        if(definition is null||definition.Start is null||definition.Rooms.IsDefault||definition.SelectableDifficulties.IsDefault
            ||definition.QuestConnections is null||definition.ResourceHash is not {Length:64}||definition.ResourceHash.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidDataException("Oculus scene definition lacks complete immutable resource metadata");
        foreach(var room in definition.Rooms.Prepend(definition.Start))
        {
            if(room is null)throw new InvalidDataException("Oculus scene contains an absent room");
            foreach(var scene in room.CinematicLayer is {} layer?new[]{room,layer}:new[]{room})
                if(scene.X>=10||scene.Y>=6||scene.Monsters.IsDefault||scene.Companions.IsDefault||scene.PassiveObjectCodes.IsDefault
                    ||scene.MapAliases is null||scene.NpcTemplates is null||scene.CinematicLayer is {CinematicLayer:not null}
                    ||scene.Monsters.Any(monster=>monster is null||monster.Code==0||monster.Level==0||monster.Type>3)
                    ||scene.Companions.Any(companion=>companion is null))
                    throw new InvalidDataException("Oculus scene contains incomplete or unsupported native room metadata");
        }
        _=LocalDungeonNavigation.OrderedRooms(definition);
    }
    private static object RoomShape(LocalDungeonRoom room)=>new{room.X,room.Y,room.MapId,room.Gates,
        Monsters=room.Monsters.ToArray(),MapAliases=room.MapAliases.Order().ToArray(),PassiveObjectCodes=room.PassiveObjectCodes.ToArray(),
        NpcTemplates=room.NpcTemplates.Order().ToArray(),Companions=room.Companions.ToArray(),
        CinematicLayer=room.CinematicLayer is {} layer?RoomShape(layer):null};
    private static string RoomHash(LocalDungeonRoom room)=>Hash(JsonSerializer.Serialize(RoomShape(room)));
    private static string DefinitionHash(LocalDungeonDefinition definition)=>Hash(JsonSerializer.Serialize(new
    {
        definition.Id,definition.MinimumLevel,definition.MazeIndex,definition.BossX,definition.BossY,Start=RoomShape(definition.Start),
        Rooms=definition.Rooms.Select(RoomShape).ToArray(),definition.ExperienceMultiplier,definition.ResourceHash,
        QuestConnections=definition.QuestConnections.Order().ToArray(),definition.Difficulty,definition.DisableDrops,
        definition.DisableClearReward,definition.DisableExperience,definition.UsesOrdinaryRewards,definition.EntryFatigueCost,
        definition.RoomFatigueCost,SelectableDifficulties=definition.SelectableDifficulties.ToArray(),definition.Tournament
    }));
    private static string RunHash(LocalDungeonState run)=>Hash(JsonSerializer.Serialize(new
    {
        run.Owner,run.Epoch,run.CharacterId,run.Phase,run.Gate,Permissions=run.Permissions.ToArray(),
        Definition=run.Definition is {} definition?DefinitionHash(definition):null,run.Seed,run.RunId,run.ActorFirst,run.RewardLevel,run.StartedAtTimestamp,
        DeadActors=run.DeadActors.Order().ToArray(),DeadPassiveObjects=run.DeadPassiveObjects.OrderBy(value=>value.Y).ThenBy(value=>value.X).ThenBy(value=>value.Code).Select(value=>new{value.X,value.Y,value.Code}).ToArray(),
        GroundDrops=run.GroundDrops.OrderBy(pair=>pair.Key).Select(pair=>pair.Value).ToArray(),run.NextGroundSlot,
        ClearedRooms=Positions(run.ClearedRooms),run.DungeonCleared,run.ClearElapsedMilliseconds,MonsterExperienceTotals=run.MonsterExperienceTotals.ToArray(),
        Room=run.Room is {} room?RoomShape(room):null,run.Death,run.DeathCycle,run.LastRevived,Visited=Positions(run.Visited),
        InitializedRooms=Positions(run.InitializedRooms),run.InCinematicLayer,run.TransitionMode,run.LastLayerSequence,InitializedLayers=Positions(run.InitializedLayers)
    }));
    private static object[] Positions(IEnumerable<(byte X,byte Y)> positions)=>positions.OrderBy(value=>value.Y).ThenBy(value=>value.X)
        .Select(value=>(object)new{value.X,value.Y}).ToArray();
    private static string Hash(params string[] values)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);Span<byte> length=stackalloc byte[4];
        foreach(string value in values)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(value);System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length,bytes.Length);
            hash.AppendData(length);hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
