using System.Text.Json;
using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSelectionReturnTests
{
    private sealed class ResumeRooms:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)
        {
            var first=new LocalDungeonRoom(0,0,100,[]);var next=new LocalDungeonRoom(1,0,101,[]);
            return gate==2&&id==3?new(3,1,0,1,0,first){Rooms=[first,next],ResourceHash=new('A',64)}:null;
        }
    }
    private static Task ResumeBounds()
    {
        var rooms=Enumerable.Range(0,256).Select(index=>new LocalDungeonRoom((byte)(index%16),(byte)(index/16),
            checked((uint)(100+index)),Enumerable.Range(0,200).Select(n=>new LocalDungeonMonster((uint)(1000+n),1,0)).ToImmutableArray())).ToImmutableArray();
        var definition=new LocalDungeonDefinition(3,1,0,15,15,rooms[0]){Rooms=rooms,ResourceHash=new('A',64)};
        var actor=TownRouteCatalogTests.Character(1,[]) with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=LocalGameplayProfile.Empty.Progression with {Hp=40,Fatigue=100}}};
        var run=new LocalDungeonState(Guid.NewGuid(),1,actor.Id,LocalDungeonPhase.Ready,2,[3],definition,123)
            {RunId=Guid.NewGuid(),Room=rooms[1]};
        var savedActor=LocalDungeonCheckpoint.Capture(actor,run);var saved=savedActor.Gameplay.DungeonCheckpoint
            ??throw new InvalidDataException("ordinary large resource graph did not produce a checkpoint");
        Check.True(JsonSerializer.Serialize(saved).Length<8192,"prepared resource size must not inflate mutable checkpoints");
        using(var json=JsonDocument.Parse(saved.RunJson))
        {Check.Equal(JsonValueKind.Null,json.RootElement.GetProperty("Definition").ValueKind);Check.Equal(JsonValueKind.Null,json.RootElement.GetProperty("Room").ValueKind);}
        var large=run with {Permissions=Enumerable.Range(1,300_000).Select(n=>(uint)n).ToImmutableArray()};
        var disabled=LocalDungeonCheckpoint.Capture(savedActor,large);
        Check.True(disabled.Gameplay.DungeonCheckpoint is null,"capacity overflow must clear the older recovery point");
        Check.Equal(savedActor.Gameplay.Progression,disabled.Gameplay.Progression);
        Check.True(!LocalDungeonCheckpoint.Supports(run with {DeadPassiveObjects=ImmutableHashSet.Create(((byte)0,(byte)0,70000U))}));
        return Task.CompletedTask;
    }
    private sealed class ResumeLifecycle(SqliteStateStore store):IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return;
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalSelectCommand(0),
                new LocalTownSyncCommand(),new LocalTownSyncCommand()})await context.Session.SubmitAsync(command,token);
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {if(transport==TransportKind.Game)await store.ReleaseOwnerAsync(session.Id,default);}
    }
    private static async Task ResumeTcp()
    {
        string path=Path.Combine(Program.Work,"ordinary-resume-tcp-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var catalog=new ResumeRooms();
        await using var seed=new GameSession(8,new Executor(store,resume:true,catalog:catalog));await Initialize(seed);
        await seed.SubmitAsync(new LocalDungeonSelectCommand(0));await seed.SubmitAsync(new LocalDungeonEnterCommand(3,true,0));
        var original=seed.Snapshot.Get<LocalDungeonState>()!;
        var fatigue=seed.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue;
        await store.ReleaseOwnerAsync(seed.Id,default);
        var sink=new MemorySink();using var entry=new LocalEntryModule(store,[1],()=>0);GameSession? owner=null;
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(
            LocalRevivalModule.Routes(LocalAssetsModule.Routes(entry.Routes()),Quests),false),sink,NullLogger.Instance,
            ()=>owner=new GameSession(8,new Executor(store,resume:true,catalog:catalog)),new ResumeLifecycle(store));
        await server.StartAsync();
        for(int attempt=0;attempt<2;attempt++)
        {
            using(var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
                await LocalEntryTests.Send(socket,120,[],1);
                for(int n=0;n<128;n++){var packet=await LocalEntryTests.Read(socket);if(packet.Class==1&&packet.Opcode==120)break;if(n==127)throw new InvalidDataException("TCP bootstrap did not finish");}
                var actor=owner!.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;var position=new byte[7];
                BinaryPrimitives.WriteUInt16LittleEndian(position,actor.X);BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(2),actor.Y);position[4]=5;
                BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(5),actor.WireTail);
                await LocalEntryTests.Send(socket,35,position,2);bool preparation=false,info=false,room=false;
                for(int n=0;n<128;n++)
                {
                    var packet=await LocalEntryTests.Read(socket);
                    if(packet.Class==0&&packet.Opcode==27)preparation=true;
                    if(packet.Class==0&&packet.Opcode==28)info=true;
                    if(packet.Class==0&&packet.Opcode==29){room=true;break;}
                }
                Check.True(preparation&&info&&room,"C35 must activate the native loader before replaying the recovered dungeon");
                var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(original.RunId,run.RunId);Check.Equal(original.FactOwner,run.FactOwner);
                Check.Equal(fatigue,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
                await LocalEntryTests.Send(socket,37,new byte[8],3);
                for(int n=0;n<128;n++){var packet=await LocalEntryTests.Read(socket);if(packet.Class==1&&packet.Opcode==37)break;if(n==127)throw new InvalidDataException("Recovered room load was not acknowledged");}
            }
            await Check.Eventually(()=>server.ActiveConnections==0);
        }
    }
    private static async Task ResumeCheckpoint()
    {
        string path=Path.Combine(Program.Work,"ordinary-resume-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var catalog=new ResumeRooms();
        await using var session=new GameSession(8,new Executor(store,resume:true,catalog:catalog));await Initialize(session);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        Check.Equal("EntryStarted",(await session.SubmitAsync(new LocalDungeonEnterCommand(3,true,0))).Status);
        using var profile=JsonDocument.Parse(JsonSerializer.Serialize(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay));
        Check.True(profile.RootElement.TryGetProperty("DungeonCheckpoint",out var saved)&&saved.ValueKind!=JsonValueKind.Null,
            "ordinary entry must atomically persist its recoverable run with fatigue");
        Check.Equal("Loaded",(await session.SubmitAsync(new LocalDungeonLoadedCommand())).Status);
        Check.Equal("RoomStarted",(await session.SubmitAsync(new LocalDungeonMoveCommand(1,0))).Status);
        var original=session.Snapshot.Get<LocalDungeonState>()!;Check.Equal(101U,original.Room!.MapId);
        var fatigue=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue;
        await store.ReleaseOwnerAsync(session.Id,default);
        var cold=new SqliteStateStore(path);await cold.InitializeLocalEntryAsync(default);
        await using var resumed=new GameSession(8,new Executor(cold,resume:true,catalog:catalog));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalSelectCommand(0),
            new LocalTownSyncCommand(),new LocalTownSyncCommand()})await resumed.SubmitAsync(command);
        var recovered=(LocalDungeonOutcome)(await resumed.SubmitAsync(new LocalDungeonResumeCommand())).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryResumed,recovered.Result);Check.Equal(original.RunId,recovered.Run.RunId);
        Check.Equal(original.Owner,recovered.Run.FactOwner);Check.Equal(resumed.Id,recovered.Run.Owner);
        Check.Equal(original.Room!.MapId,recovered.Run.Room!.MapId);Check.Equal(fatigue,recovered.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal("Loaded",(await resumed.SubmitAsync(new LocalDungeonLoadedCommand())).Status);
        Check.Equal("Rejected",(await resumed.SubmitAsync(new LocalDungeonResumeCommand())).Status);
    }
    private sealed class ZeroRoomFatigueRooms:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)
        {
            var first=new LocalDungeonRoom(0,0,100,[]);var next=new LocalDungeonRoom(1,0,101,[]);
            return gate==2&&id==3?new(3,1,0,1,0,first){Rooms=[first,next],EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('B',64)}:null;
        }
    }
    private static async Task DisabledOrdinaryCheckpointSkipsRoomAndLoadWrites()
    {
        string path=Path.Combine(Program.Work,"ordinary-nocheckpoint-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var catalog=new ZeroRoomFatigueRooms();
        await using var session=new GameSession(8,new Executor(store,resume:true,catalog:catalog,disableOrdinaryCheckpoints:true));
        await Initialize(session);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        Check.Equal("EntryStarted",(await session.SubmitAsync(new LocalDungeonEnterCommand(3,true,0))).Status);
        var run=session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(run.DisableCheckpoint,"disabled ordinary checkpoints must be stamped onto the active run");
        Check.True(!LocalDungeonCheckpoint.Supports(run),"LocalDungeonCheckpoint.Supports must return false when DisableCheckpoint is set");
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.DungeonCheckpoint is null,
            "entering a dungeon with disabled checkpoints must not persist DungeonCheckpoint");
        Sql(path,"CREATE TRIGGER fixture_no_char_write BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'unexpected character write on C37/C45'); END;");
        Check.Equal("Loaded",(await session.SubmitAsync(new LocalDungeonLoadedCommand())).Status);
        Check.Equal("RoomStarted",(await session.SubmitAsync(new LocalDungeonMoveCommand(1,0))).Status);
        Check.Equal(101U,session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.DungeonCheckpoint is null);
    }
}
