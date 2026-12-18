using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class RubyTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>180;
    }
    private static async Task<Fixture> RubyFixture(string name,Guid? owner=null)
    {
        var f=await StormFixture(name,owner);
        try
        {
            f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,180,LocalRubyCurse.Ids);
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static LocalDungeonExecutor RubyExecutor(Fixture f)=>new(f.Store,new RubyTowns(),RubyCurseTests.Catalog(),new FoundationExecutor(),f.Store,f.Quests,true);
    private static async Task<LocalDungeonOutcome> RubyExecute(Fixture f,SessionCommand command)
        =>(LocalDungeonOutcome)f.Apply(await RubyExecutor(f).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task RubyRoomKills(Fixture f,bool includeBoss=true)
    {
        var room=f.Run.Room!;ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        for(int i=0;i<room.Monsters.Length;i++)
            if((includeBoss||room.Monsters[i].Type!=3)&&!f.Run.DeadActors.Contains((ushort)(first+i)))await Kill(f,(ushort)(first+i));
    }
    private static async Task RubyReachBoss(Fixture f)
    {
        var d=f.Run.Definition!;var target=d.Rooms.Single(room=>room.X==d.BossX&&room.Y==d.BossY);
        var seen=new HashSet<(byte,byte)>();var queue=new Queue<(LocalDungeonRoom Room,List<LocalDungeonRoom> Path)>();queue.Enqueue((f.Run.Room!,[]));
        List<LocalDungeonRoom>? path=null;
        while(queue.TryDequeue(out var step))
        {
            if(!seen.Add((step.Room.X,step.Room.Y)))continue;
            if(step.Room==target){path=step.Path;break;}
            foreach(var destination in d.Rooms)
            {
                (int exit,int entry)=(destination.X-step.Room.X,destination.Y-step.Room.Y) switch
                    {(1,0)=>(1,4),(-1,0)=>(4,1),(0,-1)=>(2,8),(0,1)=>(8,2),_=>(0,0)};
                if(exit!=0&&(step.Room.Gates&exit)!=0&&(destination.Gates&entry)!=0)queue.Enqueue((destination,[..step.Path,destination]));
            }
        }
        Check.True(path is not null);
        foreach(var room in path!)
        {
            await RubyRoomKills(f);Check.Equal(LocalDungeonStatus.RoomStarted,(await RubyExecute(f,new LocalDungeonMoveCommand(room.X,room.Y))).Result);
            await RubyExecute(f,new LocalDungeonLoadedCommand());
        }
    }
    internal static async Task RubyFloors()
    {
        await using var f=await RubyFixture("ruby-sixty");var now=DateTimeOffset.UtcNow;
        Check.Equal(60,RubyCurseTests.Catalog().AvailableForCharacter(180,f.Account.Selected!).Length);
        Check.True(RubyCurseTests.Catalog().AvailableForCharacter(180,f.Account.Selected! with {Level=99}).IsEmpty);
        var enter=new LocalDungeonEnterCommand(9700,true,0){Difficulty=2};
        Check.Equal(LocalDungeonStatus.Rejected,(await RubyExecute(f,enter with {Dungeon=9704})).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await RubyExecute(f,enter with {Difficulty=0})).Result);
        long revision=f.Account.Selected!.Revision;
        await Sql(f,"CREATE TRIGGER abort_ruby_entry BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ruby entry rollback'");
        try{await RubyExecute(f,enter);}catch(LocalEntryPersistenceException){}
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal((ushort)156,f.Account.Selected.Gameplay.Progression.Fatigue);
        await Sql(f,"DROP TRIGGER abort_ruby_entry");
        for(int floor=1;floor<=60;floor++)
        {
            uint requested=floor==24?9707:LocalRubyCurse.Ids[floor-1];
            var request=enter with {Dungeon=requested};
            Check.Equal(LocalDungeonStatus.EntryStarted,(await RubyExecute(f,request)).Result);
            Check.Equal((byte)floor,f.Run.Definition!.RubyFloor!.Floor);Check.Equal(LocalRubyCurse.Ids[floor-1],f.Run.Definition.Id);
            Guid id=f.Run.RunId;revision=f.Account.Selected.Revision;
            Check.Equal(LocalDungeonStatus.EntryReplay,(await RubyExecute(f,request)).Result);Check.Equal(id,f.Run.RunId);Check.Equal(revision,f.Account.Selected.Revision);
            await RubyExecute(f,new LocalDungeonLoadedCommand());await RubyReachBoss(f);await RubyRoomKills(f,false);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            var bosses=f.Run.Room!.Monsters.Select((monster,index)=>(monster,index)).Where(row=>row.monster.Type==3).Select(row=>(ushort)(first+row.index)).ToArray();
            if(floor==58)Check.Equal(3,bosses.Length);
            if(floor==1)
            {
                await Sql(f,"CREATE TRIGGER abort_ruby_clear BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ruby clear rollback'");
                Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(bosses[0],f.Account.Selected.Id))).Outcome!).Result);
                Check.True(!f.Run.DungeonCleared);Check.Equal((byte)0,LocalRubyCurse.Progress(f.Assets,now).Cleared);
                await Sql(f,"DROP TRIGGER abort_ruby_clear");
            }
            foreach(ushort boss in bosses)await Kill(f,boss);
            Check.True(f.Run.DungeonCleared);Check.Equal((byte)floor,LocalRubyCurse.Progress(f.Assets,now).Cleared);
            _=LocalRubyCurse.RequireClear(f.Account,f.Assets,f.Run);revision=f.Account.Selected.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(bosses[^1],f.Account.Selected.Id))).Outcome!).Result);
            Check.Equal(revision,f.Account.Selected.Revision);
            Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(bosses[0],f.Account.Selected.Id))).Result);
            Check.Equal(LocalDungeonSettlementStatus.NoResult,(await Execute(f,Play())).Result);
            if(floor==1)
            {
                var late=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
                Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)f.Apply(await late.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),f.Context,default)).Outcome!).Result);
                Check.True(f.Run.Death is null);Check.Equal(revision,f.Account.Selected.Revision);
            }
        }
        Check.Equal((ushort)36,f.Account.Selected!.Gameplay.Progression.Fatigue);Check.True(f.Run.ActorFirst>402);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)60,LocalRubyCurse.Progress(f.Assets,now).Cleared);_=LocalRubyCurse.RequireClear(f.Account,f.Assets,f.Run);
        Check.Equal((byte)0,LocalRubyCurse.Progress(f.Assets,now.AddDays(7)).Cleared);
        Check.Equal((byte)60,LocalRubyCurse.Progress(f.Assets,now.AddDays(-7)).Cleared);
        Check.Throws<InvalidDataException>(()=>LocalRubyCurse.Next(f.Assets,9700,now));
        string key=LocalRubyCurse.ClearKey(f.Run.RubyEntry!.Week,60);
        var corrupt=f.Assets with {Receipts=f.Assets.Receipts.Remove(LocalRubyCurse.ClearKey(f.Run.RubyEntry.Week,20))};
        Check.Throws<InvalidDataException>(()=>LocalRubyCurse.Progress(corrupt,now));
        Check.True(f.Assets.Receipts[key].Grants.IsEmpty);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        await using var death=await RubyFixture("ruby-no-coins");await RubyExecute(death,enter);await RubyExecute(death,new LocalDungeonLoadedCommand());
        var revival=new LocalRevivalExecutor(death.Store,new FoundationExecutor());
        death.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),death.Context,default));
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)death.Apply(await revival.ExecuteAsync(new LocalCoinRevivalCommand(death.Account.Selected!.Id),death.Context,default)).Outcome!).Result);
    }
    internal static async Task RubyTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await RubyFixture("ruby-tcp",owner.Id);await RubyExecute(f,new LocalDungeonEnterCommand(9700,true,0){Difficulty=2});
        await RubyExecute(f,new LocalDungeonLoadedCommand());await RubyReachBoss(f);await RubyRoomKills(f,false);
        ushort boss=(ushort)(LocalDungeonNavigation.ActorBase(f.Run)+f.Run.Room!.Monsters.Length-1);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new RubyTowns(),RubyCurseTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort seq=1;
            await LocalEntryTests.Send(client,39,Death(boss,f.Account.Selected!.Id).CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,38,seq);
            Check.Bytes(new byte[]{1,0,0,0,0,0,0,0,0,0,0,0},(await LocalEntryTests.ReadExpected(client,0,1736,seq)).Body);
            Check.Bytes(new byte[]{0,228,37,0,0,1},(await LocalEntryTests.ReadExpected(client,0,1737,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,31,seq++);
            await LocalEntryTests.Send(client,117,Confirmation(boss,f.Account.Selected.Id).CompleteBody.ToArray(),seq);
            Check.Bytes([1,0,(byte)boss,(byte)(boss>>8)],(await LocalEntryTests.ReadExpected(client,0,115,seq++)).Body);
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq++);
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>() is null);Check.True(!owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
            // Continue directly with native C16 after the committed no-board
            // clear. Its independent21B launcher request uses fixed difficulty2.
            var body=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(body,9701);body[4]=2;
            await LocalEntryTests.Send(client,16,body,seq);
            await LocalEntryTests.ReadExpected(client,0,1736,seq);await LocalEntryTests.ReadExpected(client,0,1737,seq);
            foreach(var (cls,op) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2)})await LocalEntryTests.ReadExpected(client,cls,op,seq);
            var info=await LocalEntryTests.ReadExpected(client,0,28,seq);Check.Equal(9701U,BinaryPrimitives.ReadUInt32LittleEndian(info.Body));Check.Equal((byte)2,info.Body[4]);
            foreach(ushort op in new ushort[]{29,36,2,9,120})await LocalEntryTests.ReadExpected(client,0,op,seq);seq++;
            Check.Equal(9701U,owner.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);Check.Equal((ushort)152,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        }
        catch(Exception error){throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
