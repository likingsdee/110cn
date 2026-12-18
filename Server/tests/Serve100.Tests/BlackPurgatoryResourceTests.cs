using System.Text.Json;
using Serve100.Host;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BlackPurgatoryResourceTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Unlimited Exile lobby and Black Purgatory daily selector receive available counters before play",OtherLobbyCounters);
        yield return("Black Purgatory lobby sends all four entry and weekly reward counters before team creation",LobbyCounters);
        yield return("Actual semiraid unlimited policy preserves all four prepared resource catalogs on one provider",UnlimitedCatalogs);
        yield return("Actual Black Purgatory town resources accept the captured ungrouped waiting-room departure",async ()=>
        {
            using var resources=Resources();var towns=new LocalTownRoutes(resources);towns.Prepare();
            await BlackPurgatoryEntryTests.DepartureRoom(false,towns);
        });
        yield return("Actual Black Purgatory freezes four modes ten complete mazes and source event positions",ActualResources);
        yield return("Black Purgatory rejects missing event positions and escaping warp endpoints",Malformed);
        yield return("Actual Black Purgatory local event fallback freezes one layout and valid native source slots per challenge",Layouts);
        yield return("Actual Black Purgatory reward source stays static while claim authenticates its dynamic scene hash",LayoutRewards);
        yield return("Actual Black Purgatory frozen event layouts and Exile stages retain authenticated world material drops",LayoutMaterials);
    }
    private sealed class LobbyReady(string status="LocalEntrySpecialLobbyReady") : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(status));
    }
    private sealed class DailyCounts : ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("Lobby projection must never draw rewards");
    }
    private static async Task LobbyCounters()
    {
        using var resources=Resources();
        foreach(bool unlimited in new[]{false,true})
        {
            var catalog=new LocalBlackPurgatoryCatalog(resources,unlimited);catalog.Prepare();
            var rewards=new LocalBlackExileRewardCatalog(resources,new LocalPvfItemTemplates(resources),new LocalCommerceCatalog(resources));
            rewards.Prepare(catalog.Modes.SelectMany(mode=>mode.Mazes).Select(maze=>maze.Dungeon));
            var store=new LocalPartyDungeonCoordinatorTests.MemoryStore();
            await using var session=new GameSession(16,new LocalDungeonSpecialRewardCountExecutor(store,new DailyCounts(),
                new LocalPartyDungeonCoordinatorTests.Publisher(),blackPurgatory:catalog,blackRewards:rewards));
            var (source,assets)=LocalEvildomWarAdmissionTests.Source();
            var account=source with {OwnerGuid=session.Id,Phase=LocalEntryPhase.Selected};
            assets=assets with {Owner=session.Id};
            store.Accounts.Add(account.Account,new(account,assets));
            var player=new LocalPartyDungeonCoordinatorTests.Player(session,73);
            await player.Publish(account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true){SpecialChannelId=73});
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
            var route=LocalDungeonSpecialRewardsModule.Routes([new(key,new LobbyReady())]).Single().Value;
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=73};
            await route.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,120,42,false,[],[]),context,default);
            var ids=new uint[]{100000521,100000526,100000527,100002663};
            Check.Equal(5,frames.Count);
            for(int i=0;i<ids.Length;i++)
            {
                Check.Equal((ushort)537,frames[i].Opcode);
                Check.Bytes(new PacketWriter(6).U32(ids[i]).U8(1).U8(unlimited?(byte)1:(byte)2).Bytes(),frames[i].Body);
            }
            Check.Equal((ushort)1734,frames[4].Opcode);
            var expected=new PacketWriter(26).U8(5).U32(100000002).U8(6);
            foreach(uint id in ids)expected.U32(id).U8(1);
            Check.Bytes(expected.Bytes(),frames[4].Body);Check.Equal(0,store.Commits);
        }
    }
    private static async Task OtherLobbyCounters()
    {
        using var resources=Resources();
        var rewards=BlackExileRewardTests.PrepareActualRewards(resources);
        foreach(bool unlimited in new[]{false,true})
        {
            var store=new LocalPartyDungeonCoordinatorTests.MemoryStore();
            await using var session=new GameSession(16,new LocalDungeonSpecialRewardCountExecutor(store,new DailyCounts(),
                new LocalPartyDungeonCoordinatorTests.Publisher(),unlimitedRaidChallenges:unlimited,blackRewards:rewards));
            var (source,assets)=LocalEvildomWarAdmissionTests.Source();
            var account=source with {OwnerGuid=session.Id,Phase=LocalEntryPhase.Selected};
            assets=assets with {Owner=session.Id};
            store.Accounts.Add(account.Account,new(account,assets));
            var player=new LocalPartyDungeonCoordinatorTests.Player(session);
            foreach(var (channel,status) in new[]{(72,"LocalEntrySpecialLobbyLoading"),(72,"LocalEntrySpecialLobbyReady"),(19,"LocalEntryTownReady")})
            {
                bool exile=channel==72;
                await player.Publish(account,assets,exile?new LocalChannelState(LocalChannelKind.SpecialLobby,true){SpecialChannelId=72}
                    :new LocalChannelState(LocalChannelKind.Town,true));
                var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
                var handler=LocalDungeonSpecialRewardsModule.Routes([new(key,new LobbyReady(status))]).Single().Value;
                var frames=new List<WirePacket>();
                var context=new RouteContext(session,(raw,_)=>{
                    frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
                },(_,_)=>ValueTask.CompletedTask){ChannelId=channel};
                await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,120,42,false,[],[]),context,default);
                Check.Equal(exile&&unlimited?2:1,frames.Count);
                if(exile&&unlimited)
                {
                    Check.Equal(LocalExilePackets.CountersOpcode,frames[0].Opcode);Check.Bytes([0,0,0],frames[0].Body);
                }
                uint[] extra=!unlimited?[]:exile?[100000381,100000386,100002668]:[100000522,100000523,100000524,100000525];
                var expected=new PacketWriter(1+5*(1+extra.Length)).U8((byte)(1+extra.Length)).U32(100000002).U8(6);
                foreach(uint id in extra)expected.U32(id).U8(1);
                Check.Equal((ushort)1734,frames[^1].Opcode);Check.Bytes(expected.Bytes(),frames[^1].Body);
            }
            Check.Equal(0,store.Commits);
        }
    }
    private static Task UnlimitedCatalogs()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var oculus=new LocalOculusCatalog(resources);var unlimitedOculus=new LocalOculusCatalog(resources,true);
        Check.Equal(oculus.Prepare(),unlimitedOculus.Prepare());
        foreach(var mode in unlimitedOculus.Modes)
        {
            Check.True(mode.Rules.UnlimitedChallenges);Check.True(!oculus.Get(mode.Mode)!.Rules.UnlimitedChallenges);
            Check.Equal(JsonSerializer.Serialize(oculus.Get(mode.Mode)),JsonSerializer.Serialize(mode with {Rules=mode.Rules with {UnlimitedChallenges=false}}));
        }
        var evildom=new LocalEvildomWarCatalog(resources);var unlimitedEvildom=new LocalEvildomWarCatalog(resources,true);
        Check.Equal(evildom.Prepare(),unlimitedEvildom.Prepare());Check.True(unlimitedEvildom.Rules.UnlimitedChallenges);
        foreach(var mode in unlimitedEvildom.Modes)
        {
            Check.True(ReferenceEquals(unlimitedEvildom.Rules,mode.Rules));Check.True(!evildom.Get(mode.Mode)!.Rules.UnlimitedChallenges);
            Check.Equal(JsonSerializer.Serialize(evildom.Get(mode.Mode)),JsonSerializer.Serialize(mode with {Rules=mode.Rules with {UnlimitedChallenges=false}}));
        }
        var exile=new LocalExileCatalog(resources);var unlimitedExile=new LocalExileCatalog(resources,true);
        Check.Equal(exile.Prepare(),unlimitedExile.Prepare());
        foreach(var mode in unlimitedExile.Modes)
        {
            Check.True(mode.Rules.UnlimitedChallenges);Check.True(!exile.Get(mode.Mode)!.Rules.UnlimitedChallenges);
            Check.Equal(JsonSerializer.Serialize(exile.Get(mode.Mode)),JsonSerializer.Serialize(mode with {Rules=mode.Rules with {UnlimitedChallenges=false}}));
        }
        var black=new LocalBlackPurgatoryCatalog(resources);var unlimitedBlack=new LocalBlackPurgatoryCatalog(resources,true);
        Check.Equal(black.Prepare(),unlimitedBlack.Prepare());
        foreach(var mode in unlimitedBlack.Modes)
        {
            Check.True(mode.Rules.UnlimitedChallenges);Check.True(!black.Get(mode.Mode)!.Rules.UnlimitedChallenges);
            Check.Equal(JsonSerializer.Serialize(black.Get(mode.Mode)),JsonSerializer.Serialize(mode with {Rules=mode.Rules with {UnlimitedChallenges=false}}));
        }
        return Task.CompletedTask;
    }
    private static PvfResourceProvider Resources()=>new(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
        Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
    private static Task ActualResources()
    {
        using var resources=Resources();var catalog=new LocalBlackPurgatoryCatalog(resources);
        Check.Equal(4,catalog.Prepare());Check.Equal(4,catalog.Prepare());
        Check.True(catalog.Modes.Select(mode=>mode.Mode).SequenceEqual(new ushort[]{0,2,5,6}));
        Check.True(catalog.Get(1) is null);
        foreach(var mode in catalog.Modes)
        {
            bool branched=mode.Mode is 0 or 6;
            Check.Equal(branched?3:2,mode.Mazes.Length);
            Check.Equal((ushort)30,mode.Rules.NeedFatigue);Check.Equal(1500,mode.Rules.PlayTimeSeconds);
            Check.Equal(300,mode.Rules.WarningPlayTimeSeconds);Check.Equal(mode.Mode==0?(byte)4:(byte)1,mode.Rules.MinimumMembers);
            Check.Equal(new LocalBlackPurgatoryAreaPosition(85,1,680,130),mode.Rules.RecruitingArea);
            Check.Equal(new LocalBlackPurgatoryAreaPosition(85,2,350,220),mode.Rules.WaitingArea);
            Check.Equal(5,mode.Rules.SourceCoinLimit);Check.Equal(64,mode.Rules.SourceHash.Length);
            foreach(var maze in mode.Mazes)
            {
                Check.Equal(branched?30:11,maze.Dungeon.Rooms.Length);
                Check.Equal((byte)2,maze.Dungeon.Difficulty);Check.Equal((byte)100,maze.Dungeon.MinimumLevel);
                Check.Equal((ushort)30,maze.Dungeon.EntryFatigueCost);Check.Equal((ushort)0,maze.Dungeon.RoomFatigueCost);
                Check.True(!maze.Dungeon.UsesOrdinaryRewards&&!maze.Dungeon.UsesOrdinaryMonsterDrops);
                Check.Equal(branched?15:1,maze.StartMaps.Length);Check.Equal(branched?31:0,maze.WarpConditions.Length);
                Check.True(maze.EventPositions.Count>0&&maze.EventPositions.All(row=>row.Value.Length>0));
                Check.True(maze.Dungeon.Rooms.Any(room=>room.MapId==maze.ClearMapId&&room.X==maze.Dungeon.BossX&&room.Y==maze.Dungeon.BossY));
                Check.Equal(64,maze.SourceHash.Length);Check.Equal(maze.SourceHash,maze.Dungeon.ResourceHash);
                Check.Equal(branched?5:0,maze.Rules.BreakInRatesRaw.Length);
            }
        }
        return Task.CompletedTask;
    }
    private static Task Malformed()
    {
        using var resources=Resources();
        var dungeons=resources.ReadIndex("dungeon",1048576);var maps=resources.ReadIndex("map",1048576);
        string rules=resources.ReadText(LocalBlackPurgatoryCatalog.RulesPath,1048576);
        var texts=new uint[]{100000521,100000526,100000527,100002663}.ToDictionary(id=>id,id=>resources.ReadText(dungeons.Entries[id],1048576));
        string Map(uint id)=>resources.ReadText(maps.Entries[id],1048576);
        Check.Throws<InvalidDataException>(()=>LocalBlackPurgatoryCatalog.Parse(rules,texts,id=>
            id==100001852?System.Text.RegularExpressions.Regex.Replace(Map(id),@"(?is)\[event monster position\].*?\[/event monster position\]","[event monster position]\n1 2\n[/event monster position]"):Map(id),_=>true,_=>true));
        var broken=new Dictionary<uint,string>(texts){[100000521]=texts[100000521].Replace("[dest grid pos]\n1 0","[dest grid pos]\n99 99",StringComparison.Ordinal)};
        Check.Throws<InvalidDataException>(()=>LocalBlackPurgatoryCatalog.Parse(rules,broken,Map,_=>true,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalBlackPurgatoryCatalog.Parse(rules.Replace("0 4 2 1 5 1 6 1","0 3 2 1 5 1 6 1",StringComparison.Ordinal),texts,Map,_=>true,_=>true));
        return Task.CompletedTask;
    }
    private static Task Layouts()
    {
        using var resources=Resources();var catalog=new LocalBlackPurgatoryCatalog(resources);catalog.Prepare();
        Guid challenge=new("12345678-1234-1234-1234-123456789abc");
        foreach(var mode in catalog.Modes)
        {
            var layout=LocalBlackPurgatoryLayoutRules.Create(mode,challenge);var repeated=LocalBlackPurgatoryLayoutRules.Create(mode,challenge);
            Check.Equal(layout.PolicyHash,repeated.PolicyHash);Check.Equal(layout.Dungeon.ResourceHash,repeated.Dungeon.ResourceHash);
            Check.True(layout.Events.Length>0||layout.Maze.Rules.FixedApcMapIds.All(map=>layout.Dungeon.Rooms.Single(room=>room.MapId==map)
                .Monsters.Any(monster=>monster.Code==mode.Rules.RescueTriggerMonsterId)));
            Check.Equal((byte)1,mode.Rules.EntryQuota!.DailyLimit);Check.Equal((byte)2,mode.Rules.EntryQuota.WeeklyLimit);
            foreach(var spawn in layout.Events)
            {
                var room=layout.Dungeon.Rooms.Single(room=>room.MapId==spawn.MapId);
                Check.True(room.Monsters.Any(monster=>monster.Code==spawn.MonsterId&&monster.NativeSpawnIndex==spawn.NativeSpawnIndex));
                Check.True(spawn.NativeSpawnIndex>=10000&&spawn.NativeSpawnIndex-10000<layout.Maze.EventPositions[spawn.MapId].Length);
            }
            Check.True(mode.Mazes.All(maze=>maze.Dungeon.Rooms.SelectMany(room=>room.Monsters).All(monster=>monster.NativeSpawnIndex is null)));
        }
        return Task.CompletedTask;
    }
    private static Task LayoutRewards()
    {
        using var resources=Resources();var catalog=new LocalBlackPurgatoryCatalog(resources);catalog.Prepare();
        var rewards=new LocalBlackExileRewardCatalog(resources,new LocalPvfItemTemplates(resources),new LocalCommerceCatalog(resources));
        rewards.Prepare(catalog.Modes.SelectMany(mode=>mode.Mazes).Select(maze=>maze.Dungeon));
        var now=new DateTimeOffset(2026,11,13,12,0,0,TimeSpan.FromHours(8));
        foreach(var mode in catalog.Modes)
        {
            Guid challenge=Guid.NewGuid();var layout=LocalBlackPurgatoryLayoutRules.Create(mode,challenge);
            Check.Throws<InvalidDataException>(()=>rewards.Plan(layout.Dungeon,0,_=>0,now));
            var source=mode.Mazes.Single(maze=>maze.Dungeon.MazeIndex==layout.Dungeon.MazeIndex).Dungeon;
            var plan=rewards.Plan(source,0,_=>0,now);LocalBlackExileRewardRules.Validate(plan);
            var character=new LocalCharacter(1,0,"ActualSourceClaim",0,100,0,1,
                new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100)),1,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}}};
            var account=new LocalAccountSnapshot("actual-black-source",Guid.NewGuid(),1,LocalEntryPhase.Selected,[character],character);
            var run=new LocalDungeonState(account.OwnerGuid,1,1,LocalDungeonPhase.Ready,-73,[mode.DungeonId],layout.Dungeon)
                {RunId=challenge,DungeonCleared=true,Room=layout.Dungeon.Rooms.Single(room=>room.MapId==layout.Maze.ClearMapId)};
            var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,1,[]);
            var claim=LocalBlackExileRewardRules.PlanClaim(account,before,challenge,run,plan,now,
                System.Text.Json.JsonSerializer.Serialize(new {run.RunId,SceneHash=layout.PolicyHash,SourceHash=mode.SourceHash}));
            var input=System.Text.Json.JsonSerializer.Deserialize<LocalBlackExileRewardClaimInput>(claim.Receipt.Input)!;
            Check.Equal(layout.PolicyHash,input.SceneHash);Check.Equal(mode.DungeonId,input.Reward.DungeonId);
            Check.Equal(rewards.Get(mode.DungeonId)!.ResourceHash,input.Reward.ResourceHash);Check.Equal(1,claim.Ordinal);
        }
        return Task.CompletedTask;
    }
    private static Task LayoutMaterials()
    {
        using var resources=Resources();var black=new LocalBlackPurgatoryCatalog(resources);black.Prepare();
        var exile=new LocalExileCatalog(resources);exile.Prepare();
        var materials=new LocalAwakeningMaterialDropCatalog(resources,new LocalPvfItemTemplates(resources));
        materials.Prepare(exile.Modes.SelectMany(mode=>mode.Dungeons).Select(row=>row.Dungeon),blackPurgatory:black.Modes);
        Guid challenge=new("12345678-1234-1234-1234-123456789abc"),party=Guid.NewGuid(),owner=Guid.NewGuid();
        uint seed=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(System.Security.Cryptography.SHA256.HashData(challenge.ToByteArray()));
        foreach(var mode in black.Modes)
        {
            var layout=LocalBlackPurgatoryLayoutRules.Create(mode,challenge);var definition=layout.Dungeon;
            var room=definition.Rooms.First(row=>!row.Monsters.IsEmpty);var members=mode.Mode==0
                ?System.Collections.Immutable.ImmutableArray.Create<ushort>(1,2,3,4):[1];
            var source=new LocalBlackPurgatoryRunIdentity(challenge,challenge,party,mode.Mode,mode.DungeonId,
                definition.MazeIndex,layout.PolicyHash,mode.SourceHash,seed,402,definition.Start.X,definition.Start.Y,definition.Start.MapId,members);
            var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,-73,[mode.DungeonId],definition,seed)
                {RunId=challenge,Room=room,ActorFirst=402,RequestedDungeon=mode.DungeonId,SharedPartyGeneration=party,
                 PartyMemberCount=checked((byte)members.Length),BlackPurgatoryEntry=source};
            ushort actor=LocalDungeonNavigation.ActorBase(run);var monster=room.Monsters[0];
            var rolled=materials.Roll(run,actor,monster);LocalAwakeningMaterialDropRules.ValidateSelection(rolled);
            Check.True(rolled.SequenceEqual(materials.Roll(run,actor,monster)),"The same authenticated death keeps its material draw");
            foreach(var forged in new[]{run with {BlackPurgatoryEntry=null},run with {BlackPurgatoryEntry=source with {ChallengeId=Guid.NewGuid()}},
                run with {BlackPurgatoryEntry=source with {ModeHash=new('0',64)}},run with {SharedPartyGeneration=Guid.NewGuid()},
                run with {Definition=definition with {BasisLevel=1}},
                run with {Room=room with {Monsters=room.Monsters.SetItem(0,monster with {Level=1})}}})
                Check.Throws<InvalidDataException>(()=>materials.Roll(forged,actor,forged.Room!.Monsters[0]));
        }
        foreach(var definition in exile.Modes.SelectMany(mode=>mode.Dungeons).Select(row=>row.Dungeon))
        {
            var room=definition.Rooms.First(row=>!row.Monsters.IsEmpty);
            var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,-72,[definition.Id],definition,1){RunId=challenge,Room=room};
            LocalAwakeningMaterialDropRules.ValidateSelection(materials.Roll(run,LocalDungeonNavigation.ActorBase(run),room.Monsters[0]));
        }
        return Task.CompletedTask;
    }
}
