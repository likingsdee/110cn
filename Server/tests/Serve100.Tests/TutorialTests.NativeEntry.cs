using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TutorialTests
{
    private static async Task LoadingPosition()
    {
        var(f,c)=await Create();
        await using var owner=new GameSession(8,new Bootstrap(f,Executor(f,c)));
        await f.Reconnect(owner.Id);
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
        {write.Commit();f.Account=write.Proposed;}
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));
        var zero=new LocalPositionCommand(0,0,5,104);
        async Task Expect(LocalPositionCommand command,LocalEntryStatus status)
        {
            string facts=f.Facts();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(status,((LocalEntryOutcome)(await owner.SubmitAsync(command)).Outcome!).Status);
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>()!);Check.Equal(facts,f.Facts());
        }
        await Expect(zero,LocalEntryStatus.InvalidPhase);
        Check.Equal(LocalEntryStatus.TownLoading,((LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownSyncCommand())).Outcome!).Status);
        foreach(var invalid in new[]{zero with {X=1},zero with {Y=1},zero with {GridDirection=4},zero with {WireTail=100}})
            await Expect(invalid,LocalEntryStatus.InvalidPhase);
        await Expect(zero,LocalEntryStatus.TutorialPositionObserved);
        await Expect(zero,LocalEntryStatus.TutorialPositionObserved);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(777))).Outcome!).Result);
        await Expect(zero,LocalEntryStatus.TutorialPositionObserved);
        await f.Reconnect(Guid.NewGuid());
        await Expect(zero,LocalEntryStatus.LeaseLost);
    }

    // Synthetic TCP fixtures: job/dungeon/map/spawn identities follow the matching
    // PVF opening definitions, but these are not original captures or UI tests.
    private static async Task NativeEntryTcp(byte job)
    {
        foreach(ushort firstSync in new ushort[]{120,143})
        {
            uint dungeon=job switch {0=>7115U,4=>7113U,_=>7116U},map=job switch {0=>53127U,4=>76024U,_=>53131U};
            LocalDungeonMonster[] monsters=job switch
            {0=>[new(62969,1,0),new(62969,1,0),new(62969,1,0)],4=>[],_=>[new(62954,1,0),new(62955,1,0)]};
            var room=new LocalDungeonRoom(0,0,map,[..monsters]);var catalog=new Catalog();
            catalog.Definition=catalog.Definition with {Job=job,Dungeon=catalog.Definition.Dungeon with
                {Id=dungeon,MazeIndex=0,Start=room,Rooms=[room]}};
            var(f,c)=await Create(supplied:catalog);
            await using var owner=new GameSession(32,new Bootstrap(f,Executor(f,c)));
            await f.Reconnect(owner.Id);
            using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
            {write.Commit();f.Account=write.Proposed;}
            await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));
            using var module=new LocalEntryModule(f.Store,[],()=>0);
            var routes=LocalTutorialModule.Routes(LocalAssetsModule.Routes(module.Routes()));
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
            await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancel=deadline.Token.Register(socket.Dispose);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await LocalEntryTests.Send(socket,4,[0,0],1);
            Check.Equal(233,(await LocalEntryTests.ReadExpected(socket,1,4,1)).Body.Length);
            await LocalEntryTests.ReadExpected(socket,0,1378,1);
            await LocalEntryTests.Send(socket,firstSync,firstSync==143?[0,36,0,0,0,1]:[],2);
            await LocalEntryTests.ReadExpected(socket,1,firstSync,2);
            foreach(ushort op in new ushort[]{376,2,2,124})await LocalEntryTests.ReadExpected(socket,0,op,2);
            // N124 starts the native opening sender. Queue the observed zero C35
            // before C15/C16 while the remaining first-entry assets are in flight.
            var target=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(target,dungeon);
            var enter=new byte[21];target.CopyTo(enter,0);enter[9]=enter[10]=255;
            await LocalEntryTests.Send(socket,35,[0,0,0,0,5,104,0],3);
            await LocalEntryTests.Send(socket,15,target,4);
            await LocalEntryTests.Send(socket,16,enter,5);
            await LocalEntryTests.Send(socket,143,[0,30,0,0,0,1],6);
            foreach(ushort op in new ushort[]{53,13,14,53,413,13})await LocalEntryTests.ReadExpected(socket,0,op,2);
            foreach(byte list in new byte[]{47,48})
                Check.Bytes([list,0,0],(await LocalEntryTests.ReadExpected(socket,0,13,2)).Body);
            // No unsolicited N27 or map before the real request acknowledgments.
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,4)).Body);
            ushort actor=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,5)).Body);
            // The native opening helper sends C16 from the roster scene. ACK16
            // acknowledges admission but does not activate loader scene2.
            Check.Bytes(new byte[47],(await LocalEntryTests.ReadExpected(socket,0,27,5)).Body);
            foreach(ushort op in new ushort[]{5,2,2,28})await LocalEntryTests.ReadExpected(socket,0,op,5);
            var start=(await LocalEntryTests.ReadExpected(socket,0,29,5)).Body;
            Check.Equal(map,BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(14)));
            Check.Equal((byte)monsters.Length,start[18]);Check.Equal(23+21*monsters.Length,start.Length);
            for(int i=0;i<monsters.Length;i++)
            {
                Check.Equal((uint)i,BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(21+21*i)));
                Check.Equal(monsters[i].Code,BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(27+21*i)));
            }
            foreach(ushort op in new ushort[]{36,2,120})await LocalEntryTests.ReadExpected(socket,0,op,5);
            Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,6)).Body);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;var selected=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(LocalDungeonPhase.Loading,run.Phase);Check.Equal((ushort)152,selected.Gameplay.Progression.Fatigue);
            Check.Equal((ushort)1677,selected.X);Check.Equal((ushort)222,selected.Y);
            long revision=selected.Revision;
            // Duplicate requests acknowledge the existing run, with no second
            // scene reset, spawn list, or fatigue transaction before the barrier.
            await LocalEntryTests.Send(socket,15,target,7);await LocalEntryTests.Send(socket,16,enter,8);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,7)).Body);
            await LocalEntryTests.ReadExpected(socket,1,16,8);
            await LocalEntryTests.Send(socket,37,new byte[8],9);await LocalEntryTests.ReadExpected(socket,1,37,9);
            // Opening enters directly from the roster: no native town scene1
            // exists. N3/state1 would remove self through that absent container.
            // The next C37 ACK is a barrier that rejects any extra N3 here.
            foreach(ushort op in new ushort[]{37,30,120,36})await LocalEntryTests.ReadExpected(socket,0,op,9);
            await LocalEntryTests.Send(socket,37,new byte[8],10);await LocalEntryTests.ReadExpected(socket,1,37,10);
            await LocalEntryTests.Send(socket,63,[],11);await LocalEntryTests.ReadExpected(socket,1,63,11);await LocalEntryTests.ReadExpected(socket,0,53,11);
            Check.Equal(run.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);
            Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            var saved=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
            Check.Equal((ushort)152,saved.Characters.Single().Gameplay.Progression.Fatigue);
            Check.Equal((ushort)1677,saved.Characters.Single().X);Check.True(!saved.Characters.Single().Gameplay.Tutorial!.Completed);
        }
    }
}
