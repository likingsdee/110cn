using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WatcherGaugeTests
{
    // Actual Received body for source slot80, action294 and zero public fields.
    // No source template or C44 native-reference token occurs in this envelope.
    private static byte[] Native507Body()=>Convert.FromHexString("50000000000000260100000000000000000000");
    private static LocalPotionUseCommand Native507Use(LocalItemAsset source,ushort sequence=2653)
        =>new(sequence,source.Slot,0,0,Box){Action507=new(294,0,0)};
    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Native507Routes(ILocalQuestCatalog catalog)
    {
        var routes=new LocalQuestTicketModule(catalog).Routes(LocalCommunicatorModule.Routes(LocalPotionModule.Routes()));
        routes=new LocalLevel100CapsuleModule(catalog).Routes(routes);
        return LocalWatcherGaugeBoxModule.Routes(LocalFatigueItemModule.Routes(routes));
    }
    private sealed class Native507Recorder:ICommandExecutor
    {
        public SessionCommand? Last;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            Last=command;var account=LocalAccountSnapshot.Empty(context.SessionId);
            return command switch
            {
                LocalPotionUseCommand=>ValueTask.FromResult(new CommandEffect("LocalPotion",new LocalPotionOutcome(LocalPotionStatus.Rejected,account,null))),
                LocalQuestTicketCommand=>ValueTask.FromResult(new CommandEffect("LocalQuestTicket",new LocalQuestTicketOutcome(LocalQuestTicketStatus.Rejected,account,null,"Synthetic rejected quest action"))),
                _=>throw new InvalidOperationException("Unexpected native507 synthetic routing command")
            };
        }
    }
    private static async Task Native507Wire()
    {
        var dto=LocalQuestTicketPackets.Read(Native507Body());
        Check.Equal(new LocalQuestTicketDto(80,0,0,294,0,0),dto);
        Check.Bytes(Convert.FromHexString("0150000026010000"),LocalQuestTicketPackets.Accepted(dto));
        Check.Bytes(Convert.FromHexString("00000050000026010000"),LocalQuestTicketPackets.Rejected(dto));
        var recorder=new Native507Recorder();await using var owner=new GameSession(8,recorder);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=Native507Routes(new LocalGameplayRulesTests.QuestCatalog()).Single(r=>r.Key.Opcode==507).Value;
        async Task Call(byte[] body)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,2653,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
        }
        await Call(Native507Body());
        Check.True(recorder.Last is LocalPotionUseCommand,"Native294 must reach the existing potion owner, before the quest-ticket catch-all");
        var command=(LocalPotionUseCommand)recorder.Last!;
        Check.Equal(0u,command.NativeReference);Check.Equal(Box,command.TemplateId);
        Check.Equal(new LocalPotionAction507(294,0,0),command.Action507!);
        Check.Equal((ushort)80,command.Slot);Check.Equal((ushort)2653,command.Sequence);
        Check.Equal((ushort)507,frames.Single().Opcode);Check.Equal((ushort)2653,frames.Single().Sequence);
        Check.Bytes(Convert.FromHexString("00000050000026010000"),frames.Single().Body);
        var other=Native507Body();BinaryPrimitives.WriteUInt32LittleEndian(other.AsSpan(7),119);
        await Call(other);Check.True(recorder.Last is LocalQuestTicketCommand {Action:119});
    }
    private static LocalAccountSnapshot Native507Qualified(LocalAccountSnapshot account)
        =>account with {Selected=account.Selected! with {Gameplay=account.Selected!.Gameplay with
            {Quests=account.Selected.Gameplay.Quests with {Cleared=account.Selected.Gameplay.Quests.Cleared.SetItem(LocalWatcherRules.Quest,1)}}}};
    private static async Task Native507Rules()
    {
        await using var f=await Create();var source=Source(f);var use=Native507Use(source);var qualified=Native507Qualified(f.Account);
        var plan=LocalPotionRules.Plan(qualified,f.Assets,use,Definition(),1_000_000);
        Check.Equal(30000,plan.Character.Gameplay.WatcherGauge);Check.Equal(2u,Source(plan.Assets).Count);
        Check.Equal(1_001_000L,plan.Character.Gameplay.PotionCooldowns["item:490022949"]);
        foreach(var invalid in new[]{use with {NativeReference=1},use with {Action507=null},
            use with {Action507=new(295,0,0)},use with {Action507=new(294,1,0)},use with {Action507=new(294,0,1)},
            use with {Reserved=1},use with {List=2}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(qualified,f.Assets,invalid,Definition(),1_000_000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,use,Definition(),1_000_000));
        foreach(var invalid in new[]{source with {Template=source.Template with {TemplateId=490022948}},
            source with {Template=source.Template with {ResourceHash=new string('B',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(qualified,Replace(f.Assets,invalid),use,Definition(),1_000_000));
        var ordinary=new LocalPotionDefinition(10,Hash,1,255,ushort.MaxValue,new(false,1,0),null,1000,null);
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(qualified,f.Assets,use with {TemplateId=10},ordinary,1_000_000));
        // The already supported C44 input keeps its original nonzero reference
        // contract. It does not acquire the native507-only prerequisite guard.
        Check.Equal(30000,LocalPotionRules.Plan(f.Account,f.Assets,Request(source),Definition(),1_000_000).Character.Gameplay.WatcherGauge);
        var channelCharacter=qualified.Selected! with {Level=100};
        var channel=qualified with {Phase=LocalEntryPhase.Selected,Selected=channelCharacter,Characters=[channelCharacter]};
        var room=new LocalDungeonRoom(0,0,1001,[]);
        var dungeon=new LocalDungeonDefinition(400000187,100,0,0,0,room){ResourceHash=Hash};
        var resource=new LocalWeiyangDungeonSource("synthetic.dgn",Hash);var runId=Guid.NewGuid();
        var item=new LocalWeiyangCompassTemplate(490015175,dungeon.Id,1,0,1,[],resource);
        var dungeonResource=new LocalWeiyangDungeonResource(dungeon.Id,"miang devil palace",100,100,0,1,1,1,0,1,true,[],
            ImmutableDictionary<string,int>.Empty,ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],resource,Hash);
        var resources=new LocalWeiyangRunResources(Hash,item,new(1,0,0,0,[],[item],[],resource,resource),dungeonResource,[]);
        var runPlan=new LocalWeiyangRunPlan("synthetic",runId,123,resources,item,new(0,[]),dungeon,[],[],Hash);
        var compass=new LocalItemAsset(Guid.NewGuid(),new(490015175,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,dungeon.Id)},1,48,0,
            new(0,0){WeiyangCompass=new()},ImmutableArray.Create(new byte[119]),[]);
        var run=new LocalDungeonState(channel.OwnerGuid,channel.Epoch,channel.Selected!.Id,LocalDungeonPhase.Ready,246,[],dungeon,123)
        {
            RunId=runId,Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
            WeiyangEntry=new(runPlan,compass,0,DateTimeOffset.UnixEpoch,"synthetic"){ChannelEntrance=new(126,2,600,300,5)}
        };
        Check.True(run.Current(channel));Check.True(LocalPotionRules.CanUse(channel,run,null,null));
        Check.True(!LocalPotionRules.CanUse(channel,run with {WeiyangEntry=null},null,null));
        var recoverySource=source with {Template=new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)};
        var recovery=LocalPotionRules.Plan(channel,Replace(f.Assets,recoverySource),Request(source) with {TemplateId=10},ordinary,1_000_000,run);
        Check.Equal(source.Count-1,LocalItemRules.All(recovery.Assets).Single(row=>row.InstanceId==source.InstanceId).Count);
        Check.Equal(channel.Selected.Gameplay.WatcherGauge,recovery.Character.Gameplay.WatcherGauge);
        // Ordinary C44 dungeon permission cannot authorize the village-only native box.
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(channel,f.Assets,use,Definition(),1_000_000,run));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(channel,f.Assets,use,Definition(),1_000_000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(qualified,f.Assets,use,Definition(),1_000_000,run));
        Check.Equal(30000,LocalPotionRules.Plan(qualified,f.Assets,use,Definition(),1_000_000,run with {Phase=LocalDungeonPhase.Idle}).Character.Gameplay.WatcherGauge);
    }
    private sealed class Native507Bootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture=null!;
        public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"NativeWatcher507Boot"}
                ?ValueTask.FromResult(new CommandEffect("NativeWatcher507Boot",new BootOutcome(Fixture.Account,Fixture.Assets)))
                :Inner.ExecuteAsync(command,context,token);
    }
    private static async Task Native507MySqlTcp()
    {
        var boot=new Native507Bootstrap();await using var owner=new GameSession(16,boot);
        await using var f=await Create(owner.Id,mysql:true);boot.Fixture=f;
        await f.Save(Native507Qualified(f.Account).Selected!);
        var placed=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==Box?row with {Slot=80}:row));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,placed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        long now=1_000_000;var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(Template(),Text));
        boot.Inner=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now);
        await owner.SubmitAsync(new ObserveFrameCommand("NativeWatcher507Boot"));
        var routes=Native507Routes(f.Catalog).ToArray();var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(routes),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        void Sync(){f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;}
        async Task Call(ushort sequence,byte[]? body=null,bool used=false,bool replay=false,int gauge=0,uint count=0)
        {
            await LocalEntryTests.Send(socket,507,body??Native507Body(),sequence);
            var ack=await LocalEntryTests.ReadExpected(socket,1,507,sequence);
            Check.Bytes(Convert.FromHexString(used?"0150000026010000":"00000050000026010000"),ack.Body);
            if(used||replay)
            {
                Check.ConsumableSlot((await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body,80,Box,count);
                var value=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(value,gauge);
                Check.Bytes(value,(await LocalEntryTests.ReadExpected(socket,0,2086,sequence)).Body);
            }
            Sync();
        }
        string before=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_native_watcher BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='native watcher rollback'");
        try
        {
            await Call(2652);await Check.Eventually(()=>sink.Count("LocalWatcherGaugeBoxPersistenceFailure")>0);
            Check.Equal(before,await f.ReadFactsAsync());Check.Equal(0,f.Account.Selected!.Gameplay.WatcherGauge);
            Check.Equal(3u,Source(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Count);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_native_watcher");}
        await Call(2653,used:true,gauge:30000,count:2);
        Check.Equal(30000,f.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(2u,Source(f).Count);
        await Call(2653,replay:true,gauge:30000,count:2); // failure ACK, absolute facts, no second local debit
        before=await f.ReadFactsAsync();await Call(2654);Check.Equal(before,await f.ReadFactsAsync()); // cooldown
        foreach(var offset in new[]{3,11,15})
        {
            var invalid=Native507Body();invalid[offset]=1;await Call(2654,invalid);Check.Equal(before,await f.ReadFactsAsync());
        }
        await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with
            {Quests=f.Account.Selected.Gameplay.Quests with {Cleared=f.Account.Selected.Gameplay.Quests.Cleared.Remove(LocalWatcherRules.Quest)}}});
        await owner.SubmitAsync(new ObserveFrameCommand("NativeWatcher507Boot"));
        before=await f.ReadFactsAsync();now+=1000;await Call(2654);Check.Equal(before,await f.ReadFactsAsync());
        await f.Save(Native507Qualified(f.Account).Selected!);await owner.SubmitAsync(new ObserveFrameCommand("NativeWatcher507Boot"));
        await Call(2654,used:true,gauge:60000,count:1);
        await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {WatcherGauge=300000}});
        await owner.SubmitAsync(new ObserveFrameCommand("NativeWatcher507Boot"));now+=1000;
        before=await f.ReadFactsAsync();await Call(2655);Check.Equal(before,await f.ReadFactsAsync());Check.Equal(1u,Source(f).Count);
        await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {WatcherGauge=290000}});
        await owner.SubmitAsync(new ObserveFrameCommand("NativeWatcher507Boot"));now+=1000;
        // Commit the final box, then fail its first response deterministically.
        // The real TCP retry must repair both inventory and absolute gauge.
        var failedContext=new RouteContext(owner,(_,_)=>throw new IOException("Synthetic native507 post-COMMIT send failure"),(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,2656,Native507Body()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>{await routes.Single(r=>r.Key.Opcode==507).Value.HandleAsync(packet,failedContext,default);});
        Sync();Check.Equal(300000,f.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(0,LocalItemRules.All(f.Assets).Count(r=>r.Template.TemplateId==Box));
        await Call(2656,replay:true,gauge:300000,count:0);
        before=await f.ReadFactsAsync();await Call(2657);Check.Equal(before,await f.ReadFactsAsync());
        await server.StopAsync();var old=f.Account;await f.Reconnect(Guid.NewGuid());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(300000,restored.Selected!.Gameplay.WatcherGauge);
        Check.Equal(0,LocalItemRules.All(await cold.ReadAssetsAsync(restored,default)).Count(r=>r.Template.TemplateId==Box));
        var retired=await boot.Inner.ExecuteAsync(new LocalPotionUseCommand(999,80,0,0,Box){Action507=new(294,0,0)},f.Context(old),default);
        Check.Equal(LocalPotionStatus.LeaseLost,((LocalPotionOutcome)retired.Outcome!).Result);
    }
}
