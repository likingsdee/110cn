using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CargoTransportHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cargo transport549 real TCP exact ACK replay projection and full request identity",Tcp);
        yield return("Cargo transport committed ACK send failure preserves assets and retry charges once",SendFailure);
        yield return("Cargo transport stale identical frame rejects after another equipment occupies the source slot",InterleavedStaleFrame);
        yield return("Cargo transport unknown COMMIT before and after retires owner and reconnects actual facts",UnknownCommit);
    }

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte layer,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte layer)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte layer)=>null;
    }
    private sealed record Boot(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"CargoTransportBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,new LocalChannelState(LocalChannelKind.Town)];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CargoTransportBoot"}
                ?ValueTask.FromResult(new CommandEffect("CargoTransportBoot",new Boot(fixture)))
                :inner.ExecuteAsync(command,context,token);
    }
    private static GameSession Owner(QuestCinematicTests.Fixture fixture,CargoTransportTests.Catalog catalog,ILocalAssetsStore? store=null)
        =>new(8,new Bootstrap(fixture,new LocalCargoTransportExecutor(store??fixture.AssetsStore,catalog,new Towns(),
            new LocalAssetsExecutor(store??fixture.AssetsStore,new FoundationExecutor()))));
    private static async Task BootOwner(QuestCinematicTests.Fixture fixture,GameSession owner)
    {
        await fixture.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("CargoTransportBoot"));
    }
    private static async Task<(QuestCinematicTests.Fixture Fixture,CargoTransportTests.Catalog Catalog)> Create(uint stoneCount=10,uint equipmentCount=1)
    {
        var fixture=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new CargoTransportTests.Catalog();
        try
        {
            await fixture.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=2");
            fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
            var next=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,
                LocalGiftBoxRules.Grant(catalog.Stone,stoneCount,DateTimeOffset.UtcNow),LocalGiftBoxRules.Grant(catalog.Target,equipmentCount,DateTimeOffset.UtcNow));
            using var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default);
            write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;
            return(fixture,catalog);
        }
        catch { await fixture.DisposeAsync();throw; }
    }
    private static LocalCargoTransportCommand Request(LocalAssetsSnapshot assets,ushort sequence=549)
        =>new(sequence,LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==400).Slot,
            LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==500).Slot);
    private static byte[] Body(LocalCargoTransportCommand request)
        =>[(byte)request.StoneSlot,(byte)(request.StoneSlot>>8),(byte)request.EquipmentSlot,(byte)(request.EquipmentSlot>>8),
            request.Creature?(byte)1:(byte)0,(byte)request.TargetCharacterSlot,(byte)(request.TargetCharacterSlot>>8),
            (byte)(request.TargetCharacterSlot>>16),(byte)(request.TargetCharacterSlot>>24)];
    // Independent native vector: absolute remaining count, first free account cargo slot=0, reason=0.
    private static byte[] Ack(LocalCargoTransportCommand request,ushort remaining=4)
        =>[1,(byte)request.StoneSlot,(byte)(request.StoneSlot>>8),(byte)request.EquipmentSlot,(byte)(request.EquipmentSlot>>8),
            (byte)remaining,(byte)(remaining>>8),0,0,0];
    private static void Committed(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==500);
        var moved=LocalItemRules.All(after).Single(row=>row.InstanceId==target.InstanceId);
        var stone=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==400);
        Check.Equal((byte)12,moved.Location);Check.Equal((ushort)0,moved.Slot);
        Check.True(LocalItemRules.Same(target,moved with {Location=target.Location,Slot=target.Slot}));
        Check.Equal(4u,LocalItemRules.All(after).Single(row=>row.InstanceId==stone.InstanceId).Count);
        Check.Equal(before.Receipts.Count+1,after.Receipts.Count);
        Check.Equal(before.Revision+1,after.Revision);Check.Equal(before.AccountRevision+1,after.AccountRevision);
        Check.Equal(before.Gold,after.Gold);Check.Equal(before.Cera,after.Cera);
    }
    private static async Task Tcp()
    {
        var(fixture,catalog)=await Create();await using var cleanup=fixture;
        await using var owner=Owner(fixture,catalog);await BootOwner(fixture,owner);
        var before=fixture.Assets;var request=Request(before);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalCargoTransportModule.Routes()),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        string unchanged=await fixture.ReadFactsAsync();
        catalog.SourceAvailable=false;
        await LocalEntryTests.Send(socket,549,Body(request),request.Sequence);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,549,request.Sequence)).Body);
        catalog.SourceAvailable=true;
        await LocalEntryTests.Send(socket,549,Body(request with {StoneSlot=120}),request.Sequence);
        Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,549,request.Sequence)).Body);
        Check.Equal(unchanged,await fixture.ReadFactsAsync());
        await LocalEntryTests.Send(socket,549,Body(request),request.Sequence);
        Check.Bytes(Ack(request),(await LocalEntryTests.ReadExpected(socket,1,549,request.Sequence)).Body);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Committed(before,committed);
        // reason0 temporarily clears a native equipment byte before its local move.
        // Restore the authoritative list12 only after that callback has used list0.
        Check.Bytes(LocalAssetsModule.CargoPacket(committed,12),(await LocalEntryTests.ReadExpected(socket,0,13,request.Sequence)).Body);
        string facts=await fixture.ReadFactsAsync();
        await LocalEntryTests.Send(socket,549,Body(request),request.Sequence);
        Check.Bytes(Ack(request),(await LocalEntryTests.ReadExpected(socket,1,549,request.Sequence)).Body);
        Check.Bytes(LocalAssetsModule.BagPacket(committed),(await LocalEntryTests.ReadExpected(socket,0,13,request.Sequence)).Body);
        Check.Bytes(LocalAssetsModule.CargoPacket(committed,12),(await LocalEntryTests.ReadExpected(socket,0,13,request.Sequence)).Body);
        // Same sequence with a different complete request must be rejected, not replayed.
        await LocalEntryTests.Send(socket,549,Body(request with {Creature=true}),request.Sequence);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,549,request.Sequence)).Body);
        Check.Equal(facts,await fixture.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await fixture.ColdMySqlStoreAsync();
        var saved=await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.SameAssets(committed,saved));Check.Equal(committed.Revision,saved.Revision);
        await server.StopAsync();
    }
    private static async Task SendFailure()
    {
        foreach(int failAt in new[]{1,2})await SendFailureAt(failAt);
    }
    private static async Task SendFailureAt(int failAt)
    {
        var(fixture,catalog)=await Create();await using var cleanup=fixture;
        await using var owner=Owner(fixture,catalog);await BootOwner(fixture,owner);
        var before=fixture.Assets;var request=Request(before);var handler=LocalCargoTransportModule.Routes().Single().Value;
        var cause=new IOException("synthetic cargo transport committed send failure");bool fail=true;int sends=0;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            if(fail&&++sends==failAt)
            {
                Check.Equal(failAt==1?(byte)1:(byte)0,frame.Class);
                Check.Equal(failAt==1?(ushort)549:(ushort)13,frame.Opcode);
                if(failAt==1)Check.Bytes(Ack(request),frame.Body);
                throw cause;
            }
            frames.Add(frame);return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,549,request.Sequence,Body(request)),
            TransportKind.Game,PacketDirection.ClientToServer);
        Exception? error=null;try{await handler.HandleAsync(packet,context,default);}catch(Exception ex){error=ex;}
        Check.True(ReferenceEquals(cause,error));Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Committed(before,committed);
        var cold=await fixture.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        string facts=await fixture.ReadFactsAsync();
        Check.Equal(failAt-1,frames.Count);
        if(failAt==2)Check.Bytes(Ack(request),frames[0].Body);
        frames.Clear();fail=false;await handler.HandleAsync(packet,context,default);
        Check.Equal(3,frames.Count);Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)549,frames[0].Opcode);
        Check.Bytes(Ack(request),frames[0].Body);
        for(int i=1;i<3;i++){Check.Equal((byte)0,frames[i].Class);Check.Equal((ushort)13,frames[i].Opcode);}
        Check.True(frames.All(frame=>frame.Sequence==request.Sequence));
        Check.Bytes(LocalAssetsModule.BagPacket(committed),frames[1].Body);Check.Bytes(LocalAssetsModule.CargoPacket(committed,12),frames[2].Body);
        Check.Equal(facts,await fixture.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
    }
    private static async Task InterleavedStaleFrame()
    {
        // Enough stones and a second free cargo slot make an accidental new plan succeed.
        var(fixture,catalog)=await Create(20,2);await using var cleanup=fixture;
        await using var owner=Owner(fixture,catalog);await BootOwner(fixture,owner);
        var before=fixture.Assets;var targets=LocalItemRules.All(before).Where(row=>row.Template.TemplateId==500).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(2,targets.Length);var second=targets[1];
        var stone=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==400);
        var request=new LocalCargoTransportCommand(549,stone.Slot,targets[0].Slot);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,549,request.Sequence,Body(request)),
            TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();var handler=LocalCargoTransportModule.Routes().Single().Value;
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(packet,context,default);
        var first=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(2,frames.Count);Check.Bytes(Ack(request,14),frames[0].Body);
        Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)13,frames[1].Opcode);
        Check.Bytes(LocalAssetsModule.CargoPacket(first,12),frames[1].Body);frames.Clear();
        Check.Equal((byte)12,LocalItemRules.All(first).Single(row=>row.InstanceId==targets[0].InstanceId).Location);
        Check.Equal(before.Receipts.Count+1,first.Receipts.Count);
        var move=new LocalAssetMove(550,0,second.Slot,second.Template.TemplateId,0,0,request.EquipmentSlot,0,0,uint.MaxValue,0,0);
        var moved=await owner.SubmitAsync(new LocalAssetsMoveCommand(move));
        Check.Equal(LocalAssetsStatus.Moved,((LocalAssetsOutcome)moved.Outcome!).Result);
        var interleaved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(first.Revision+1,interleaved.Revision);
        Check.Equal(request.EquipmentSlot,LocalItemRules.All(interleaved).Single(row=>row.InstanceId==second.InstanceId).Slot);
        Check.Equal(14u,LocalItemRules.All(interleaved).Single(row=>row.InstanceId==stone.InstanceId).Count);
        string facts=await fixture.ReadFactsAsync();
        // Reuse the exact decoded frame, including its original sequence and all nine bytes.
        await handler.HandleAsync(packet,context,default);
        Check.Equal(1,frames.Count);Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)549,frames[0].Opcode);
        Check.Equal(request.Sequence,frames[0].Sequence);Check.Bytes([0,7,0],frames[0].Body);
        var rejected=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(LocalItemRules.SameAssets(interleaved,rejected));Check.Equal(interleaved.Revision,rejected.Revision);
        Check.Equal(interleaved.AccountRevision,rejected.AccountRevision);Check.Equal(facts,await fixture.ReadFactsAsync());
        var cold=await fixture.ColdMySqlStoreAsync();
        var saved=await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.SameAssets(interleaved,saved));Check.Equal(interleaved.Revision,saved.Revision);
        Check.Equal(interleaved.AccountRevision,saved.AccountRevision);
    }
    private sealed class FaultStore(ILocalAssetsStore inner,bool after):ILocalAssetsStore
    {
        public readonly IOException Cause=new("synthetic unknown cargo transport COMMIT");public int Calls;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>inner.ReadAssetsAsync(account,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new NotSupportedException();
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareCargoTransportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCargoTransportPlan plan,CancellationToken token)
            =>new FaultWrite(await inner.PrepareCargoTransportAsync(account,before,plan,token),this,after);
        private sealed class FaultWrite(IPreparedLocalAssetsWrite write,FaultStore store,bool after):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit(){store.Calls++;if(after)write.Commit();throw store.Cause;}
            public void Dispose()=>write.Dispose();
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var(fixture,catalog)=await Create();await using var cleanup=fixture;var store=new FaultStore(fixture.AssetsStore,after);
            await using var owner=Owner(fixture,catalog,store);await BootOwner(fixture,owner);
            var before=fixture.Assets;var request=Request(before);
            Exception? error=null;try{await owner.SubmitAsync(request);}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(owner.UncertainCommit!.Cause,store.Cause));Check.Equal(1,store.Calls);
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            Check.Equal(before.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            await fixture.Reconnect(Guid.NewGuid());var cold=await fixture.ColdMySqlStoreAsync();
            var saved=await cold.ReadAssetsAsync(fixture.Account,default);
            if(after)Committed(before,saved);
            else
            {
                // Reconnect changes only lease identity; compare actual inventory, wallets and receipts.
                Check.True(LocalItemRules.SameAssets(before,saved));
                Check.Equal(before.Revision,saved.Revision);Check.Equal(before.AccountRevision,saved.AccountRevision);
            }
        }
    }
}
