using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidRecruitRouteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid recruit C10 routes to its real session and retains dedicated rejection grammar",Apply);
        yield return("Raid recruit C11 routes selected applicant to its real session without generic success",Approve);
        yield return("Raid party automatic C11 kind0 uses separate existing-party command and variant0 refusal",AutoConfirm);
        yield return("Raid recruit malformed requests never reach the business owner",Malformed);
        yield return("Raid shared C10 non-recruit kinds remain silent without entering the raid owner",OtherKinds);
        yield return("Raid start without a shared membership reports current readiness privately",UnjoinedStart);
        yield return("Raid waiting C659 and modify C662 routes enforce wire grammar and reply contracts",WaitingAndModifyRoutes);
    }
    private sealed class Catalog:ILocalRaidLobbyCatalog
    {public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[];public LocalRaidLobbyDefinition? Get(byte type)=>null;}
    private sealed class Lifecycle:IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class Reject(string reason="Synthetic Host adapter refusal"):ICommandExecutor
    {
        public SessionCommand? Seen;
        public Guid Owner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            Seen=command;Owner=context.SessionId;
            return ValueTask.FromResult(new CommandEffect("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Rejected,
                LocalAccountSnapshot.Empty(context.SessionId,"cloud:201"),null,Reason:reason)));
        }
    }
    private static Task Apply()=>Route(10,Convert.FromHexString("34120AEFCDAB89DCFE00000000"));
    private static Task Approve()=>Route(11,Convert.FromHexString("78560A00000000"));
    private static Task AutoConfirm()=>Route(11,Convert.FromHexString("78560000000000"),auto:true);
    private static async Task UnjoinedStart()
    {
        var frames=new List<WirePacket>();
        var handler=LocalRaidModule.Routes([]).Single(pair=>pair.Key.Opcode==658).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,658,31,[]),TransportKind.Game,PacketDirection.ClientToServer);
        foreach(var (reason,message) in new[]{
            ("Raid command requires the qualified current character in its ready lobby","暂时无法开始攻坚，请确认已在对应频道加入攻坚队，并已进入等待区。"),
            ("Raid stage admission is not yet available","当前攻坚队仅支持招募，暂时无法开始攻坚。")})
        {
            frames.Clear();var executor=new Reject(reason);await using var session=new GameSession(4,executor);
            var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask);
            await handler.HandleAsync(packet,context,default);
            Check.True(executor.Seen is LocalRaidStartCommand);
            Check.True(frames.Select(frame=>(frame.Class,frame.Opcode,frame.Sequence)).SequenceEqual(new[]{((byte)1,(ushort)658,(ushort)31),((byte)0,(ushort)488,(ushort)31)}));
            Check.Bytes(LocalRaidPackets.StartRejected(0),frames[0].Body);
            Check.Bytes(LocalServerNoticePackets.Announcement(message),frames[1].Body);
        }
    }
    private static async Task Route(ushort opcode,byte[] body,bool auto=false)
    {
        await using var players=new LocalPlayerConnections(4);
        await using var recruiting=new LocalRaidRecruiting(new Catalog(),players,4);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new Lifecycle());
        var executor=new Reject();await using var session=new GameSession(4,executor);
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
        var handler=LocalRaidModule.Routes([],delivery).SingleOrDefault(pair=>pair.Key==key).Value;
        Check.True(handler is not null,"Real raid recruit route is absent for C"+opcode);
        var replies=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){AuthenticatedAccount="cloud:201",ChannelId=50,NativeChannelInformation=true};
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),TransportKind.Game,PacketDirection.ClientToServer);
        await handler!.HandleAsync(packet,context,default);
        Check.Equal(session.Id,executor.Owner);
        if(opcode==10)
        {
            Check.True(executor.Seen is LocalRaidApplyCommand {TargetLeaderUid:0x1234,SummaryRaw:0x89ABCDEF,AuxiliaryRaw:0xFEDC});
        }
        else if(auto)Check.True(executor.Seen is LocalRaidPartyAutoConfirmCommand {TargetUid:0x5678});
        else Check.True(executor.Seen is LocalRaidApproveCommand {ApplicantUid:0x5678});
        var ack=replies.Single(reply=>reply.Class==1&&reply.Opcode==opcode);
        Check.Equal((ushort)123,ack.Sequence);Check.Bytes([0,0,0,auto?(byte)0:(byte)10],ack.Body);
        Check.True(!replies.Any(reply=>reply.Class==0&&reply.Opcode is 7 or 578),"Refused owner must not project a request or membership");
    }
    private static async Task Malformed()
    {
        await using var players=new LocalPlayerConnections(4);
        await using var recruiting=new LocalRaidRecruiting(new Catalog(),players,4);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new Lifecycle());
        var executor=new Reject();await using var session=new GameSession(4,executor);int sent=0;
        var context=new RouteContext(session,(_,_)=>{sent++;return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        foreach(ushort opcode in new ushort[]{10,11})
        {
            var handler=LocalRaidModule.Routes([],delivery).SingleOrDefault(pair=>pair.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode)).Value;
            Check.True(handler is not null,"Real raid recruit route is absent for C"+opcode);
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,[0]),TransportKind.Game,PacketDirection.ClientToServer);
            await Check.ThrowsAsync<ProtocolException>(()=>handler!.HandleAsync(packet,context,default).AsTask());
        }
        var apply=LocalRaidModule.Routes([],delivery).Single(pair=>pair.Key.Opcode==10).Value;
        byte[] valid=Convert.FromHexString("34120AEFCDAB89DCFE00000000");
        var badTail=(byte[])valid.Clone();badTail[^1]=1;
        foreach(byte[] body in new[]{valid[..^1],[..valid,0],badTail})
        {
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,10,2,body),TransportKind.Game,PacketDirection.ClientToServer);
            await Check.ThrowsAsync<ProtocolException>(()=>apply.HandleAsync(packet,context,default).AsTask());
        }
        Check.True(executor.Seen is null);Check.Equal(0,sent);
    }
    private static async Task WaitingAndModifyRoutes()
    {
        var routes=LocalRaidModule.Routes([]).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
        Check.True(routes.ContainsKey(659)&&routes.ContainsKey(662));
        var executor=new Reject();
        await using var session=new GameSession(4,executor);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=50,NativeChannelInformation=true};

        foreach(byte[] badWaiting in new byte[][]{[],[0],[0,3,0]})
        {
            var malformed=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,659,10,badWaiting),TransportKind.Game,PacketDirection.ClientToServer);
            await Check.ThrowsAsync<ProtocolException>(()=>routes[659].HandleAsync(malformed,context,default).AsTask());
        }
        foreach(byte[] badModify in new byte[][]{[3,1,0,0,0],[3,1,0,0,0,82,5,0]})
        {
            var malformed=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,662,11,badModify),TransportKind.Game,PacketDirection.ClientToServer);
            await Check.ThrowsAsync<ProtocolException>(()=>routes[662].HandleAsync(malformed,context,default).AsTask());
        }
        Check.True(executor.Seen is null);Check.Equal(0,frames.Count);

        var waitingPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,659,21,[0,3]),TransportKind.Game,PacketDirection.ClientToServer);
        var waitingResult=await routes[659].HandleAsync(waitingPacket,context,default);
        Check.Equal("LocalRaidRejected",waitingResult.Outcome);
        Check.True(executor.Seen is LocalRaidWaitingCommand {ActionRaw:0,RaidType:3});
        Check.True(frames.Select(f=>(f.Class,f.Opcode,f.Sequence)).SequenceEqual(new[]{((byte)1,(ushort)659,(ushort)21),((byte)0,(ushort)488,(ushort)21)}));
        Check.Bytes(LocalRaidPackets.Rejected(0),frames[0].Body);
        Check.Bytes(LocalServerNoticePackets.Announcement("当前暂未开放攻坚待机登记，请直接创建或申请加入攻坚队。"),frames[1].Body);
        Check.True(!frames.Any(f=>f.Opcode==577));

        frames.Clear();executor.Seen=null;
        byte[] modifyBody=Convert.FromHexString("06030000004E455705");
        var modifyPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,662,22,modifyBody),TransportKind.Game,PacketDirection.ClientToServer);
        var modifyRefused=await routes[662].HandleAsync(modifyPacket,context,default);
        Check.Equal("LocalRaidRejected",modifyRefused.Outcome);
        Check.True(executor.Seen is LocalRaidModifyCommand {RaidType:6,RecruitRoles:5} cmd&&cmd.TitleBytes.AsSpan().SequenceEqual("NEW"u8));
        Check.Bytes(LocalRaidPackets.Rejected(0),frames[0].Body);

        var localStore=new SingleRaidLeaseStore();
        var localCatalog=new SingleRaidCatalog();
        await using var localSession=new GameSession(4,new LocalRaidExecutor(localStore,localCatalog,new SingleSeedExecutor()));
        var character=new LocalCharacter(101,0,"SOLO",2,100,0,0,new(ImmutableDictionary<string,long>.Empty),59,1,820,200,5,0,new('A',64))
        {Gameplay=new([],new(0,0,0,1,156,156,0,100,100),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true)};
        var account=new LocalAccountSnapshot("cloud:202",localSession.Id,1,LocalEntryPhase.TownReady,[character],character);
        localStore.Account=account;
        await localSession.SubmitAsync(new SingleSeed(account,new(LocalChannelKind.Prey,true,localCatalog.Rules.RecruitingPoint){SelectionGeneration=1}));
        var localCtx=new RouteContext(localSession,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=50,NativeChannelInformation=true};
        frames.Clear();
        var createPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,656,30,Convert.FromHexString("03040000005241494400000007")),TransportKind.Game,PacketDirection.ClientToServer);
        await routes[656].HandleAsync(createPacket,localCtx,default);
        frames.Clear();
        var localModify=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,662,31,Convert.FromHexString("03030000004E455705")),TransportKind.Game,PacketDirection.ClientToServer);
        var modifiedOutcome=await routes[662].HandleAsync(localModify,localCtx,default);
        Check.Equal("LocalRaidModified",modifiedOutcome.Outcome);
        Check.Bytes(LocalRaidPackets.Accepted(),frames.Single(f=>f.Class==1&&f.Opcode==662).Body);
        var metaNotice=frames.Single(f=>f.Class==0&&f.Opcode==578);
        Check.Equal(2U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(metaNotice.Body.AsSpan(4)));
        Check.True(frames.Any(f=>f.Class==0&&f.Opcode==577));
    }
    private sealed record SingleSeed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record SingleSeeded(SingleSeed Seed):IModuleOutcome {public string Status=>"Seed";public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];}
    private sealed class SingleSeedExecutor:ICommandExecutor {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext ctx,CancellationToken t)=>ValueTask.FromResult(new CommandEffect("Seed",new SingleSeeded((SingleSeed)c)));}
    private sealed class SingleRaidCatalog:ILocalRaidLobbyCatalog
    {
        public readonly LocalRaidLobbyDefinition Rules=new(3,50,95,8935,new(59,1,820,200,5),new(59,2,900,260,5),767,768,1,4,false,false,new('A',64));
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Rules];
        public LocalRaidLobbyDefinition? Get(byte type)=>type==3?Rules:null;
    }
    private sealed class SingleRaidLeaseStore:ILocalEntryStore
    {
        public LocalAccountSnapshot Account=null!;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>Task.FromResult(Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }
    private static async Task OtherKinds()
    {
        await using var players=new LocalPlayerConnections(4);
        await using var recruiting=new LocalRaidRecruiting(new Catalog(),players,4);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new Lifecycle());
        var executor=new Reject();await using var session=new GameSession(4,executor);int sent=0;
        var context=new RouteContext(session,(_,_)=>{sent++;return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalRaidModule.Routes([],delivery).Single(pair=>pair.Key.Opcode==10).Value;
        foreach(byte kind in new byte[]{0,255})
        {
            byte[] body=Convert.FromHexString("03000F00000000000000000000");body[2]=kind;
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,10,869,body),TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,context,default);
            Check.Equal("LocalRaidRecruitIgnored",result.Outcome);Check.True(result.Detail?.Contains($"kind={kind}",StringComparison.Ordinal)==true);
            Check.True(executor.Seen is null);Check.Equal(0,sent);Check.True(session.Snapshot.Active);
            Check.Equal(0L,session.Snapshot.ProcessedCommands);
        }
    }
}
