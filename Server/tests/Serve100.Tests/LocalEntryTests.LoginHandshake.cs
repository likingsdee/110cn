using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task NativeLoginTcpOrdering()
    {
        var store=new LoginHandshakeStore();TcpServer? server=null;
        using var module=new LocalEntryModule(store,[],()=>server!.GamePort);
        await using var tcp=new TcpServer(new(){ChannelPort=0,GamePort=0},new(module.Routes()),new MemorySink(),NullLogger.Instance,
            ()=>new GameSession(8,new LocalEntryExecutor(store,new SyntheticTemplates())),module,nativeChannelInformation:true);
        server=tcp;await tcp.StartAsync();using var socket=await Client(tcp.GamePort);
        await ReadExpected(socket,0,1,0);
        await Send(socket,1,[7,8,9],81);
        var login=await ReadExpected(socket,1,1,81);Check.Bytes(LocalEntryPackets.Login((uint)tcp.GamePort),login.Body);
        await Send(socket,1715,new byte[17],82);Check.Bytes([1,0,0,0,0],(await ReadExpected(socket,1,1715,82)).Body);
        Check.Equal(1,store.Logins);
    }
    private static async Task NativeLoginRequestOrdering()
    {
        var store=new LoginHandshakeStore();
        await using var session=new GameSession(8,new LocalEntryExecutor(store,new SyntheticTemplates()));
        using var module=new LocalEntryModule(store,[],()=>10019);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
            {NativeChannelInformation=true,NativePeerKey=12345};
        await module.OpenedAsync(TransportKind.Game,context,default);
        Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Class);Check.Equal((ushort)1,frames[0].Opcode);
        var initial=session.Snapshot.Get<LocalAccountSnapshot>()!;
        // An independent synthetic legacy login body cannot override the transport identity.
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1,81,[7,8,9]),TransportKind.Game,PacketDirection.ClientToServer);
        var handler=module.Routes().Single(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,1)).Value;
        var result=await handler.HandleAsync(request,context,default);
        Check.Equal("LocalLoginHandshakeAcknowledged",result.Outcome);
        Check.Equal(2,frames.Count);Check.Equal((byte)1,frames[1].Class);Check.Equal((ushort)1,frames[1].Opcode);Check.Equal((ushort)81,frames[1].Sequence);
        Check.Bytes(LocalEntryPackets.Login(10019,1,12345),frames[1].Body);
        Check.Equal(1,store.Logins);Check.True(store.Reads>0);Check.True(ReferenceEquals(initial,session.Snapshot.Get<LocalAccountSnapshot>()));
        await handler.HandleAsync(request,context,default);
        Check.Equal(3,frames.Count);Check.Bytes(frames[1].Body,frames[2].Body);Check.Equal(1,store.Logins);
        foreach(byte[] invalid in new[]{Array.Empty<byte>(),new byte[4097]})
        {
            var malformed=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1,82,invalid),TransportKind.Game,PacketDirection.ClientToServer);
            await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(malformed,context,default));
            Check.Equal(3,frames.Count);
        }
        store.Retired=true;
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(request,context,default));
        Check.Equal(3,frames.Count);Check.Equal(1,store.Logins);
        await module.ClosedAsync(TransportKind.Game,session);
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(request,context,default));
        Check.Equal(3,frames.Count);
    }
    private sealed class LoginHandshakeStore:ILocalEntryStore
    {
        public LocalAccountSnapshot Account=null!;public int Logins,Reads;public bool Retired;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {Reads++;if(Retired)throw new LocalEntryLeaseException();return Task.FromResult(Account);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)
        {Logins++;return ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,new(LocalAccountSnapshot.LocalAccount,owner,1,LocalEntryPhase.Authenticated,[],null)));}
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new InvalidOperationException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool release,CancellationToken token)=>throw new InvalidOperationException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        private sealed class Write(LoginHandshakeStore store,LocalAccountSnapshot proposed):IPreparedLocalEntryWrite
        {public LocalAccountSnapshot Proposed=>proposed;public void Commit()=>store.Account=proposed;public void Dispose(){}}
    }
}
