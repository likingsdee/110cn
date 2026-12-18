using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAuctionHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction notice distinguishes town readiness from an active player trade",EligibilityNotice);
        yield return("Auction name search narrows the book for one template and preserves multi-key and category searches",SearchScope);
        yield return("Auction expiry skips blocked mailboxes and rotates bounded batches without starving later sellers",ExpiryFairness);
        yield return("Auction 110CN C186 and C187 accept default RawTail48 02-00x6 filter sentinel and reject invalid tail",Client110DefaultSearchTail);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Auction native routes commit listings partial and whole purchases replay and online expiry",()=>NativeFlow(false));
        yield return("Auction real TCP complete listing search purchase replay wallet mail and expiry responses",()=>NativeFlow(true));
    }
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Current=DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow()=>Current;
    }
    private sealed class Catalog:ILocalAuctionCatalog
    {
        public bool SearchItemsForbidden;
        public void Prepare(IEnumerable<uint> ids)
        {
            if(ids.Any(id=>GoldAmount(id)>0))throw new InvalidDataException("Ordinary item weight metadata is invalid");
        }
        public LocalAuctionSearchItem? ItemInfo(uint id)=>id==110?new(2,1,13006):null;
        public IEnumerable<KeyValuePair<uint,LocalAuctionSearchItem>> SearchItems()=>SearchItemsForbidden
            ?throw new InvalidOperationException("Gold searches must not resolve ordinary item metadata"):[new(110,new(2,1,13006))];
        public long GoldAmount(uint id)=>id==2681725?1_000_000:0;
        public long GoldCarryLimit(byte level)=>int.MaxValue;
        public long ItemWeight(uint id)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==110?new(id,new string('A',64),LocalMailAttachmentRule.Free):null;
    }
    private sealed class Boot(Func<Guid,CancellationToken,Task<LocalSocialParticipant>> seed,bool trading=false):ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var participant=await seed(context.SessionId,token);
            ImmutableArray<IModuleState> states=[participant.Account,participant.Assets!];
            if(trading)states=states.Add(new LocalPlayerTradeState(Guid.NewGuid(),context.SessionId,participant.Account.Epoch,1,Guid.NewGuid(),2,long.MaxValue,true,false,[]));
            return new("Boot",new LocalSocialOutcome("Boot",states));
        }
    }
    private static async Task EligibilityNotice()
    {
        var clock=new Clock();var store=new ExpiryStore(clock.Current.ToUnixTimeSeconds());
        var route=new LocalAuctionModule(store,store,new Catalog(),clock).Routes([]).Single(r=>r.Key.Opcode==188).Value;
        foreach(bool trading in new[]{false,true})
        {
            await using var session=new GameSession(8,new Boot((id,_)=>{
                var p=LocalPlayerTradeTests.Participant(1,"cloud:1",0);
                var account=p.Account with {OwnerGuid=id,Phase=trading?LocalEntryPhase.TownReady:LocalEntryPhase.TownLoading};
                var participant=new LocalSocialParticipant(account,p.Assets! with {Owner=id});store.Owners[1]=participant;
                return Task.FromResult(participant);
            },trading));
            await session.SubmitAsync(new ObserveFrameCommand("Boot"));
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            await route.HandleAsync(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,188,31,false,[0],[]),context,default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{188,488}));
            Check.Bytes(LocalServerNoticePackets.Announcement(trading?"请先结束当前玩家交易，再使用拍卖行。":"请在城镇就绪后使用拍卖行。"),frames[1].Body);
        }
    }
    private static async Task ExpiryFairness()
    {
        var clock=new Clock();var store=new ExpiryStore(clock.Current.ToUnixTimeSeconds());
        var module=new LocalAuctionModule(store,store,new Catalog(),clock);
        Check.Equal(0,await module.ExpireAsync([],default));
        Check.Equal(1,await module.ExpireAsync([],default));
        Check.Equal(0,await module.ExpireAsync([],default));
        Check.Equal(1,store.Commits);
        Check.True(store.ExpiryCursors.SequenceEqual(new long[]{0,(32L<<32)|1,(41L<<32)|1,0}));
        Check.Equal(LocalAuctionStatus.Expired,store.Owners[41].Account.Characters.Single().Gameplay.Auction.Listings.Single().Status);
        Check.Equal(1_000_000U,store.Owners[41].Account.Characters.Single().Gameplay.Mailbox.Mails.Single().Gold);
    }
    private static async Task SearchScope()
    {
        var clock=new Clock();var store=new ExpiryStore(clock.Current.ToUnixTimeSeconds());
        var routes=new LocalAuctionModule(store,store,new Catalog {SearchItemsForbidden=true},clock).Routes([]).ToDictionary();
        await using var session=new GameSession(8,new Boot((owner,_)=>{
            var p=LocalPlayerTradeTests.Participant(1,"cloud:1",0);
            var current=new LocalSocialParticipant(p.Account with {OwnerGuid=owner},p.Assets! with {Owner=owner});
            store.Owners[1]=current;return Task.FromResult(current);
        }));
        await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var replies=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        await Search(186,new PacketWriter().U8(1).I32(0).U8(0).U8(31).U8(1).U16(0).I32(2681725));
        await Search(186,new PacketWriter().U8(1).I32(0).U8(0).U8(31).U8(2).U16(0).I32(2681725).I32(2681726));
        await Search(187,new PacketWriter().U8(1).I32(0).U16(0).Raw([8,0,31,0,0]));
        Check.True(store.SearchPlans.Select(p=>p.TemplateIds.Length).SequenceEqual(new[]{1,2,0}));
        Check.True(store.SearchPlans.Select(p=>p.AllTemplates).SequenceEqual(new[]{false,false,true}));

        async Task Search(ushort opcode,PacketWriter body)
        {
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,(ushort)(replies.Count+1),false,body.Bytes(),[]);
            await routes[packet.Key].HandleAsync(packet,context,default);
            Check.Equal((ushort)186,replies.Last().Opcode);
            Check.Bytes([1,1,0,0,0,0,0,0],replies.Last().Body);
        }
    }
    private static async Task Client110DefaultSearchTail()
    {
        var clock=new Clock();var store=new ExpiryStore(clock.Current.ToUnixTimeSeconds());
        var routes=new LocalAuctionModule(store,store,new Catalog(),clock).Routes([]).ToDictionary();
        await using var session=new GameSession(8,new Boot((owner,_)=>{
            var p=LocalPlayerTradeTests.Participant(1,"cloud:1",0);
            var current=new LocalSocialParticipant(p.Account with {OwnerGuid=owner},p.Assets! with {Owner=owner});
            store.Owners[1]=current;return Task.FromResult(current);
        }));
        await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var replies=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};

        byte[] defaultTail48=new byte[48];
        for(int i=0;i<12;i+=2)defaultTail48[i]=2;

        byte[] c186=new PacketWriter()
            .U8(0).I32(0).U8(0).U8(31).U8(1).U16(LocalAuctionCategories.Root110)
            .I32(110).I32(-1)
            .U16(0).U16(0).U16(0)
            .U8(0).U8(8).U8(3)
            .Raw(new byte[168])
            .I32(0).I32(int.MaxValue).Raw(defaultTail48).U8(0xFF).U32(0).U8(0x0e)
            .U32(0)
            .Bytes();
        await routes[new(TransportKind.Game,PacketDirection.ClientToServer,1,186)].HandleAsync(
            new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,186,1,false,c186,[]),context,default);
        Check.Equal((ushort)186,replies.Last().Opcode);
        Check.Equal((byte)1,replies.Last().Body[0]);

        byte[] c187=new PacketWriter()
            .U8(0).I32(0).U16(LocalAuctionCategories.Root110).U8(8).U8(0).U8(31).U8(0).U8(110)
            .U16(0).U16(0).U16(0)
            .U8(0).U8(8).U8(3)
            .Raw(new byte[168])
            .I32(0).I32(int.MaxValue).Raw(defaultTail48).U8(0xFF).U32(0).U8(0x0e)
            .Bytes();
        await routes[new(TransportKind.Game,PacketDirection.ClientToServer,1,187)].HandleAsync(
            new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,187,2,false,c187,[]),context,default);
        Check.Equal((ushort)186,replies.Last().Opcode);
        Check.Equal((byte)1,replies.Last().Body[0]);
        Check.Equal(2,store.SearchPlans.Count);

        byte[] invalidTail48=new byte[48];
        invalidTail48[12]=1;
        byte[] c187Bad=new PacketWriter()
            .U8(0).I32(0).U16(LocalAuctionCategories.Root110).U8(8).U8(0).U8(31).U8(0).U8(110)
            .U16(0).U16(0).U16(0)
            .U8(0).U8(8).U8(3)
            .Raw(new byte[168])
            .I32(0).I32(int.MaxValue).Raw(invalidTail48).U8(0xFF).U32(0).U8(0x0e)
            .Bytes();
        await routes[new(TransportKind.Game,PacketDirection.ClientToServer,1,187)].HandleAsync(
            new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,187,3,false,c187Bad,[]),context,default);
        Check.Equal(2,store.SearchPlans.Count);
        Check.Equal((ushort)488,replies.Last().Opcode);
    }
    private sealed class ExpiryStore:ILocalAuctionStore,ILocalSocialTransferStore
    {
        public readonly Dictionary<ushort,LocalSocialParticipant> Owners=[];public int Commits;
        public readonly List<LocalAuctionSearchPlan> SearchPlans=[];
        public readonly List<long> ExpiryCursors=[];
        public ExpiryStore(long now)
        {
            for(ushort id=1;id<=41;id++)
            {
                var original=LocalPlayerTradeTests.Participant(id,"cloud:"+id,0);
                var listing=new LocalAuctionListing(((long)id<<32)|1,1,null,2681725,1,10,1_000_000,now-86401,now-1);
                var character=original.Account.Selected! with {Gameplay=original.Account.Selected!.Gameplay with {Auction=new(2,[listing])}};
                Owners.Add(id,new(original.Account with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited,Characters=[character],Selected=null},null));
            }
        }
        public Task<ImmutableArray<LocalAuctionListingView>> ReadAuctionListingsAsync(CancellationToken token)
            =>throw new InvalidOperationException("Expiry must request only a due page");
        public Task<ImmutableArray<LocalAuctionExpiryCandidate>> ReadDueAuctionListingsAsync(long now,long afterListingId,CancellationToken token)
        {
            ExpiryCursors.Add(afterListingId);
            var due=from owner in Owners.Values
                    from character in owner.Account.Characters
                    from listing in character.Gameplay.Auction.Listings
                    where listing.Status==LocalAuctionStatus.Active&&listing.ExpiresAt<=now&&listing.Id>afterListingId
                    orderby listing.Id
                    select new LocalAuctionExpiryCandidate(character.Id,listing.Id);
            return Task.FromResult(due.Take(LocalAuctionRules.ExpiryBatchSize).ToImmutableArray());
        }
        public Task<LocalAuctionBook> ReadAuctionBookAsync(uint? itemId,CancellationToken token)
            =>throw new InvalidOperationException("Native searches must request a database-filtered fixed page, not the complete auction book");
        public Task<LocalAuctionSearchPage> ReadAuctionPageAsync(LocalAuctionSearchPlan plan,long now,CancellationToken token)
        {SearchPlans.Add(plan);return Task.FromResult(new LocalAuctionSearchPage(0,[],[]));}
        public Task<LocalSocialCharacter?> FindAuctionSellerAsync(ushort id,CancellationToken token)
            =>Task.FromResult<LocalSocialCharacter?>(new(Owners[id].Account,Owners[id].Account.Characters.Single()));
        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>Task.FromResult(Owners.Values.Single(p=>p.Account.Account==expected.Account));
        public ValueTask<IPreparedLocalAuctionExpiryWrite> PrepareAuctionExpiryAsync(LocalSocialParticipant owner,ushort id,long listingId,ILocalAuctionPolicy policy,long now,CancellationToken token)
        {
            if(id<=40)throw new InvalidDataException("Mailbox is full");
            var character=LocalAuctionRules.CloseCharacter(owner.Account.Characters.Single(),listingId,true,policy,now);
            character=character with {Revision=character.Revision+1};
            return ValueTask.FromResult<IPreparedLocalAuctionExpiryWrite>(new Expired(this,id,new(owner.Account with {Characters=[character]},null)));
        }
        private sealed class Expired(ExpiryStore store,ushort id,LocalSocialParticipant proposed):IPreparedLocalAuctionExpiryWrite
        {public LocalSocialParticipant Proposed=>proposed;public void Commit(){store.Owners[id]=proposed;store.Commits++;}public void Dispose(){ }}
        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAuctionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuctionPlan plan,ILocalAuctionPolicy policy,CancellationToken token)=>throw new NotSupportedException();
    }
    private static async Task NativeFlow(bool tcp)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var catalog=new Catalog();store.BindAssetCarryPolicy(catalog);store.BindAuctionPolicy(catalog);
        var clock=new Clock();var module=new LocalAuctionModule(store,store,catalog,clock);
        await using var sellerSession=new GameSession(16,new Boot((owner,t)=>Seed(owner,"cloud:91","SellerHost123",3_000_000,0,true,t)));
        await using var buyerSession=new GameSession(16,new Boot((owner,t)=>Seed(owner,"cloud:92","BuyerHost",10_000,500,false,t)));
        var frames=new Dictionary<Guid,List<WirePacket>>{{sellerSession.Id,[]},{buyerSession.Id,[]}};
        RouteContext seller=null!,buyer=null!;
        RouteContext Context(GameSession session)=>new(session,(bytes,_)=>
        {frames[session.Id].Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
        {OnlinePeers=()=>[seller,buyer]};
        seller=Context(sellerSession);buyer=Context(buyerSession);
        await sellerSession.SubmitAsync(new ObserveFrameCommand("Boot"),token);await buyerSession.SubmitAsync(new ObserveFrameCommand("Boot"),token);
        var routes=module.Routes([]).ToDictionary();
        var queuedSessions=new Queue<GameSession>([sellerSession,buyerSession]);
        var lastNativeSequences=new Dictionary<GameSession,ushort>();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=16,SessionQueueCapacity=16},
            new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>queuedSessions.Dequeue());
        using var sellerSocket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var buyerSocket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancelSockets=token.Register(()=>{sellerSocket.Dispose();buyerSocket.Dispose();});
        if(tcp)
        {
            await server.StartAsync(token);
            await sellerSocket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
            await Check.Eventually(()=>server.ActiveConnections==1);
            await buyerSocket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
            await Check.Eventually(()=>server.ActiveConnections==2);
        }
        var itemQuote=new PacketWriter().U8(0).I32(110).Raw(new byte[8]).Bytes();
        var goldQuote=new PacketWriter().U8(1).I32(2681725).U8(0).Bytes();
        Check.True(!LocalEntryRules.ValidName("[系统 拍卖行]"));
        await Send(seller,182,itemQuote,0);
        var quotation=Last(seller,182).Body;
        Check.Equal(58,quotation.Length);
        Check.Bytes([1,0],quotation[..2]);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(quotation.AsSpan(2)));
        await Send(seller,183,List(0,110,4,101),1);
        Check.Bytes([1,0],Last(seller,183).Body);
        var active=Account(seller).Selected!.Gameplay.Auction.Listings.Single();long id=active.Id;
        Check.Equal(4U,active.Quantity);Check.Equal(6U,Assets(seller).Items.Single().Count);
        await Send(seller,182,itemQuote,2,quote:"同品同属性：近期成交均价暂无，当前在售最低价101金币/个。");
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(Last(seller,182).Body.AsSpan(2)));
        var search=new PacketWriter().U8(0).I32(0).U8(0).U8(31).U8(1).U16(0).I32(110).I32(-1)
            .U16(30000).U16(30000).U16(30000).Raw(new byte[3]).Raw(new byte[164]).Bytes();
        await Send(buyer,186,search,2);var page=Last(buyer,186).Body;
        Check.Equal(216,page.Length);Check.Equal(id,BinaryPrimitives.ReadInt64LittleEndian(page.AsSpan(8)));
        Check.Equal(404,BinaryPrimitives.ReadInt32LittleEndian(page.AsSpan(24)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(page.AsSpan(28)));
        Check.Equal(110U,BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(35)));
        var partial=new PacketWriter().I32(202).I32(2).I64(id).I32(110).Bytes();
        await Send(buyer,334,partial,3);Check.Bytes([1],Last(buyer,334).Body);
        long revision=Account(buyer).Selected!.Revision;
        Check.Equal(2U,Account(seller).Selected!.Gameplay.Auction.Listings.Single().Quantity);
        Check.Equal(2U,Account(buyer).Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);
        await Send(buyer,334,partial,3);Check.Equal(revision,Account(buyer).Selected!.Revision);
        // The category tab sends C187 and consumes the same ACK186 as name search.
        var category=new PacketWriter().U8(0).I32(0).U16(13006).U8(8).U8(0).U8(31).U8(0).U8(0)
            .U16(30000).U16(30000).U16(30000).Raw(new byte[3]).Raw(new byte[164]).Bytes();
        await Send(buyer,187,category,4);
        Check.Equal(id,BinaryPrimitives.ReadInt64LittleEndian(Last(buyer,186).Body.AsSpan(8)));
        Check.Equal(101,BinaryPrimitives.ReadInt32LittleEndian(Last(buyer,186).Body.AsSpan(28)));
        await Send(buyer,334,partial,3);Check.Equal((byte)1,Last(buyer,334).Body[0]);
        Check.Equal(revision,Account(buyer).Selected!.Revision);
        var nextPartial=new PacketWriter().I32(101).I32(1).I64(id).I32(110).Bytes();
        await Send(buyer,334,nextPartial,5);Check.Bytes([1],Last(buyer,334).Body);
        Check.Equal(1U,Account(seller).Selected!.Gameplay.Auction.Listings.Single().Quantity);
        revision=Account(buyer).Selected!.Revision;
        await Send(buyer,334,partial,3);Check.Equal(revision,Account(buyer).Selected!.Revision);
        var whole=new PacketWriter().U8(0).I32(101).I64(id).I32(110).Bytes();
        await Send(buyer,185,whole,6);Check.Bytes([1,0],Last(buyer,185).Body);
        Check.Equal(LocalAuctionStatus.Sold,Account(seller).Selected!.Gameplay.Auction.Listings.Single().Status);
        Check.Equal(3,Account(buyer).Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(9596L,Assets(buyer).Gold);revision=Account(buyer).Selected!.Revision;
        await Send(buyer,185,whole,6);Check.Equal(revision,Account(buyer).Selected!.Revision);
        await Send(buyer,334,nextPartial,5);Check.Equal(revision,Account(buyer).Selected!.Revision);
        await Send(buyer,182,new PacketWriter().U8(0).I32(110).U8(0).U8(0).U8(0).Bytes(),7);
        Check.Equal(101,BinaryPrimitives.ReadInt32LittleEndian(Last(buyer,182).Body.AsSpan(2)));
        await Send(buyer,182,new PacketWriter().U8(0).I32(110).Raw(new byte[3]).U32(42).U8(1).Bytes(),8);
        Check.Bytes([1,0],Last(buyer,182).Body[..2]);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(Last(buyer,182).Body.AsSpan(2)));
        var history=await store.ReadAuctionMarketAsync(110,0,token);
        Check.Equal(3,history.Sales.Length);Check.Equal(4L,history.Daily.Single().Quantity);
        // Million-gold denomination, one lot, 100 CERA buyout; the native unit field is zero.
        var goldOffer=Convert.FromHexString("010000007DEB280001000000FFFFFFFF640000000000000018000000");
        long beforeConsignment=Assets(seller).Gold;
        await Send(seller,183,goldOffer,4);Check.Bytes([1,1],Last(seller,183).Body);
        Check.Equal(beforeConsignment-1_000_000,Assets(seller).Gold);
        long goldId=Account(seller).Selected!.Gameplay.Auction.Listings.Last().Id;
        await Send(seller,182,goldQuote,5,quote:"1,000,000金币寄售：近期成交均价暂无，当前在售最低价100点券。");
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(Last(seller,182).Body.AsSpan(2)));
        await Send(buyer,186,new PacketWriter().U8(1).I32(0).U8(0).U8(31).U8(1).U16(0).I32(2681725).Bytes(),9);
        await Send(buyer,185,new PacketWriter().U8(1).I32(100).I64(goldId).I32(2681725).Bytes(),10);
        Check.Bytes([1,1],Last(buyer,185).Body);Check.Equal(400L,Assets(buyer).Cera);Check.Equal(95L,Assets(seller).Cera);
        Check.Equal(1_000_000U,Account(buyer).Selected!.Gameplay.Mailbox.Mails.Last().Gold);
        long sellerRevision=Account(seller).Selected!.Revision;long sellerGold=Assets(seller).Gold;
        int listingCount=Account(seller).Selected!.Gameplay.Auction.Listings.Length;
        await Send(seller,182,goldQuote,6);
        Check.Equal(100,BinaryPrimitives.ReadInt32LittleEndian(Last(seller,182).Body.AsSpan(2)));
        await Send(seller,183,List(0,110,4,101),1);Check.Bytes([1,0],Last(seller,183).Body);
        Check.Equal(sellerRevision,Account(seller).Selected!.Revision);Check.Equal(sellerGold,Assets(seller).Gold);
        Check.Equal(listingCount,Account(seller).Selected!.Gameplay.Auction.Listings.Length);
        await Send(seller,183,List(0,110,2,10),7);Check.Bytes([1,0],Last(seller,183).Body);
        await Send(buyer,182,itemQuote,11,quote:"同品同属性：近期成交均价101金币/个，当前在售最低价10金币/个。");
        long expiringId=Account(seller).Selected!.Gameplay.Auction.Listings.Last().Id;
        clock.Current=clock.Current.AddSeconds(LocalAuctionRules.LifetimeSeconds+1);
        var expiry=await MySqlSnapshotBatchTests.TraceSnapshot(()=>module.ExpireAsync(tcp?server.OnlineGameContexts():[seller,buyer],token));
        Check.Equal(1,expiry.Snapshot);
        Check.True(expiry.Commands.Any(sql=>sql.Contains("FROM local_auction_active_index")&&sql.Contains("expires_at<=@now")&&sql.Contains("LIMIT @limit")),
            "The expiry worker must read only the active projection, filter the deadline and bound the page in MySQL");
        if(tcp)await ReadRefresh(seller,sellerSocket,0);
        Check.Equal(LocalAuctionStatus.Expired,Account(seller).Selected!.Gameplay.Auction.Listings.Single(l=>l.Id==expiringId).Status);
        Check.Equal(2U,Account(seller).Selected!.Gameplay.Mailbox.Mails.Last().Attachments.Single().Asset.Count);
        Check.Equal(0,await module.ExpireAsync(tcp?server.OnlineGameContexts():[seller,buyer],token));
        await Send(seller,183,List(0,110,1,20),8);
        long cancelledId=Account(seller).Selected!.Gameplay.Auction.Listings.Last().Id;
        await Send(seller,188,[0],9);
        var mine=Last(seller,188).Body;
        Check.Equal((byte)1,mine[3]);
        Check.Equal(cancelledId,BinaryPrimitives.ReadInt64LittleEndian(mine.AsSpan(4)));
        var cancel=new PacketWriter().U8(0).I64(cancelledId).Bytes();
        await Send(seller,184,cancel,10);
        Check.Bytes([1,0],Last(seller,184).Body);
        Check.Bytes([1,0,0,0],Last(seller,188).Body);
        int mailCount=Account(seller).Selected!.Gameplay.Mailbox.Mails.Length;
        Check.Equal(1U,Account(seller).Selected!.Gameplay.Mailbox.Mails.Last().Attachments.Single().Asset.Count);
        await Send(seller,184,cancel,10);
        Check.Equal(mailCount,Account(seller).Selected!.Gameplay.Mailbox.Mails.Length);
        await Send(seller,183,List(1,2681725,1,70),11);Check.Bytes([1,1],Last(seller,183).Body);
        await Send(buyer,182,goldQuote,12,quote:"1,000,000金币寄售：近期成交均价100点券，当前在售最低价70点券。");
        await Send(buyer,186,new PacketWriter().U8(1).I32(0).U8(0).U8(31).U8(1).U16(0).I32(2681725).Bytes(),13);
        Check.Equal(70,BinaryPrimitives.ReadInt32LittleEndian(Last(buyer,186).Body.AsSpan(24)));
        Check.Equal(100,BinaryPrimitives.ReadInt32LittleEndian(Last(buyer,186).Body.AsSpan(28)));
        await Send(buyer,185,[..whole,..new byte[13]],8);Check.Bytes([0,0x99,0,0],Last(buyer,185).Body);
        await Send(seller,183,List(1,2681725,1,100),12);
        Check.Bytes([0,0x90,0,1],Last(seller,183).Body);
        await Send(seller,183,List(0,110,99,10),13);
        Check.Bytes([0,0x92,0,0],Last(seller,183).Body);
        await Send(seller,183,List(0,110,1,10000),14);
        long expensiveId=Account(seller).Selected!.Gameplay.Auction.Listings.Last().Id;
        {
            long before=Account(buyer).Selected!.Revision;
            var buy=new PacketWriter().U8(0).I32(10000).I64(expensiveId).I32(110).Bytes();
            var split=new PacketWriter().I32(20000).I32(2).I64(expensiveId).I32(110).Bytes();
            await Send(seller,334,split,15);
            Check.Bytes([0,0x9B,0],Last(seller,334).Body);
            await Send(buyer,185,buy,14,notice:"请重新搜索商品，确认最新价格和数量后再购买。");
            Check.Bytes([0,0x99,0,0],Last(buyer,185).Body);
            await Send(buyer,186,search,15);
            await Send(buyer,334,split,16);
            Check.Bytes([0,0x9D,0],Last(buyer,334).Body);
            await Send(buyer,185,buy,17);
            Check.Bytes([0,0x93,0,0],Last(buyer,185).Body);
            Check.Equal(before,Account(buyer).Selected!.Revision);
            Check.Equal(LocalAuctionStatus.Active,Account(seller).Selected!.Gameplay.Auction.Listings.Last().Status);
        }
        await Send(seller,188,[1],16);
        var goldMine=Last(seller,188).Body;
        Check.Equal((byte)1,goldMine[3]);
        long unsoldGold=BinaryPrimitives.ReadInt64LittleEndian(goldMine.AsSpan(4));
        await Send(seller,184,new PacketWriter().U8(1).I64(unsoldGold).Bytes(),17);
        Check.Bytes([1,1],Last(seller,184).Body);
        Check.Bytes([1,1,0,0],Last(seller,188).Body);
        Check.Equal(1_000_000U,Account(seller).Selected!.Gameplay.Mailbox.Mails.Last().Gold);
        Check.Equal(95L,Assets(seller).Cera);
        Check.True(sellerSession.Snapshot.Active&&buyerSession.Snapshot.Active);
        var cold=await store.ReadSocialParticipantAsync(Account(seller),token);
        Check.True(LocalItemRules.SameAssets(Assets(seller),cold.Assets!));
        if(tcp)await server.StopAsync();

        LocalAccountSnapshot Account(RouteContext context)=>context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalAssetsSnapshot Assets(RouteContext context)=>context.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        WirePacket Last(RouteContext context,ushort opcode)=>frames[context.Session.Id].Last(p=>p.Class==1&&p.Opcode==opcode);
        async Task Send(RouteContext context,ushort opcode,byte[] body,ushort sequence,string? notice=null,string? quote=null)
        {
            if(!tcp)
            {
                var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,sequence,false,body,[]);
                int previousCount=frames[context.Session.Id].Count;
                await routes[packet.Key].HandleAsync(packet,context,token);
                if(opcode==182)
                {
                    var sent=frames[context.Session.Id].Skip(previousCount).ToArray();
                    Check.Equal(quote is null?1:2,sent.Length);
                    Check.Equal((ushort)182,sent[0].Opcode);
                    if(quote is not null)
                    {
                        Check.Equal(LocalChatPackets.PrivateOpcode,sent[1].Opcode);
                        Check.Bytes(LocalChatPackets.Private(1,0,"[系统 拍卖行]",quote),sent[1].Body);
                    }
                }
                if(notice is not null)Check.Bytes(LocalServerNoticePackets.Announcement(notice),frames[context.Session.Id].Last().Body);
                return;
            }
            var socket=ReferenceEquals(context,seller)?sellerSocket:buyerSocket;
            if(lastNativeSequences.TryGetValue(context.Session,out ushort previous))
            {
                int distance=unchecked((ushort)(sequence-previous));
                if(distance is >1 and <32768)
                    for(int i=1;i<distance;i++)await LocalEntryTests.Send(socket,65000,[],unchecked((ushort)(previous+i)));
                if(distance is >0 and <32768)lastNativeSequences[context.Session]=sequence;
            }
            else lastNativeSequences[context.Session]=sequence;
            long priorSellerRevision=Account(seller).Selected!.Revision;
            await LocalEntryTests.Send(socket,opcode,body,sequence);
            var reply=await LocalEntryTests.ReadExpected(socket,1,opcode==187?(ushort)186:opcode,sequence);frames[context.Session.Id].Add(reply);
            if(notice is not null)
                Check.Bytes(LocalServerNoticePackets.Announcement(notice),(await LocalEntryTests.ReadExpected(socket,0,LocalServerNoticePackets.Opcode,sequence)).Body);
            if(quote is not null)
                Check.Bytes(LocalChatPackets.Private(1,0,"[系统 拍卖行]",quote),(await LocalEntryTests.ReadExpected(socket,0,LocalChatPackets.PrivateOpcode,sequence)).Body);
            if(reply.Body[0]!=1)return;
            if(opcode is 183 or 184 or 185 or 334)await ReadRefresh(context,socket,sequence);
            if(opcode is 183 or 184)frames[context.Session.Id].Add(await LocalEntryTests.ReadExpected(socket,1,188,sequence));
            if(opcode is 185 or 334&&Account(seller).Selected!.Revision!=priorSellerRevision)
                await ReadRefresh(seller,sellerSocket,sequence);
        }
        async Task ReadRefresh(RouteContext context,Socket socket,ushort sequence)
        {foreach(ushort opcode in new ushort[]{13,53,99})frames[context.Session.Id].Add(await LocalEntryTests.ReadExpected(socket,0,opcode,sequence));}
        byte[] List(byte subtype,uint item,uint count,int unit)=>new PacketWriter().U8(subtype).U8(0).U16(subtype==0?(ushort)121:(ushort)0)
            .U32(item).U32(count).I32(-1).I32(checked(unit*(int)count)).I32(subtype==0?unit:0).I32(24).Raw(new byte[subtype==0?9:0]).Bytes();
        async Task<LocalSocialParticipant> Seed(Guid owner,string identity,string name,long gold,long cera,bool items,CancellationToken t)
        {
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(owner,identity,t)){login.Commit();account=login.Proposed;}
            using(var roster=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,t)){roster.Commit();account=roster.Proposed;}
            using(var create=await store.PrepareCreateAsync(account,name,new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),new string('A',64)),1,t)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,t)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,t);
            var next=LocalAssetsRules.PlanChange(account,assets,[],items?[new(LocalPlayerTradeTests.Stack,10,new(0,0))]:[],new(Gold:gold-assets.Gold,Cera:cera-assets.Cera));
            using var seed=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=10},next,t);
            seed.Commit();return new(seed.ProposedAccount,seed.ProposedAssets);
        }
    }
}
