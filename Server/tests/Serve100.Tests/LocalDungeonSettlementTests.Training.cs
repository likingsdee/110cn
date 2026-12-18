using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task TrainingRoomLoad()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalDungeonCatalog(resources);
        var definition=catalog.Get(102,5000,100)??throw new InvalidDataException("Training room unavailable at gate 102");
        var room=definition.Start;
        Check.Equal(36250U,room.MapId);
        Check.Equal((definition.BossX,definition.BossY),(room.X,room.Y));
        Check.True(room.Monsters.All(monster=>!monster.BlocksRoom));

        var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("training-load",room,owner:owner.Id,dungeonId:definition.Id);
        f.Run=f.Run with {Gate=102,Definition=definition,Phase=LocalDungeonPhase.Loading,InitializedRooms=[]};
        bootstrap.Fixture=f;
        var dungeon=new LocalDungeonExecutor(f.Store,new ExitTowns(),catalog,new FoundationExecutor(),f.Store,f.Quests,clientDelegatedCombat:true);
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,dungeon));
        await owner.SubmitAsync(new SyntheticBootstrapCommand());
        using var entry=new LocalEntryModule(f.Store,[],()=>0);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(
            LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests)
            .Where(row=>row.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:37 or 42})
            .ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>{
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);

        for(ushort seq=1;seq<=2;seq++)
        {
            frames.Clear();
            var outcome=await routes[37].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,37,seq,false,new byte[8],[]),context,default);
            Check.Equal(seq==1?"LocalDungeonLoaded":"LocalDungeonLoadReplay",outcome.Outcome);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(LocalDungeonPhase.Ready,run.Phase);
            Check.True(!run.DungeonCleared&&run.ClearedRooms.IsEmpty,"Training load recorded an empty-room clear");
            Check.True(run.InitializedRooms.Contains((room.X,room.Y)));
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()?.Current(f.Account,run)!=true);
            Check.True(frames.Any(p=>p.Class==1&&p.Opcode==37&&p.Sequence==seq));
            Check.True(!frames.Any(p=>p.Class==0&&p.Opcode is 115 or 31),"Training load sent boss confirmation or settlement");
        }
        var account=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
        var assets=await f.Store.ReadAssetsAsync(account,default);
        Check.Equal(f.Account.Selected!.Revision,account.Selected!.Revision);
        Check.Equal(f.Account.Selected.Gameplay.Progression,account.Selected.Gameplay.Progression);
        Check.Equal(f.Assets.Revision,assets.Revision);
        Check.Equal(f.Assets.Receipts.Count,assets.Receipts.Count);

        frames.Clear();
        var returned=await routes[42].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,42,3,false,[],[]),context,default);
        Check.Equal("LocalRevivalReturned",returned.Outcome);
        Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(frames.Where(p=>p.Class==0).Select(p=>p.Opcode).SequenceEqual(new ushort[]{23,24}));
    }
}
