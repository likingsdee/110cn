using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class NativeCompletedTownEntryTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native completed31 single120 TCP projects complete initial state and fences early zero35 without saving zero",Tcp);
        yield return("Native completed31 MySQL single120 rollback owner fence and pending143 then120 remain strict",Transactions);
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==39&&area==0&&x is >0 and <3000&&y is >0 and <1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static async Task Seed(QuestCinematicTests.Fixture f,bool complete)
    {
        var profile=f.Account.Selected!.Gameplay with {Tutorial=new(777,new('A',64),new(39,0,2000,240,5),complete)};
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET gameplay_json=0x"+Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(profile)));
        await f.Reconnect(f.Account.OwnerGuid);
        using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default);
        write.Commit();f.Account=write.Proposed;
    }
    private static LocalEntryExecutor Entry(QuestCinematicTests.Fixture f)=>new(f.EntryStore,new LocalEntryTests.SyntheticTemplates(),new Towns());
    private static async Task Transactions()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,true);var executor=Entry(f);
        var invalid=await executor.ExecuteAsync(new LocalPositionCommand(0,0,5,104),f.Context(),default);
        Check.Equal(LocalEntryStatus.InvalidPhase,((LocalEntryOutcome)invalid.Outcome!).Status);Check.True(invalid.Prepared is null);
        var planned=await executor.ExecuteAsync(new LocalTownSyncCommand(),f.Context(),default);
        Check.True(planned.Prepared is not null);Check.Equal("TownEntered",((LocalEntryOutcome)planned.Prepared!.Success.Outcome!).Status.ToString());
        planned.Prepared.Dispose();Check.Equal(LocalEntryPhase.Selected,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Phase);
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_native_entry BEFORE UPDATE ON local_entry_accounts FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='entry rollback'");
        try
        {
            var failed=await executor.ExecuteAsync(new LocalTownSyncCommand(),f.Context(),default);
            Check.True(failed.Prepared is null);Check.Equal(LocalEntryStatus.PersistenceFailure,((LocalEntryOutcome)failed.Outcome!).Status);
            Check.Equal(LocalEntryPhase.Selected,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Phase);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_native_entry");}
        var old=f.Account;LocalInitialTownArrival arrival=null!;var effect=await executor.ExecuteAsync(new LocalTownSyncCommand(),f.Context(),default);
        using(effect.Prepared!)
        {
            Check.True(effect.Prepared!.Commit() is null);var entered=(LocalEntryOutcome)effect.Prepared.Success.Outcome!;
            Check.Equal(LocalEntryPhase.TownReady,entered.State.Phase);Check.True(entered.Arrival!.Current(entered.State));f.Account=entered.State;arrival=entered.Arrival;
        }
        var arrivalContext=f.Context();arrivalContext=arrivalContext with
            {Snapshot=arrivalContext.Snapshot with {Modules=arrivalContext.Snapshot.Modules!.Add(typeof(LocalInitialTownArrival),arrival)}};
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET revision=revision+1");
        string revised=await f.ReadFactsAsync();
        var retiredRevision=await executor.ExecuteAsync(new LocalPositionCommand(0,0,5,104),arrivalContext,default);
        Check.Equal(LocalEntryStatus.LeaseLost,((LocalEntryOutcome)retiredRevision.Outcome!).Status);
        Check.True(retiredRevision.Prepared is null);Check.True(((LocalEntryOutcome)retiredRevision.Outcome!).StateChanges.IsEmpty);
        Check.True(arrival.Current(f.Account));Check.Equal(revised,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET revision=revision-1");
        await f.Reconnect(Guid.NewGuid());
        string taken=await f.ReadFactsAsync();
        var retiredOwner=await executor.ExecuteAsync(new LocalPositionCommand(0,0,5,104),arrivalContext,default);
        Check.Equal(LocalEntryStatus.LeaseLost,((LocalEntryOutcome)retiredOwner.Outcome!).Status);
        Check.True(retiredOwner.Prepared is null);Check.True(((LocalEntryOutcome)retiredOwner.Outcome!).StateChanges.IsEmpty);
        Check.True(arrival.Current(arrivalContext.Snapshot.Get<LocalAccountSnapshot>()!));Check.Equal(taken,await f.ReadFactsAsync());
        var stale=await executor.ExecuteAsync(new LocalTownSyncCommand(),f.Context(old),default);
        Check.Equal(LocalEntryStatus.LeaseLost,((LocalEntryOutcome)stale.Outcome!).Status);
        await Seed(f,false);executor=Entry(f);
        var loading=await executor.ExecuteAsync(new LocalTownSyncCommand(true),f.Context(),default);
        using(loading.Prepared!){Check.True(loading.Prepared!.Commit() is null);var outcome=(LocalEntryOutcome)loading.Prepared.Success.Outcome!;
            Check.Equal(LocalEntryStatus.TownLoading,outcome.Status);Check.Equal(LocalEntryPhase.TownLoading,outcome.State.Phase);f.Account=outcome.State;}
        var ready=await executor.ExecuteAsync(new LocalTownSyncCommand(),f.Context(),default);
        using(ready.Prepared!){Check.True(ready.Prepared!.Commit() is null);Check.Equal(LocalEntryStatus.TownReady,((LocalEntryOutcome)ready.Prepared.Success.Outcome!).Status);}
    }
    private static async Task Tcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(16,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);await Seed(f,true);
        using(var auth=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Authenticated,Selected=null},false,default))
        {auth.Commit();f.Account=auth.Proposed;}
        var quests=new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync);
        bootstrap.Fixture=f;bootstrap.Executor=new LocalMailboxPresentationExecutor(new LocalQuestsExecutor(f.AssetsStore,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,
            new LocalSpecialAssetsExecutor(f.AssetsStore,new LocalAssetsExecutor(f.AssetsStore,new LocalSkillsExecutor(f.AssetsStore,
                new LocalGameplayRulesTests.SkillsCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),Entry(f))))));
        await owner.SubmitAsync(new ObserveFrameCommand("NativeEntryBootstrap"));
        using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);
        var routes=LocalSkillsModule.Routes(quests.Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(entry.Routes()))));
        routes=LocalDamageFontModule.Routes(LocalMidsummer2021Module.Routes(routes.Select(LocalClassChangeModule.WithReplacementState)
            .Select(LocalGoldExpansionModule.WithState).Select(route=>LocalUniqueAvatarModule.WithGauge(route,f.AssetsStore))));
        var sink=new MemorySink();await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=16,SendQueueCapacity=16},
            new RouteRegistry(routes),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,4,[0,0],17);var select=await LocalEntryTests.ReadExpected(socket,1,4,17);
        Check.Bytes([39,0,1,31],select.Body[222..226]);await LocalEntryTests.ReadExpected(socket,0,1378,17);
        var before=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        await LocalEntryTests.Send(socket,120,[],22);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("00000000056800"),23);
        await LocalEntryTests.Send(socket,1715,new byte[17],24);
        var frames=new List<WirePacket>();
        try {for(int i=0;i<90;i++){var packet=await LocalEntryTests.Read(socket);frames.Add(packet);if(packet.Class==1&&packet.Opcode==1715)break;}}
        catch(Exception ex){throw new InvalidDataException(JsonSerializer.Serialize(sink.Traces.Where(trace=>trace.Outcome is "ConnectionFailure" or "RejectedProtocol")),ex);}
        Check.Equal((ushort)1715,frames[^1].Opcode);Check.Equal((ushort)24,frames[^1].Sequence);
        foreach(ushort opcode in new ushort[]{24,13,14,413,97,561,21,356,1352,19,1141,938,1929,2090,1545,1546})
            Check.True(frames.Any(packet=>packet.Class==0&&packet.Opcode==opcode),"Initial projection missing "+opcode);
        var actors=frames.Where(packet=>packet.Class==0&&packet.Opcode==2).ToArray();Check.Equal(2,actors.Length);
        Check.Equal((byte)0,actors[0].Body[0]);Check.Equal((byte)1,actors[1].Body[0]);
        Check.True(frames.FindIndex(packet=>packet.Opcode==1352)<frames.FindIndex(packet=>packet.Opcode==19));
        Check.Bytes(LocalEntryPackets.Position(LocalEntryModule.View(before)),frames.Single(packet=>packet.Opcode==22&&packet.Sequence==23).Body);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(LocalEntryPhase.TownReady,account.Phase);
        Check.Equal(before.X,account.Selected!.X);Check.Equal(before.Y,account.Selected.Y);Check.Equal(before.Revision,account.Selected.Revision);
        Check.True(!owner.Snapshot.Get<LocalInitialTownArrival>()!.Current(account));
        var repeatedZero=await owner.SubmitAsync(new LocalPositionCommand(0,0,5,104));
        Check.Equal(LocalEntryStatus.Invalid,((LocalEntryOutcome)repeatedZero.Outcome!).Status);
        var lateImport=await owner.SubmitAsync(new LocalSharedMaterialImportCommand());
        Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)lateImport.Outcome!).Result);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("DA07FA00056800"),25); //2010,250
        await LocalEntryTests.Send(socket,1715,new byte[17],26);await LocalEntryTests.ReadExpected(socket,1,1715,26);
        account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal((ushort)2010,account.Selected!.X);Check.Equal((ushort)250,account.Selected.Y);
        var zero=await owner.SubmitAsync(new LocalPositionCommand(0,0,5,104));
        Check.Equal(LocalEntryStatus.Invalid,((LocalEntryOutcome)zero.Outcome!).Status);
        await LocalEntryTests.Send(socket,120,[],27);await LocalEntryTests.ReadExpected(socket,1,120,27);
        Check.Equal(1,sink.Traces.Count(trace=>trace.Outcome=="Sent"&&trace.Class==0&&trace.Opcode==1352));
        var saved=await f.EntryStore.ReadLocalEntryAsync(owner.Id,account.Epoch,default);
        Check.Equal((ushort)2010,saved.Selected!.X);Check.Equal((ushort)250,saved.Selected.Y);
        await owner.SubmitAsync(new LocalReturnCommand());await owner.SubmitAsync(new LocalSelectCommand(0));
        await owner.SubmitAsync(new LocalTownSyncCommand());
        account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.True(owner.Snapshot.Get<LocalInitialTownArrival>()!.Current(account));
        await owner.SubmitAsync(new LocalPositionCommand(2020,260,5,104));
        Check.Equal(Guid.Empty,owner.Snapshot.Get<LocalInitialTownArrival>()!.Owner);
        await owner.SubmitAsync(new LocalReturnCommand());await owner.SubmitAsync(new LocalSelectCommand(0));
        await owner.SubmitAsync(new LocalTownSyncCommand());Check.True(owner.Snapshot.Get<LocalInitialTownArrival>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!));
        await owner.SubmitAsync(new LocalReturnCommand());await owner.SubmitAsync(new LocalSelectCommand(0));
        Check.Equal(Guid.Empty,owner.Snapshot.Get<LocalInitialTownArrival>()!.Owner);await server.StopAsync();
    }
    private sealed record SeedOutcome(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Replay];}
    private sealed class Bootstrap:ICommandExecutor
    {
        internal QuestCinematicTests.Fixture Fixture=null!;internal ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"NativeEntryBootstrap"}
            ?ValueTask.FromResult(new CommandEffect("SyntheticOnly",new SeedOutcome(Fixture))):Executor.ExecuteAsync(command,context,token);
    }
}
