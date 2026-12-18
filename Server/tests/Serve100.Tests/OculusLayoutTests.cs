using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusLayoutTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus published layout materializes all seven encounters and three distinct stair rooms without interpreting raw plan columns",Materialization);
        yield return("Oculus event actor uses the independently recovered N29 source branch and rejects invalid or mixed APC source indices",EventWire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus missing event spawn resources reject before fatigue quota or layout publication",MissingSources);
        yield return("Oculus guide four-floor layout applies all named bonuses retains rescue over retreat and claims one weekly card before returning",()=>OwnerFlow(2));
        yield return("Oculus single four-floor layout applies all named bonuses retains rescue over retreat and claims one weekly card before returning",()=>OwnerFlow(6));
        yield return("Oculus authorized GM guide four-floor kill keeps the native clock bonuses terminal settlement and return under the same owner",()=>OwnerFlow(2,true));
        yield return("Oculus authorized GM single four-floor kill keeps the native clock bonuses terminal settlement and return under the same owner",()=>OwnerFlow(6,true));
    }

    internal static void Enable(OculusPartyTests.Catalog catalog)
        =>catalog.Modes=catalog.Modes.Select(mode=>mode.Mode is 2 or 6?Expand(mode):mode).ToImmutableArray();

    internal static LocalOculusModeDefinition Expand(LocalOculusModeDefinition mode)
    {
        var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        for(byte y=0;y<6;y++)for(byte x=0;x<10;x++)
        {
            byte floor=new LocalOculusGridPosition(x,y).Floor;
            if(floor==3&&!(y==4&&x is 8 or 9))continue;
            uint map=(uint)(100+x+10*y);
            rooms.Add(new(x,y,map,x==8&&y==4?[new(50,100,3)]:[new(1,100,0)]));
        }
        ImmutableArray<LocalOculusGridPosition> starts=[new(4,0),new(9,0),new(4,3),new(9,4)];
        var start=rooms.Single(room=>room.X==4&&room.Y==0) with {Monsters=[]};
        int at=Enumerable.Range(0,rooms.Count).Single(index=>rooms[index].X==4&&rooms[index].Y==0);rooms[at]=start;
        var definition=mode.Dungeon with {Start=start,Rooms=rooms.ToImmutable(),BossX=8,BossY=4,RoomFatigueCost=0,
            EntryFatigueCost=30,DisableExperience=true,DisableDrops=true,DisableClearReward=true};
        return mode with {UsesPublishedLayout=true,Dungeon=definition,StartMaps=starts,ClearMapId=148,
            EventSpawnMaps=definition.Rooms.Select(room=>room.MapId).ToImmutableHashSet(),
            WarpConditions=definition.Rooms.Where(room=>new LocalOculusGridPosition(room.X,room.Y).Floor<3)
                .Select(room=>new LocalOculusWarpCondition(new(room.X,room.Y),starts[new LocalOculusGridPosition(room.X,room.Y).Floor+1])).ToImmutableArray(),
            Rules=mode.Rules with {GrimSeekers=[new(51,2514),new(52,2715)],Imposters=[new(60,3318),new(61,3519)],
                Kaiju=[new(70,3720),new(71,3921)],SoryunMonsterIds=[53,54,55],MoveObjects=[new(90,0),new(91,0),new(92,1)],
                KillTimeoverBonuses=[new(51,20),new(52,20)],KillCoinLimitBonuses=[new(71,4)]}};
    }

    private static Task Materialization()
    {
        var catalog=new OculusPartyTests.Catalog();Enable(catalog);
        catalog.Modes=catalog.Modes.Select(mode=>mode with {Dungeon=mode.Dungeon with
            {Rooms=mode.Dungeon.Rooms.Select(room=>room with {Monsters=room.Monsters.Select(monster=>monster with {Level=135}).ToImmutableArray()}).ToImmutableArray()}}).ToImmutableArray();
        foreach(ushort id in new ushort[]{2,6})
        {
            var mode=catalog.Get(id)!;string original=System.Text.Json.JsonSerializer.Serialize(mode);
            var layouts=Enumerable.Range(1,12).Select(index=>LocalOculusLayoutRules.Create(mode,new Guid(index,0,0,new byte[8]))).ToArray();
            Check.True(layouts.Select(layout=>string.Join(';',layout.Cells.Select(cell=>cell.Position))).Distinct().Count()>1);
            foreach(var layout in layouts)
            {
                Check.Equal(10,layout.Cells.Length);Check.Equal(10,layout.Cells.Select(cell=>cell.Position).Distinct().Count());
                Check.Equal(7,layout.Cells.Count(cell=>cell.Monster!=0));
                Check.True(layout.Cells.Where(cell=>cell.Kind==LocalOculusCellKind.GrimSeeker).Select(cell=>cell.Position.Floor).Order().SequenceEqual(new byte[]{0,1}));
                foreach(var kind in new[]{LocalOculusCellKind.Imposter,LocalOculusCellKind.Kaiju})
                {var family=layout.Cells.Where(cell=>cell.Kind==kind).ToArray();Check.Equal(2,family.Length);Check.Equal(2,family.Select(cell=>cell.Position.Floor).Distinct().Count());}
                Check.Equal((byte)2,layout.Cells.Single(cell=>cell.Kind==LocalOculusCellKind.Soryun).Position.Floor);
                Check.True(layout.Cells.Where(cell=>cell.Kind==LocalOculusCellKind.Stairs).Select(cell=>cell.Position.Floor).Order().SequenceEqual(new byte[]{0,1,2}));
                foreach(var cell in layout.Cells)
                {
                    Check.True(!mode.StartMaps.Contains(cell.Position));
                    if(cell.Monster==0)continue;
                    var actor=layout.Dungeon.Rooms.Single(room=>room.X==cell.Position.X&&room.Y==cell.Position.Y).Monsters.Single();
                    var source=mode.Dungeon.Rooms.Single(room=>room.X==cell.Position.X&&room.Y==cell.Position.Y);
                    Check.Equal(cell.Monster,actor.Code);Check.True(actor.NativeSpawnIndex is null&&actor.AiScriptIndex is null);
                    Check.Equal(source.Monsters[0].Level,actor.Level);
                    byte[] spawn=LocalDungeonPackets.Start(new(layout.Dungeon.Id,0,8,4,cell.Position.X,cell.Position.Y,source.MapId,7,
                        [new(actor.Code,actor.Level,actor.Type){AiScriptIndex=actor.AiScriptIndex,NativeSpawnIndex=actor.NativeSpawnIndex}]));
                    Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(spawn.AsSpan(21)));
                    Check.Equal(cell.Monster,BinaryPrimitives.ReadUInt32LittleEndian(spawn.AsSpan(27)));
                }
                var party=new LocalOculusState(Guid.NewGuid(),1,1,1,layout.RunId,1,id,LocalOculusPhase.Starting,0,[],0,mode.SourceHash){Layout=layout};
                Check.True(ReferenceEquals(layout.Dungeon,LocalOculusLayoutRules.Resolve(catalog,party)!.Dungeon));
                Check.Throws<InvalidDataException>(()=>LocalOculusLayoutRules.Resolve(catalog,party with {PartyId=Guid.NewGuid()}));
                Check.Throws<InvalidDataException>(()=>LocalOculusLayoutRules.Resolve(catalog,party with {Layout=layout with {Dungeon=layout.Dungeon with {ResourceHash=new('F',64)}}}));
            }
            Check.Equal(original,System.Text.Json.JsonSerializer.Serialize(mode));
            Check.Throws<InvalidDataException>(()=>LocalOculusLayoutRules.Create(mode with {EventSpawnMaps=ImmutableHashSet<uint>.Empty},Guid.NewGuid()));
            Check.Throws<InvalidDataException>(()=>LocalOculusLayoutRules.Create(mode with {Dungeon=mode.Dungeon with
                {Rooms=mode.Dungeon.Rooms.Select(room=>new LocalOculusGridPosition(room.X,room.Y).Floor<3
                    ?room with {Monsters=[]}:room).ToImmutableArray()}},Guid.NewGuid()));
        }
        return Task.CompletedTask;
    }

    private static Task EventWire()
    {
        var run=new LocalDungeonWireRun(400000389,0,8,4,0,0,101,7,[new(53,100,3){NativeSpawnIndex=10000}]);
        byte[] body=LocalDungeonPackets.Start(run);
        Check.Bytes(Convert.FromHexString("000010270000920135000000640300006400000000"),body.AsSpan(19,21).ToArray());
        foreach(uint source in new uint[]{0,9999,20000,uint.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(run with {Monsters=[new(53,100,3){NativeSpawnIndex=source}]}));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(run with {Monsters=[new(53,100,3){NativeSpawnIndex=10000,AiScriptIndex=0}]}));
        return Task.CompletedTask;
    }

    private static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private static LocalAssetsSnapshot Assets(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
    private static async Task Load(OculusPartyTests.Fixture f)
        =>Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!).Result);
    private static async Task Clear(OculusPartyTests.Fixture f,bool gm=false)
    {
        var run=Run(f);ushort first=LocalDungeonNavigation.ActorBase(run);
        if(gm)
        {
            var plan=(LocalGmOutcome)(await f.Owner.SubmitAsync(new LocalGmKillPlanCommand(),f.Token)).Outcome!;
            Check.Equal(LocalGmStatus.KillPlanned,plan.Result);
            foreach(ushort actor in plan.KillActors)
            {
                var killed=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalGmKillActorCommand(plan.KillRunId,actor),f.Token)).Outcome!;
                Check.Equal(LocalDungeonCombatStatus.Accepted,killed.Result);
                CheckDeathRooms(killed,f.Party);
            }
            return;
        }
        for(int index=0;index<run.Room!.Monsters.Length;index++)
        {
            ushort actor=checked((ushort)(first+index));if(Run(f).DeadActors.Contains(actor))continue;
            if(f.MaterialDrops is {} materials)
            {
                var source=Run(f);var monster=source.Room!.Monsters[index];
                Check.Throws<InvalidDataException>(()=>materials.Roll(source,actor,monster));
                Check.Throws<InvalidDataException>(()=>materials.RollOculus(f.Account,Assets(f),f.Party with {PartyId=Guid.NewGuid()},source,actor,monster));
                Check.Throws<InvalidDataException>(()=>materials.RollOculus(f.Account,Assets(f),f.Party,source with
                    {Definition=source.Definition! with {ResourceHash=new('F',64)}},actor,monster));
                Check.Throws<InvalidDataException>(()=>materials.RollOculus(f.Account,Assets(f),f.Party,source,actor,monster with {Code=uint.MaxValue}));
                Check.True(materials.RollOculus(f.Account,Assets(f),f.Party,source,actor,monster)
                    .SequenceEqual(materials.RollOculus(f.Account,Assets(f),f.Party,source,actor,monster)));
            }
            bool floorBoss=run.Room.Monsters[index].Type==3 &&
                (run.Room.X!=run.Definition!.BossX || run.Room.Y!=run.Definition.BossY);
            var confirmation=LocalDungeonSettlementTests.Confirmation(actor,f.Account.Selected!.Id);
            if(floorBoss)
            {
                var early=await f.Owner.SubmitAsync(confirmation,f.Token);
                Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)early.Outcome!).Result);
            }
            byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);body[30]=1;
            var result=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray()),f.Token)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,result.Result);
            if(floorBoss)
            {
                var afterDeath=Assets(f);
                var effect=await f.Owner.SubmitAsync(confirmation,f.Token);
                var confirmed=(LocalDungeonSettlementOutcome)effect.Outcome!;
                Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,confirmed.Result);
                Check.Equal(actor,confirmed.ConfirmationActor);
                Check.True(!confirmed.Apply && !Run(f).DungeonCleared);
                var refreshed=Assets(f);
                Check.True(LocalItemRules.SameAssets(afterDeath,refreshed));
                Check.Equal(afterDeath.Revision,refreshed.Revision);
                Check.Equal(afterDeath.AccountRevision,refreshed.AccountRevision);
            }
            if(f.MaterialDrops is not null)
            {
                var receipt=LocalDungeonCombatRules.ReadCommittedDeath(result.Account,result.Assets!,result.Run,
                    result.Run.Room!,actor);
                Check.Equal(f.MaterialDrops.Hash,receipt.MaterialPolicy!.MaterialHash);
            }
            CheckDeathRooms(result,f.Party);
            if(LocalOculusModule.NamedDeathRooms(result,f.Party) is {} snapshot)
            {
                var before=Assets(f);
                var replay=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray()),f.Token)).Outcome!;
                Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);
                Check.Bytes(snapshot,LocalOculusModule.NamedDeathRooms(replay,f.Party)!);
                Check.Equal(before,Assets(f));
            }
        }
    }
    private static void CheckDeathRooms(LocalDungeonCombatOutcome outcome,LocalOculusState currentParty)
    {
        var run=outcome.Run;var room=run.Room!;var party=outcome.Oculus??currentParty;
        var cell=party.Layout!.Cells.SingleOrDefault(value=>value.Position.X==room.X&&value.Position.Y==room.Y&&value.Monster!=0);
        byte[]? body=LocalOculusModule.NamedDeathRooms(outcome,currentParty);
        if(cell is null||party.Phase!=LocalOculusPhase.Running){Check.True(body is null);return;}
        Check.True(body is not null);Check.Equal(360,body!.Length);
        int offset=6*(10*cell.Position.Y+cell.Position.X);
        Check.Equal(cell.Monster==party.Layout.RescueMonster?(byte)3:(byte)0,body[offset]);
        Check.Equal(cell.Monster,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+1)));
        Check.Equal((byte)1,body[offset+5]);
        foreach(var stair in party.Layout.Cells.Where(value=>value.Kind==LocalOculusCellKind.Stairs))
            Check.Equal((byte)5,body[6*(10*stair.Position.Y+stair.Position.X)]);
        Check.True(LocalOculusModule.NamedDeathRooms(outcome with {Result=LocalDungeonCombatStatus.Rejected},currentParty) is null);
        Check.True(LocalOculusModule.NamedDeathRooms(outcome with {Actor=0},currentParty) is null);
        Check.True(LocalOculusModule.NamedDeathRooms(outcome with {PassiveObjectCode=80456},currentParty) is null);
    }
    private static async Task<LocalDungeonOutcome> Move(OculusPartyTests.Fixture f,LocalOculusGridPosition to)
        =>(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonMoveCommand(to.X,to.Y),f.Token)).Outcome!;
    private static async Task MissingSources()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
        Enable(f.Catalog);f.Catalog.Modes=f.Catalog.Modes.Select(mode=>mode.Mode==2?mode with {EventSpawnMaps=ImmutableHashSet<uint>.Empty}:mode).ToImmutableArray();
        var owner=await f.EnterOwner();
        await owner.SubmitAsync(new LocalOculusCreateCommand(2,8,[65],7,true),f.Token);
        await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token);
        await owner.SubmitAsync(new LocalDungeonSelectCommand(400000389),f.Token);
        var outcome=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(400000389,true,0){Difficulty=4},f.Token)).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,outcome.Result);Check.True(!outcome.Apply&&f.Party.Layout is null);
        Check.Equal((ushort)60,f.Account.Selected!.Gameplay.Progression.Fatigue);
        var assets=await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token);
        Check.Equal((byte)0,LocalOculusEntryRules.Read(assets,f.Clock).DailyUsed);
        Check.True(owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
    }
    private static async Task Walk(OculusPartyTests.Fixture f,LocalOculusGridPosition to,LocalOculusGridPosition? avoid=null,bool gm=false)
    {
        var initial=new LocalOculusGridPosition(Run(f).Room!.X,Run(f).Room!.Y);
        var pending=new Queue<LocalOculusGridPosition>();pending.Enqueue(initial);
        var prior=new Dictionary<LocalOculusGridPosition,LocalOculusGridPosition?>{{initial,null}};
        while(pending.TryDequeue(out var at))
        {
            foreach(var room in Run(f).Definition!.Rooms)
            {
                var next=new LocalOculusGridPosition(room.X,room.Y);
                if(next.Floor!=initial.Floor||next==avoid||Math.Abs(next.X-at.X)+Math.Abs(next.Y-at.Y)!=1||prior.ContainsKey(next))continue;
                prior[next]=at;pending.Enqueue(next);
            }
        }
        Check.True(prior.ContainsKey(to));var route=new Stack<LocalOculusGridPosition>();
        for(var at=to;at!=initial;at=prior[at]!.Value)route.Push(at);
        while(route.TryPop(out var next)){await Clear(f,gm);Check.Equal(LocalDungeonStatus.RoomStarted,(await Move(f,next)).Result);await Load(f);}
    }

    private static async Task OwnerFlow(ushort modeId,bool gm=false)
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,mySql:true);
        if(gm)f.WrapGameplay=inner=>new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),_=>null,new LocalGmPolicy(["local"]),inner);
        Enable(f.Catalog);
        if(!gm)
        {
            f.Catalog.Modes=f.Catalog.Modes.Select(mode=>mode with {Dungeon=mode.Dungeon with {DisableDrops=false}}).ToImmutableArray();
            LocalItemTemplate Seal(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64));
            f.MaterialDrops=LocalAwakeningMaterialDropCatalog.Parse(AwakeningMaterialResourceTests.Source(),
                "[independent drop]\n[/independent drop]",new[]{Seal(3051),Seal(3052)},f.Catalog.Modes.Select(mode=>mode.Dungeon),f.Catalog.Modes);
        }
        OculusSettlementTests.BindSoloRewards(f);var owner=await f.EnterOwner();
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(modeId,8,[65],7,true),f.Token)).Outcome!).Result);
        await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token);
        uint dungeon=f.Catalog.Get(modeId)!.Dungeon.Id;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        await Load(f);var layout=f.Party.Layout??throw new InvalidDataException("Published layout was not committed");
        var admission=LocalOculusEntryRules.ValidateRun(Assets(f),f.Account,f.Party,LocalOculusLayoutRules.Resolve(f.Catalog,f.Party)!,Run(f));
        Check.Equal((ushort)30,admission.FatigueCost);Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
        // A valid resource edge from an ordinary source is not a staircase.
        Check.Equal(LocalDungeonStatus.Rejected,(await Move(f,new(9,0))).Result);
        var soryun=layout.Cells.Single(cell=>cell.Kind==LocalOculusCellKind.Soryun);
        for(byte floor=0;floor<3;floor++)
        {
            foreach(var cell in layout.Cells.Where(cell=>cell.Position.Floor==floor&&cell.Monster!=0&&cell.Kind!=LocalOculusCellKind.Soryun))
            {
                await Walk(f,cell.Position,floor==2?soryun.Position:null,gm);await Clear(f,gm);
                if(cell.Monster==layout.RescueMonster)
                {
                    var room=LocalOculusCommerceRules.RequireRoom(f.Account,Assets(f),owner.Snapshot.Get<LocalChannelState>(),f.Party,Run(f),
                        owner.Snapshot.Get<LocalTownRecovery>(),f.Catalog,TimeProvider.System.GetTimestamp(),TimeProvider.System.TimestampFrequency);
                    Check.Equal(cell.Position,new LocalOculusGridPosition(room.X,room.Y));
                }
            }
            var stair=layout.Cells.Single(cell=>cell.Kind==LocalOculusCellKind.Stairs&&cell.Position.Floor==floor);
            await Walk(f,stair.Position,floor==2?soryun.Position:null,gm);await Clear(f,gm);
            var destination=f.Catalog.Get(modeId)!.StartMaps[floor+1];
            if(floor==2)
            {
                Check.Equal(LocalDungeonStatus.Rejected,(await Move(f,destination)).Result);
                await Walk(f,soryun.Position,gm:gm);await Clear(f,gm);
                Check.True(LocalOculusLayoutRules.Status(f.Party,Run(f)).Single(status=>status.Cell.Kind==LocalOculusCellKind.Soryun).Defeated);
                Check.Equal(LocalOculusStatus.Retreated,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalDungeonSettlementExitCommand(1,2,[1,2,1]),f.Token)).Outcome!).Result);
                await owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token);
                await owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token);
                Check.Equal(LocalDungeonStatus.EntryResumed,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!).Result);
                await Load(f);Check.True(ReferenceEquals(layout,f.Party.Layout));
                Check.True(Run(f).Definition!.Rooms.Single(room=>room.X==soryun.Position.X&&room.Y==soryun.Position.Y).Monsters.IsEmpty);
                await Walk(f,stair.Position,gm:gm);await Clear(f,gm);
            }
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Move(f,destination)).Result);await Load(f);
            Check.Equal((byte)(floor+1),new LocalOculusGridPosition(Run(f).Room!.X,Run(f).Room!.Y).Floor);
        }
        Check.Equal(2,f.Party.Ritual!.Reductions.Length);
        Check.True(f.Party.Ritual.Reductions.Select(row=>row.Monster).Order().SequenceEqual(new uint[]{51,52}));
        var prepared=LocalOculusLayoutRules.Resolve(f.Catalog,f.Party)!;
        var coins=LocalOculusCoinRules.Read(f.Account,Assets(f),f.Party,prepared,Run(f));
        Check.Equal((byte)(prepared.SourceCoinLimit+4),coins.Total);Check.Equal((byte)0,coins.Used);
        Check.Equal(coins,f.Party.Coins);
        // A retained rescue on an earlier floor remains qualified at the B4 start.
        _=LocalOculusCommerceRules.RequireRoom(f.Account,Assets(f),owner.Snapshot.Get<LocalChannelState>(),f.Party,Run(f),
            owner.Snapshot.Get<LocalTownRecovery>(),f.Catalog,TimeProvider.System.GetTimestamp(),TimeProvider.System.TimestampFrequency);
        await Walk(f,new(8,4),gm:gm);await Clear(f,gm);Check.True(Run(f).DungeonCleared);
        var cold=await f.ColdMySqlStoreAsync();
        var savedAccount=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var saved=await cold.ReadAssetsAsync(savedAccount,f.Token);
        Check.Equal((ushort)30,savedAccount.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal((byte)1,LocalOculusEntryRules.Read(saved,f.Clock).DailyUsed);
        Check.Equal(1,saved.Receipts.Keys.Count(key=>key.StartsWith("oculus-entry:run:",StringComparison.Ordinal)));
        Check.Equal(admission.RunId,f.Party.PartyId);
        byte[] snapshot=LocalOculusModule.Rooms(f.Party,Run(f));Check.Equal(360,snapshot.Length);
        int offset=(soryun.Position.Y*10+soryun.Position.X)*6;
        Check.Equal((byte)1,snapshot[offset+5]);Check.Equal(soryun.Monster,BinaryPrimitives.ReadUInt32LittleEndian(snapshot.AsSpan(offset+1)));
        Check.Equal(7,LocalOculusLayoutRules.Status(f.Party,Run(f)).Count(status=>status.Defeated));
        await OculusSettlementTests.ClaimAndReturnFromLayout(f);
    }
}
