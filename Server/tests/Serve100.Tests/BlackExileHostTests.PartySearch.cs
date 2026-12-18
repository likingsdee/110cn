using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class BlackExileHostTests
{
    private static async Task OrdinaryPartySearch()
    {
        var store=new LocalPartyDungeonCoordinatorTests.MemoryStore();
        await using var world=new LocalPartyWorld();
        var viewer=await LocalPartyDungeonCoordinatorTests.Player.Create(58,store,19,inner=>new MenuAuthority(store,inner));
        var leader=await LocalPartyDungeonCoordinatorTests.Player.Create(2,store,19);
        var other=await LocalPartyDungeonCoordinatorTests.Player.Create(3,store,20);
        await using var a=viewer.Session;await using var b=leader.Session;await using var c=other.Session;
        await WirePlayer(leader,store);
        var settings=LocalPartyPreferences.Default with {TitleBytes="local"u8.ToArray().ToImmutableArray(),Capacity=1,Dungeon=200};
        Check.True((await world.SetAsync(other.Identity,settings)).Accepted);
        var created=await world.SetAsync(leader.Identity,settings);
        Check.True(created.Accepted);
        var sent=new List<WirePacket>();Func<bool>? guard=null;
        ValueTask Send(byte[] frame,CancellationToken token)
        {sent.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        var context=new RouteContext(a,Send,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=19,NativePartyNotices=true,NativeChannelInformation=true,
                TrySendBatch=(frames,current)=>{guard=current;if(!current())return false;foreach(var frame in frames)Send(frame,default);return true;}};
        var module=new LocalPartyModule(world);
        byte[] request=new byte[62];request[0]=58;request[2]=1;request.AsSpan(11,4).Fill(255);
        request[17]=19;request[19]=58;request[24]=1;request[29]=7;
        await Query(true,1);
        var listing=sent.Single(p=>p.Opcode==9).Body;
        Check.Equal(created.Roster!.Id,BinaryPrimitives.ReadUInt16LittleEndian(listing.AsSpan(4)));
        Check.Equal((byte)19,listing[7]);Check.Bytes("local"u8.ToArray(),listing[18..23]);
        request[27]=1;await Query(true,0);request[27]=0;
        request[17]=20;await Query(false);request[17]=19;
        request[19]=2;await Query(false);request[19]=58;
        request[28]=7;await Query(false);request[28]=0;
        request[26]=1;await Query(true,1);
        var own=await world.SetAsync(viewer.Identity,settings with {Dungeon=100});
        Check.True(own.Accepted);
        request[24]=4;await Query(true,2,1);
        Check.Equal(own.Roster!.Id,BinaryPrimitives.ReadUInt16LittleEndian(sent.Single(p=>p.Opcode==9).Body.AsSpan(4)));
        request[25]=1;await Query(true,2,1);
        Check.Equal(created.Roster.Id,BinaryPrimitives.ReadUInt16LittleEndian(sent.Single(p=>p.Opcode==9).Body.AsSpan(4)));
        await world.LeaveAsync(viewer.Identity);
        await Query(true,1);
        var queued=guard!;
        var membership=leader.Identity;
        await world.LeaveAsync(membership);Check.True(!queued());
        await Query(true,0);queued=guard!;
        var selection=viewer.Session.Snapshot.Get<LocalChannelState>()!;
        await viewer.Publish(selection with {SelectionGeneration=selection.SelectionGeneration+1});
        Check.True(!queued());
        Check.True(world.For(viewer.Identity) is null);

        await using var server=new TcpServer(new ServerOptions{ChannelPort=0,GamePort=0},new RouteRegistry([]),
            new MemorySink(),NullLogger.Instance,()=>viewer.Session,nativePartyNotices:true,nativeChannelInformation:true,partyWorld:world);
        await server.StartAsync();using var client=await Connect(server.GamePort);
        request[24]=1;request[25]=0;request[26]=0;request[27]=1;
        await LocalEntryTests.Send(client,1396,request,76);
        var ack=await Until(client,1,1396);Check.Equal((ushort)76,ack.Sequence);Check.Bytes([1],ack.Body);
        Check.Bytes([0,0,0,0],(await Until(client,0,9)).Body);
        await server.StopAsync();

        async Task Query(bool accepted,ushort count=0,int? foreignLeaders=null)
        {
            sent.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1396,60,request),
                TransportKind.Game,PacketDirection.ClientToServer);
            await module.HandleAsync(packet,null,context,default);
            var ack=sent.Single(p=>p.Class==1&&p.Opcode==1396);
            Check.Equal((ushort)60,ack.Sequence);Check.Bytes(accepted?[1]:[0,0,0,0],ack.Body);
            Check.Equal(accepted?1:0,sent.Count(p=>p.Opcode==9));
            if(!accepted)return;
            var body=sent.Single(p=>p.Opcode==9).Body;
            Check.Equal(count,BinaryPrimitives.ReadUInt16LittleEndian(body));
            Check.Equal((ushort)(count==0?0:1),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)));
            Check.Equal(foreignLeaders??count,sent.Count(p=>p.Opcode==2));
            Check.True(!sent.Any(p=>p.Opcode==11));
        }
    }

    private static async Task PartySearch(ushort channelId)
    {
        var store=new LocalPartyDungeonCoordinatorTests.MemoryStore();
        await using var world=new LocalPartyWorld();
        var a=await LocalPartyDungeonCoordinatorTests.Player.Create(1,store,channelId,inner=>new MenuAuthority(store,inner));
        var b=await LocalPartyDungeonCoordinatorTests.Player.Create(2,store,channelId,inner=>new MenuAuthority(store,inner));
        await using var first=a.Session;await using var second=b.Session;
        var definition=LocalSpecialChannelRules.Find(channelId)!;
        foreach(var player in new[]{a,b})
        {
            await WirePlayer(player,store);
            await player.Change(character=>character with {Gameplay=character.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(definition.RequiredQuest,1)}}},store);
            var account=player.Account with {Phase=LocalEntryPhase.Selected};
            store.Accounts[account.Account]=new(account,store.Accounts[account.Account].Assets);
            await player.Publish(account,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(definition.Town,1,680,130,5))
                {SpecialChannelId=channelId,SelectionGeneration=1});
        }
        var sent=new List<WirePacket>();Func<bool>? queuedGuard=null;RouteContext[] peers=[];
        ValueTask Send(byte[] frame,CancellationToken token)
        {sent.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        var source=new RouteContext(a.Session,Send,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channelId,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers,
                TrySendBatch=(frames,guard)=>{queuedGuard=guard;if(!guard())return false;foreach(var frame in frames)Send(frame,default);return true;}};
        var target=new RouteContext(b.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channelId,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers};
        peers=[source,target];var module=new LocalPartyModule(world);
        byte type=channelId==73?(byte)8:(byte)7;
        var create=new PacketWriter().U8(0).U8(0).Block("search-me"u8).U8(4).U32(0).U8(5).U16(0).U8(0).U8(type).U16(0).U8(7).Bytes();
        await module.HandleAsync(Packet(12,create),null,target,default);
        var roster=world.For(b.Identity)!;Check.True(roster is not null);
        var originalA=a.Account;var originalB=b.Account;
        var request=new byte[62];request[0]=1;request[2]=1;request.AsSpan(11,4).Fill(255);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(17),channelId);request[19]=1;
        request[24]=1;request[26]=1;request[27]=1;request[28]=type;request[29]=7;
        var query=Packet(1396,request);Check.True(module.Handles(query),"Missing native C1396 party search route");
        await Search(1,1);
        var row=sent.Single(p=>p.Opcode==9).Body;
        Check.Equal(roster!.Id,BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(4)));
        Check.Equal(83,row.Length);Check.Bytes("search-me"u8.ToArray(),row[18..27]);
        Check.Equal((byte)7,row[50]);Check.Equal((byte)1,row[53]);
        Check.Equal(b.Identity.Character,BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(55)));
        Check.True(world.For(a.Identity) is null,"Search must not join its viewer");
        var guard=queuedGuard!;
        request[30]=(byte)'z';await Search(0,0);request[30]=0;
        request[22]=1;await Search(0,1);request[22]=0;
        request[0]=2;await SearchRejected();request[0]=1;
        request[17]=(byte)(channelId==73?72:73);await SearchRejected();request[17]=(byte)channelId;
        request[28]=(byte)(type==8?7:8);await SearchRejected();request[28]=type;
        request[29]=0;await Search(0,0);request[29]=7;
        var roles=await world.SetAsync(b.Identity,roster.Settings with {OptionsRaw=4});Check.True(roles.Accepted);
        request[29]=1;await Search(0,0);request[29]=4;await Search(1,1);request[29]=7;
        await world.SetAsync(b.Identity,roster.Settings);
        Check.True(!module.Handles(Packet(1396,[1,0,2])));
        foreach(var malformed in new[]{request[..61],request.Concat(new byte[1]).ToArray()})
        {
            bool rejected=false;
            try{await module.HandleAsync(Packet(1396,malformed),null,source,default);}
            catch(ProtocolException){rejected=true;}
            Check.True(rejected,"Truncated/extended search must be a protocol error");
        }
        var viewerLobby=a.Session.Snapshot.Get<LocalChannelState>()!;
        await a.Publish(viewerLobby with {Ready=false});await SearchRejected();await a.Publish(viewerLobby);
        await Search(1,1);guard=queuedGuard!;
        var lobby=b.Session.Snapshot.Get<LocalChannelState>()!;
        await b.Publish(lobby with {Ready=false});Check.True(!guard());await Search(0,0);
        await b.Publish(lobby);await Search(1,1);guard=queuedGuard!;
        await world.LeaveAsync(b.Identity);Check.True(!guard());await Search(0,0);
        Check.True(ReferenceEquals(originalA,a.Account)&&ReferenceEquals(originalB,b.Account));

        // Thirty rows cover three native pages. Exercise the real TCP pump's
        // 32-frame bound, total-page header and out-of-range page recovery.
        var extras=new List<GameSession>();
        try
        {
            await world.SetAsync(b.Identity,roster.Settings);
            for(int index=3;index<=33;index++)
            {
                var player=await LocalPartyDungeonCoordinatorTests.Player.Create(index,store,channelId);
                extras.Add(player.Session);
                await WirePlayer(player,store);
                await player.Change(character=>character with {Gameplay=character.Gameplay with
                    {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(definition.RequiredQuest,1)}}},store);
                var account=player.Account with {Phase=LocalEntryPhase.Selected};
                await player.Publish(account,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(definition.Town,2,680,130,5))
                    {SpecialChannelId=channelId,SelectionGeneration=1});
                Check.True((await world.SetAsync(player.Identity,roster.Settings)).Accepted);
            }
            await Search(30,4);request[22]=1;await Search(22,4);request[22]=3;await Search(2,4);
            request[22]=4;await Search(0,4);request[22]=0;
            var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){{channelId,0}},SendQueueCapacity=4};
            await using var server=new TcpServer(options,new RouteRegistry([]),new MemorySink(),NullLogger.Instance,
                ()=>a.Session,nativePartyNotices:true,nativeChannelInformation:true,partyWorld:world);
            await server.StartAsync();using Socket client=await Connect(server.GameChannelPort(channelId));
            await LocalEntryTests.Send(client,1396,request,123);
            var ack=await Until(client,1,1396);Check.Equal((ushort)123,ack.Sequence);Check.Bytes([1],ack.Body);
            var listing=await Until(client,0,9);
            Check.Bytes([30,0,4,0],listing.Body[..4]);ValidateRows(listing.Body,30);
            await server.StopAsync();
        }
        finally{foreach(var session in extras)await session.DisposeAsync();}

        async Task Search(ushort count,ushort pages)
        {
            sent.Clear();await module.HandleAsync(Packet(1396,request),null,source,default);
            Check.Bytes([1],sent.Single(p=>p.Class==1&&p.Opcode==1396).Body);
            var body=sent.Single(p=>p.Class==0&&p.Opcode==9).Body;
            Check.Equal(count,BinaryPrimitives.ReadUInt16LittleEndian(body));
            Check.Equal(pages,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)));
            ValidateRows(body,count);
            Check.True(!sent.Any(p=>p.Opcode==11),"Search must not install foreign party transports");
        }
        void ValidateRows(byte[] body,int count)
        {
            int offset=4;var ids=new HashSet<ushort>();
            for(int index=0;index<count;index++)
            {
                Check.True(ids.Add(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset))));
                Check.Equal((byte)0,body[offset+2]);Check.Equal((byte)channelId,body[offset+3]);
                Check.Equal((byte)0,body[offset+5]);Check.Equal((byte)0,body[offset+9]);
                int title=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+10)));
                Check.Equal(type,body[offset+24+title]);
                int members=body[offset+40+title];Check.True(members is >=1 and <=4);
                Check.True(members<=body[offset+15+title]);
                offset+=70+title+13*(members-1);
            }
            Check.Equal(body.Length,offset);
        }
        async Task SearchRejected()
        {
            sent.Clear();await module.HandleAsync(Packet(1396,request),null,source,default);
            Check.Bytes([0,0,0,0],sent.Single(p=>p.Class==1&&p.Opcode==1396).Body);
            Check.True(!sent.Any(p=>p.Opcode==9));
        }
        static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,17,body),TransportKind.Game,PacketDirection.ClientToServer);
    }
}
