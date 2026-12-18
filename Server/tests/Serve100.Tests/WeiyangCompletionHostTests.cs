using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Real TCP and Host handlers, with explicit synthetic owner outcomes. These
// cases do not establish durable clear eligibility, SQL commit or native UI.
internal static class WeiyangCompletionHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang real TCP completion sends native no-card result once without ACK46",Completion);
        yield return("Weiyang real TCP cached return load drains deferred confirmation and result with original sequences",DeferredLoad);
        yield return("Weiyang real TCP retired card callbacks are silent and keep the connection alive",RetiredCards);
        yield return("Weiyang real TCP exit acknowledges before town teardown and consumes outer confirmation silently",Exit);
        yield return("Weiyang real TCP refused exit keeps the current scene while retired owners fail closed",RefusedExit);
    }
    private static async Task Completion()
    {
        await using var f=await Network.Create();
        f.Executor.Respond=(command,context)=>
        {
            var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var run=context.Snapshot.Get<LocalDungeonState>()!;
            if(command is LocalDungeonBossConfirmationCommand confirmation)
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Entered,a,run,
                    new(a.OwnerGuid,a.Epoch,a.Selected!.Id,run.RunId,confirmation.Actor),Apply:true);
            var old=context.Snapshot.Get<LocalDungeonSettlementState>();var play=(LocalDungeonPlayResultCommand)command;
            bool first=old?.ResultSent!=true;
            var state=new LocalDungeonSettlementState(a.OwnerGuid,a.Epoch,a.Selected!.Id,run.RunId,402,ResultSent:true);
            return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.WeiyangCompleted,a,run,state,
                context.Snapshot.Get<LocalAssetsSnapshot>(),Apply:first){NoResultRankPoint=play.RankPoint};
        };
        var confirmationBody=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmationBody,1);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmationBody.AsSpan(2),402);
        await f.Send(117,confirmationBody,9);
        Check.Bytes([1,1,0x92,1],(await f.Read(0,115,9)).Body);
        Check.Bytes(LocalDungeonSettlementPackets.Entry(),(await f.Read(0,31,9)).Body);
        byte[] request=new byte[42];request[10]=87;request[41]=0xA5;await f.Send(46,request,10);
        var result=await f.Read(0,34,10);var expected=new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),123456);expected[6]=87;expected[7]=1;expected[8]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(9),1);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(11),123456);
        Check.Bytes(expected,result.Body);
        var statePacket=await f.Read(0,37,10);Check.Equal(91,statePacket.Body.Length);Check.Equal((byte)100,statePacket.Body[0]);
        Check.Equal(12345UL,BinaryPrimitives.ReadUInt64LittleEndian(statePacket.Body.AsSpan(1)));
        Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(statePacket.Body.AsSpan(13)));
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(statePacket.Body.AsSpan(17)));
        var empty=new byte[261];empty[139]=1;empty[195]=1;
        Check.Bytes(empty,(await f.Read(0,35,10)).Body);await f.Read(0,36,10);await f.Barrier(11);
        Check.Bytes(request,f.Executor.Commands.OfType<LocalDungeonPlayResultCommand>().Single().CompleteBody.ToArray());
        Check.True(f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
        await f.Send(46,request,10);await f.Barrier(12);
        Check.Equal(3,f.Executor.Commands.Count);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
    private static async Task RetiredCards()
    {
        await using var f=await Network.Create();
        f.Executor.Respond=(_,context)=>new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.RetiredWindow,
            context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalDungeonState>()!,
            context.Snapshot.Get<LocalDungeonSettlementState>(),context.Snapshot.Get<LocalAssetsSnapshot>(),Reason:"Qualified owner retired this no-card window");
        foreach(ushort opcode in new ushort[]{69,70,69,70}){await f.Send(opcode,[],20);await f.Barrier(21);}
        Check.Equal(2,f.Executor.Commands.OfType<LocalDungeonCardScrollCommand>().Count());
        Check.Equal(2,f.Executor.Commands.OfType<LocalDungeonCardLayoutCommand>().Count());
        Check.Equal(1,f.Server.ActiveConnections);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
    private static async Task DeferredLoad()
    {
        await using var f=await Network.Create(loading:true);
        f.Executor.Respond=(command,context)=>
        {
            var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var run=context.Snapshot.Get<LocalDungeonState>()!;
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var pending=context.Snapshot.Get<LocalDungeonPendingConfirmationState>()??LocalDungeonPendingConfirmationState.Empty;
            var state=context.Snapshot.Get<LocalDungeonSettlementState>()!;
            if(command is LocalDungeonLoadedCommand)
                return new LocalDungeonOutcome(LocalDungeonStatus.Loaded,a,run with {Phase=LocalDungeonPhase.Ready},Apply:true);
            if(command is LocalDungeonBossConfirmationCommand boss)
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.PendingConfirmation,a,run,state,assets,Apply:true)
                    {ConfirmationActor=boss.Actor,PendingConfirmation=new(a.OwnerGuid,a.Epoch,a.Selected!.Id,run.RunId,0,0,1001,run.Definition!.ResourceHash,0,
                        [new(boss.Actor,boss.CompleteBody){Sequence=boss.Sequence}])};
            if(command is LocalDungeonPlayResultCommand play)
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ResultDeferred,a,run,state,assets,Apply:true)
                    {PendingConfirmation=pending with {WeiyangResult=play}};
            if(command is LocalDungeonTryConfirmPendingCommand)
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Entered,a,run,new(a.OwnerGuid,a.Epoch,a.Selected!.Id,run.RunId,402),assets,Apply:true)
                    {PendingConfirmation=pending with {Confirmations=[]}};
            Check.True(command is LocalDungeonDrainWeiyangResultCommand);Check.True(run.Phase==LocalDungeonPhase.Ready);
            return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.WeiyangCompleted,a,run,state with {ResultSent=true},assets,Apply:true)
                {NoResultRankPoint=pending.WeiyangResult!.RankPoint,PendingConfirmation=LocalDungeonPendingConfirmationState.Empty};
        };
        var bossBody=new byte[39];bossBody[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(bossBody.AsSpan(2),402);
        await f.Send(117,bossBody,61);Check.Bytes([1,0,0x92,1],(await f.Read(0,115,61)).Body);
        var body=new byte[42];body[10]=87;await f.Send(46,body,62);await f.Barrier(63);
        Check.True(!f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
        await f.Send(37,[],64);Check.Bytes(LocalEntryPackets.Ack(),(await f.Read(1,37,64)).Body);
        Check.Bytes([1,1,0x92,1],(await f.Read(0,115,61)).Body);await f.Read(0,31,61);
        Check.Equal((byte)87,(await f.Read(0,34,62)).Body[6]);await f.Read(0,37,62);await f.Read(0,35,62);await f.Read(0,36,62);
        await f.Barrier(65);Check.True(f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
        await f.Send(37,[],66);await f.Read(1,37,66);await f.Barrier(67);
        Check.Equal(1,f.Executor.Commands.OfType<LocalDungeonDrainWeiyangResultCommand>().Count());
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
    private static async Task Exit()
    {
        foreach(bool channel in new[]{false,true})
        foreach(byte option in new byte[]{0,1,3})
        {
            await using var f=await Network.Create(channel);
            f.Executor.Respond=(command,context)=>
            {
                var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var run=context.Snapshot.Get<LocalDungeonState>()!;
                var request=(LocalDungeonSettlementExitCommand)command;var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var state=new LocalDungeonSettlementState(a.OwnerGuid,a.Epoch,a.Selected!.Id,run.RunId,402,ResultSent:true)
                    {ExitOption=request.Option,ExitBody=Convert.ToBase64String(request.CompleteBody.AsSpan()),WeiyangExit=true};
                // Game clears the recovery barrier for retry/select-next; only the
                // returning option3 keeps it pending for the native C35.
                var returned=new LocalRevivalOutcome(LocalRevivalStatus.Returned,a,assets,LocalDungeonState.Empty,Apply:true)
                    {Recovery=channel&&option==3?new(a.OwnerGuid,a.Epoch,a.Selected.Id,run.RunId){WeiyangChannel=true}:null};
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,a,LocalDungeonState.Empty,state,assets,Apply:true){Return=returned};
            };
            byte[] request=[1,option,1];await f.Send(72,request,30);
            if(option==0)await f.Read(0,36,30);
            Check.Bytes([1,1,option],(await f.Read(1,72,30)).Body);
            var area=await f.Read(0,23,30);Check.Equal(13,area.Body.Length);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(area.Body));
            Check.Equal(channel?126U:125U,BinaryPrimitives.ReadUInt32LittleEndian(area.Body.AsSpan(2)));Check.Equal(channel?(byte)2:(byte)1,area.Body[6]);
            var town=await f.Read(0,24,30);Check.Equal(12,town.Body.Length);await f.Barrier(31);
            Check.Equal(LocalDungeonState.Empty,f.Owner.Snapshot.Get<LocalDungeonState>()!);
            Check.True(f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.WeiyangExit);
            Check.Bytes(request,((LocalDungeonSettlementExitCommand)f.Executor.Commands.Single()).CompleteBody.ToArray());
            if(channel&&option==3)
            {
                f.Executor.Respond=(command,context)=>
                {
                    Check.True(command is LocalTownRecoveryConfirmedCommand);
                    Check.True(context.Snapshot.Get<LocalTownRecovery>()!.Current(context.Snapshot.Get<LocalAccountSnapshot>()!));
                    return new LocalTownRecoveryOutcome(context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalAssetsSnapshot>(),true);
                };
                await f.Send(35,[88,2,44,1,5,100,0],34);
                var restoration=new List<WirePacket>();
                do{restoration.Add(await f.Receive());Check.True(restoration.Count<80);}while(restoration[^1].Opcode!=120);
                Check.True(restoration.All(p=>p.Class==0&&p.Sequence==34));
                Check.Equal((ushort)2,restoration[0].Opcode);Check.True(restoration.Any(p=>p.Opcode==19));
                Check.Equal(LocalTownRecovery.Empty,f.Owner.Snapshot.Get<LocalTownRecovery>()!);
                Check.Equal(LocalEntryPhase.Selected,f.Owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
                Check.Equal((ushort)1,f.Owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Town);
                await f.Barrier(35);
            }
            f.Executor.Respond=(_,context)=>new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitConfirmed,
                context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalDungeonState>()!,
                context.Snapshot.Get<LocalDungeonSettlementState>(),context.Snapshot.Get<LocalAssetsSnapshot>());
            await f.Send(72,[1,3,1],32);await f.Barrier(33);
        }
    }
    private static async Task RefusedExit()
    {
        await using(var f=await Network.Create())
        {
            bool retired=false;
            f.Executor.Respond=(_,context)=>
            {
                var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var run=context.Snapshot.Get<LocalDungeonState>()!;
                var state=retired?new LocalDungeonSettlementState(a.OwnerGuid,a.Epoch,a.Selected!.Id,run.RunId,402)
                    {WeiyangExit=true,ExitOption=3}:null;
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,a,
                    retired?LocalDungeonState.Empty:run,state,Reason:"No matching committed exit qualification");
            };
            foreach(bool priorExit in new[]{false,true})
            {
                retired=priorExit;await f.Send(72,[1,3,1],40);Check.Bytes([0,4,0,0],(await f.Read(1,72,40)).Body);await f.Barrier(41);
                Check.True(f.Owner.Snapshot.Get<LocalDungeonState>()!.WeiyangEntry is not null);
            }
            Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
        await using(var f=await Network.Create())
        {
            f.Executor.Respond=(_,context)=>new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.LeaseLost,
                context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalDungeonState>()!,null,Reason:"Retired owner");
            await f.Send(72,[1,3,1],42);await f.ClosedWithoutReply();
        }
    }
    private sealed record Boot:SessionCommand;
    private sealed record Bootstrap(ImmutableArray<IModuleState> StateChanges):IModuleOutcome{public string Status=>"Boot";}
    private sealed class Executor:ICommandExecutor
    {
        public bool Channel;
        public bool Loading;
        public ConcurrentQueue<SessionCommand> Commands {get;}=new();
        public Func<SessionCommand,CommandContext,IModuleOutcome> Respond=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Boot){Commands.Enqueue(command);return ValueTask.FromResult(new CommandEffect("SyntheticCommittedOutcome",Respond(command,context)));}
            var stats=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance",
                "dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed",
                "attack_speed","cast_speed","hit_recovery","jump_power","weight"}.ToImmutableDictionary(k=>k,_=>1L);
            var character=new LocalCharacter(1,0,"未央",0,100,0,0,new(stats),125,1,500,330,0,0,new('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Experience=12345,Sp=7,Tp=2,Hp=100,Fatigue=99}}};
            if(Channel)character=character with {Town=1,Area=0};
            var account=new LocalAccountSnapshot("local",context.SessionId,1,Channel?LocalEntryPhase.Selected:LocalEntryPhase.TownReady,[character],character);
            var assets=new LocalAssetsSnapshot(context.SessionId,1,1,0,[]);
            var room=new LocalDungeonRoom(0,0,1001,[new(2001,100,3)]);
            var definition=new LocalDungeonDefinition(400000187,100,0,0,0,room){DisableClearReward=true};
            var source=new LocalWeiyangDungeonSource("synthetic.dgn",new('A',64));var runId=Guid.NewGuid();
            var item=new LocalWeiyangCompassTemplate(490015175,definition.Id,1,0,1,[],source);
            var dungeon=new LocalWeiyangDungeonResource(definition.Id,"miang devil palace",100,100,0,1,1,1,0,1,true,[],
                ImmutableDictionary<string,int>.Empty,ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],source,new('A',64));
            var resources=new LocalWeiyangRunResources(new('A',64),item,new(1,0,0,0,[],[item],[],source,source),dungeon,[]);
            var plan=new LocalWeiyangRunPlan("synthetic",runId,123,resources,item,new(0,[]),definition,[],[],new('A',64));
            var compass=new LocalItemAsset(Guid.NewGuid(),new(490015175,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,definition.Id)},1,48,0,
                new(0,0){WeiyangCompass=new()},ImmutableArray.Create(new byte[119]),[]);
            var run=new LocalDungeonState(account.OwnerGuid,1,1,Loading?LocalDungeonPhase.Loading:LocalDungeonPhase.Ready,246,[],definition,123)
                {RunId=runId,Room=room,DungeonCleared=true,ClearElapsedMilliseconds=123456,
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),WeiyangEntry=new(plan,compass,0,DateTimeOffset.UnixEpoch,"synthetic")};
            return ValueTask.FromResult(new CommandEffect("Boot",new Bootstrap(Channel
                ?[account,assets,run,LocalDungeonSettlementState.Empty,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69}]
                :[account,assets,run,LocalDungeonSettlementState.Empty,new LocalChannelState(LocalChannelKind.Town)])));
        }
    }
    private sealed class Lifecycle(Channel<GameSession> ready):IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new Boot(),token);await ready.Writer.WriteAsync(context.Session,token);}
        public ValueTask ClosedAsync(TransportKind transport,GameSession owner)=>ValueTask.CompletedTask;
    }
    private sealed class Echo:IFrameHandler
    {public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t){await c.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,120,p.Sequence,[42]),t);return new("Echo");}}
    // Synthetic completed-position outcome isolates the real Host recovery wrapper;
    // position acceptance and durable recovery are covered by their Game cases.
    private sealed class ChannelPosition:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t)
        {LocalEntryPackets.ReadPositionRequest(p.Body);return ValueTask.FromResult(new RouteResult("LocalEntrySpecialLobbyMovement"));}
    }
    private sealed class EmptyQuests:ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>null;
        public ImmutableArray<LocalQuestDefinition> All=>[];
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private sealed class LoadRoom:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t)
        {
            await c.Session.SubmitAsync(new LocalDungeonLoadedCommand(),t);
            await c.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,37,p.Sequence,LocalEntryPackets.Ack()),t);
            return new("LocalDungeonLoaded");
        }
    }
    private sealed class Network:IAsyncDisposable
    {
        public Executor Executor=new();public MemorySink Sink=new();public TcpServer Server=null!;public GameSession Owner=null!;private Socket socket=null!;
        private readonly CancellationTokenSource deadline=new(TimeSpan.FromSeconds(20));
        public static async Task<Network> Create(bool channel=false,bool loading=false)
        {
            var f=new Network();var ready=Channel.CreateBounded<GameSession>(1);
            f.Executor.Channel=channel;f.Executor.Loading=loading;
            f.Server=new(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[69]=0},MaximumConnections=1,ReceiveQueueCapacity=4,SendQueueCapacity=8},
                new RouteRegistry(LocalRevivalModule.Routes(LocalDungeonCombatModule.Routes(LocalDungeonSettlementModule.Routes([
                    new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Echo()),
                    new(new(TransportKind.Game,PacketDirection.ClientToServer,1,35),new ChannelPosition()),
                    new(new(TransportKind.Game,PacketDirection.ClientToServer,1,37),new LoadRoom())]),new EmptyQuests()))),
                f.Sink,NullLogger.Instance,()=>new GameSession(8,f.Executor),new Lifecycle(ready),nativePartyNotices:true);
            try{await f.Server.StartAsync();f.socket=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);await f.socket.ConnectAsync(IPAddress.Loopback,f.Server.GameChannelPort(channel?69:19),f.deadline.Token);f.Owner=await ready.Reader.ReadAsync(f.deadline.Token);return f;}
            catch{await f.DisposeAsync();throw;}
        }
        public async Task Send(ushort op,byte[] body,ushort sequence)
        {var bytes=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,body);int at=0;while(at<bytes.Length)at+=await socket.SendAsync(bytes.AsMemory(at),SocketFlags.None,deadline.Token);}
        public async Task<WirePacket> Read(byte cls,ushort opcode,ushort sequence)
        {
            var packet=await Receive();Check.Equal(cls,packet.Class);Check.Equal(opcode,packet.Opcode);Check.Equal(sequence,packet.Sequence);return packet;
        }
        public async Task<WirePacket> Receive()
        {
            var header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
            Check.True(length>=16&&length<=WireRules.MaximumFrameBytes);var bytes=new byte[length];header.CopyTo(bytes,0);await Exact(bytes.AsMemory(16));
            var packet=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            return packet;
        }
        private async Task Exact(Memory<byte> bytes){int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,deadline.Token);if(n==0)throw new EndOfStreamException(string.Join("; ",Sink.Traces.Where(t=>t.Outcome=="ConnectionFailure").Select(t=>t.Detail)));at+=n;}}
        public async Task Barrier(ushort sequence){await Send(120,[],sequence);Check.Bytes([42],(await Read(1,120,sequence)).Body);}
        public async Task ClosedWithoutReply(){var bytes=new byte[1];Check.Equal(0,await socket.ReceiveAsync(bytes,SocketFlags.None,deadline.Token));}
        public async ValueTask DisposeAsync(){socket?.Dispose();if(Server is not null)await Server.DisposeAsync();deadline.Dispose();if(Owner is not null)Check.True(Owner.Completion.IsCompleted);}
    }
}
