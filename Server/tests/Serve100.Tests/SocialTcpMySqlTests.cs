using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SocialTcpMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Distinct cloud owners trade actual490708011 over TCP then preserve its bound state through cold character transfers",()=>MailAndTrade(false));
        yield return("Distinct cloud owners trade a legacy actual490708011 using the displayed count then preserve its bound state",()=>MailAndTrade(true));
    }
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Template=>new(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private const uint TicketId=490708011;
    // Acquisition prefers quick slot3; bilateral settlement uses the category bag.
    private const ushort TicketSlot=3,ReceivedTicketSlot=65;
    private const uint TicketCount=2;
    private const long TicketEnd=1901829600;
    private sealed class Policy(ILocalPlayerMailPolicy actual) : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>templateId==TicketId?actual.ItemWeight(templateId):1;
        public LocalItemTemplate? TradeTemplate(uint id)=>id==TicketId?actual.TradeTemplate(id):id==110?Template:null;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==TicketId?actual.Attachment(id)
            :id==110?new(id,Hash,LocalMailAttachmentRule.Free):null;
    }

    private static async Task MailAndTrade(bool legacy)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare([TicketId]);
        var actualPolicy=new LocalPlayerMailPolicy(resources,templates);actualPolicy.Prepare([TicketId]);
        var ticket=actualPolicy.TradeTemplate(TicketId)!;
        Check.Equal((long?)TicketEnd,ticket.ResourceExpiration);
        Check.Equal(ReceivedTicketSlot,ticket.FirstBagSlot);
        Check.True(ticket.TradePolicy is {Limit:1,AccountAfterTrade:true});
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var policy=new Policy(actualPolicy);var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(policy);
        string folder=Path.Combine(Program.Work,"social-tcp-mysql-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
        var lifecycle=new ExplicitAccounts(store,token,legacy?ticket with {TradePolicy=null}:ticket);
        var key=System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var trades=new LocalPlayerTradeModule(store,policy);
        var mail=new LocalCrossAccountMailModule(store,policy);
        var routes=trades.Routes(mail.Routes(LocalPlayerMailModule.Routes()));
        var sessions=new ConcurrentQueue<GameSession>();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,MaximumConnections=4},
            RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>
            {
                var owner=new GameSession(8,new LocalMailboxPresentationExecutor(new SeedExecutor()));sessions.Enqueue(owner);return owner;
            },lifecycle,socialTownPresence:false,cloudAdmission:new CloudTunnelAdmission(key));
        Socket? firstSocket=null,secondSocket=null;
        LocalAccountSnapshot? tradedAccount=null;Guid tradedUid=Guid.Empty;
        try
        {
            await server.StartAsync(token);
            firstSocket=await Open("cloud:1");secondSocket=await Open("cloud:2");
            var first=sessions.Single(s=>Account(s).Account=="cloud:1");var second=sessions.Single(s=>Account(s).Account=="cloud:2");
            Check.True(first.Id!=second.Id);Check.Equal(first.Id,Account(first).OwnerGuid);Check.Equal(second.Id,Account(second).OwnerGuid);
            Check.True(first.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town,Ready:false}
                &&second.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town,Ready:false});
            ushort firstId=Account(first).Selected!.Id,secondId=Account(second).Selected!.Id;
            Guid firstUid=Assets(first).Items.Single().InstanceId,secondUid=Assets(second).Items.Single().InstanceId;
            string recipient=Account(second).Selected!.Name;

            await Send(firstSocket,324,new PacketWriter().Block(Encoding.ASCII.GetBytes(recipient)).U8(6).Bytes(),20,token);
            Check.Bytes(new PacketWriter().U8(1).Block(Encoding.ASCII.GetBytes(recipient)).U8(6).U16(5).U8(0).U8(0).Raw([0,0,0]).Bytes(),
                (await Expected(firstSocket,1,324,20,token)).Body);
            var send=new PacketWriter().Block(Encoding.ASCII.GetBytes(recipient)).U32(100).U8(0).U16(121).U32(110).U32(4)
                .Block(Encoding.ASCII.GetBytes("TCP cross account")).U32(0).U8(6).Bytes();
            await Send(firstSocket,94,send,21,token);
            Check.Bytes([1],(await Expected(firstSocket,1,94,21,token)).Body);
            var postage=(await Expected(firstSocket,0,14,21,token)).Body;
            Check.Equal(309,postage.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(2).U16(0).U32(0).U32(98895).Bytes(),postage[..13]);
            Check.Bytes(new PacketWriter().U16(121).U32(110).U32(6).Bytes(),postage[156..166]);
            Check.Bytes([1,0],(await Expected(secondSocket,0,99,21,token)).Body);
            var firstAfterMail=await store.ReadSocialParticipantAsync(Account(first),token);
            var secondAfterMail=await store.ReadSocialParticipantAsync(Account(second),token);
            var escrow=secondAfterMail.Account.Selected!.Gameplay.Mailbox.Mails.Single();
            Check.Equal(100U,escrow.Gold);Check.Equal(4U,escrow.Attachments.Single().Asset.Count);
            Guid mailUid=escrow.Attachments.Single().Asset.InstanceId;
            Check.True(mailUid!=Guid.Empty&&mailUid!=firstUid&&mailUid!=secondUid);
            Check.Equal(firstUid,firstAfterMail.Assets!.Items.Single().InstanceId);
            Check.Equal(100000L,secondAfterMail.Assets!.Gold);Check.Equal(TicketCount,secondAfterMail.Assets.Items.Single().Count);

            await Invite(22);
            await Send(secondSocket,11,new PacketWriter().U16(firstId).U8(1).U32(0).U16(0x85).Bytes(),23,token);
            Check.Bytes([0,2,0,1],(await Expected(secondSocket,1,11,23,token)).Body);
            await Cancelled(secondSocket,23,100000,[(TicketSlot,TicketCount)]);
            await Cancelled(firstSocket,23,98895,[(121,6)]);
            Connected();
            await Invite(24);
            await Send(firstSocket,24,[2],25,token);
            await Cancelled(firstSocket,0,98895,[(121,6)]);
            Check.Bytes([1],(await Expected(firstSocket,1,24,25,token)).Body);
            await Cancelled(secondSocket,0,100000,[(TicketSlot,TicketCount)]);
            Connected();
            await Invite(30);
            await Send(secondSocket,11,new PacketWriter().U16(firstId).U8(1).U32(0).Bytes(),31,token);
            AssertActor(await Expected(secondSocket,0,2,31,token),firstId);
            Check.Bytes(new PacketWriter().U8(1).U16(firstId).U8(1).U8(0).Bytes(),(await Expected(secondSocket,1,11,31,token)).Body);
            AssertActor(await Expected(firstSocket,0,2,31,token),secondId);
            Check.Bytes(new PacketWriter().U16(secondId).U8(1).U32(100000).U8(0).U32(0).Bytes(),(await Expected(firstSocket,0,8,31,token)).Body);

            await Quote(firstSocket,secondSocket,121,110,4,3,40,requestedSlot:0);
            await Quote(firstSocket,secondSocket,0,0,1000,0,41);
            await Stage(firstSocket,secondSocket,firstId,5,42);
            await Quote(secondSocket,firstSocket,TicketSlot,TicketId,TicketCount,3,43,requestedSlot:0);
            await Quote(secondSocket,firstSocket,0,0,700,0,44);
            Check.True(LocalItemRules.SameAssets(firstAfterMail.Assets,await store.ReadAssetsAsync(Account(first),token)));
            Check.True(LocalItemRules.SameAssets(secondAfterMail.Assets,await store.ReadAssetsAsync(Account(second),token)));
            Check.True(Account(first).Selected!.Gameplay.PlayerTradeReceipts.IsEmpty&&Account(second).Selected!.Gameplay.PlayerTradeReceipts.IsEmpty);

            await Stage(secondSocket,firstSocket,secondId,5,51,registered:true);
            await Stage(firstSocket,secondSocket,firstId,1,52);
            await Stage(secondSocket,firstSocket,secondId,1,53);
            await Send(firstSocket,24,[3],54,token);
            Check.Bytes([1],(await Expected(firstSocket,1,24,54,token)).Body);
            Check.True(LocalItemRules.SameAssets(firstAfterMail.Assets,await store.ReadAssetsAsync(Account(first),token)));
            Check.True(LocalItemRules.SameAssets(secondAfterMail.Assets,await store.ReadAssetsAsync(Account(second),token)));
            await Send(secondSocket,24,[3],55,token);
            Check.Bytes([1],(await Expected(secondSocket,1,24,55,token)).Body);
            // N18 must map the already projected peer offer before the full bag replacement.
            Check.Bytes(new PacketWriter().U16(1).U16(3).U16(121).Bytes(),(await Expected(secondSocket,0,18,55,token)).Body);
            AssertBag((await Expected(secondSocket,0,13,55,token)).Body,100270,[(121,4)]);
            Check.Bytes(new PacketWriter().U16(1).U16(3).U16(ReceivedTicketSlot).Bytes(),(await Expected(firstSocket,0,18,55,token)).Body);
            AssertBag((await Expected(firstSocket,0,13,55,token)).Body,98574,[(121,2),(ReceivedTicketSlot,TicketCount)],ticketSlot:ReceivedTicketSlot,completedTrades:1);

            var cold=new MySqlStateStore(lease);cold.BindAssetCarryPolicy(policy);
            var durableFirst=await cold.ReadSocialParticipantAsync(Account(first),token);
            var durableSecond=await cold.ReadSocialParticipantAsync(Account(second),token);
            Check.Equal(98574L,durableFirst.Assets!.Gold);Check.Equal(100270L,durableSecond.Assets!.Gold);
            Check.Equal(2U,durableFirst.Assets.Items.Single(r=>r.InstanceId==firstUid).Count);
            var received=durableFirst.Assets.Items.Single(r=>r.InstanceId==secondUid);
            Check.Equal(TicketCount,received.Count);Check.Equal(TicketId,received.Template.TemplateId);
            Check.Equal(TicketEnd,received.Attributes.ExpiresAt!.Value);Check.Equal(1,received.Attributes.TradeState!.Completed);
            tradedAccount=durableFirst.Account;tradedUid=received.InstanceId;
            Check.True(LocalPlayerTradeRules.OfferRejection(received,1,policy,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is not null);
            var split=durableSecond.Assets.Items.Single();Check.Equal(4U,split.Count);
            Check.True(split.InstanceId!=Guid.Empty&&split.InstanceId!=firstUid&&split.InstanceId!=secondUid&&split.InstanceId!=mailUid);
            Check.True(LocalItemRules.Bytes(firstAfterMail.Assets.Items.Single().Raw119,split.Raw119));
            Check.Equal(1,durableFirst.Account.Selected!.Gameplay.PlayerTradeReceipts.Count);
            Check.Equal(1,durableSecond.Account.Selected!.Gameplay.PlayerTradeReceipts.Count);
            var leftReceipt=durableFirst.Account.Selected.Gameplay.PlayerTradeReceipts.Single();
            var rightReceipt=durableSecond.Account.Selected.Gameplay.PlayerTradeReceipts.Single();
            Check.Equal(leftReceipt.Key,rightReceipt.Key);Check.Equal(21L,leftReceipt.Value.Fee);Check.Equal(30L,rightReceipt.Value.Fee);
            Check.Equal(secondUid,leftReceipt.Value.Destinations.Single().InstanceId);Check.Equal(split.InstanceId,rightReceipt.Value.Destinations.Single().InstanceId);
            Check.Equal(mailUid,durableSecond.Account.Selected.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
            Check.True(first.Snapshot.Get<LocalPlayerTradeState>() is {Active:false}&&second.Snapshot.Get<LocalPlayerTradeState>() is {Active:false});
            var forbiddenMail=new PacketWriter().Block(Encoding.ASCII.GetBytes(recipient)).U32(0).U8(0)
                .U16(received.Slot).U32(TicketId).U32(1).Block(Encoding.ASCII.GetBytes("no account escape")).U32(0).U8(6).Bytes();
            await Send(firstSocket,94,forbiddenMail,56,token);
            Check.Bytes([0,23,0],(await Expected(firstSocket,1,94,56,token)).Body);
            Check.True(LocalItemRules.SameAssets(durableFirst.Assets,await cold.ReadAssetsAsync(Account(first),token)));
            Connected();
            await File.WriteAllTextAsync(Path.Combine(folder,"committed-facts.json"),JsonSerializer.Serialize(new{durableFirst,durableSecond}),token);

            async Task Invite(ushort sequence)
            {
                // A real kind1 request has no kind0-only U16. Its advertised
                // gold is untrusted; N7 must use the durable sender balance.
                byte[] body=new PacketWriter().U16(secondId).U8(1).U32(uint.MaxValue).U32(0).Bytes();
                Check.Equal(11,body.Length);await Send(firstSocket,10,body,sequence,token);
                AssertActor(await Expected(firstSocket,0,2,sequence,token),secondId);
                Check.Bytes([1],(await Expected(firstSocket,1,10,sequence,token)).Body);
                AssertActor(await Expected(secondSocket,0,2,sequence,token),firstId);
                Check.Bytes(new PacketWriter().U16(firstId).U8(1).U32(98895).U32(0).Bytes(),(await Expected(secondSocket,0,7,sequence,token)).Body);
            }
            async Task Cancelled(Socket socket,ushort sequence,uint gold,(ushort Slot,uint Count)[] items)
            {
                Check.Bytes([0,0],(await Expected(socket,0,16,sequence,token)).Body);
                AssertBag((await Expected(socket,0,13,sequence,token)).Body,gold,items,ticketSlot:socket==secondSocket?TicketSlot:null);
                Check.True(first.Snapshot.Get<LocalPlayerTradeState>() is {Active:false}&&second.Snapshot.Get<LocalPlayerTradeState>() is {Active:false});
            }
            void Connected()
            {Check.Equal(2,server.ActiveConnections);Check.True(first.Snapshot.Active&&second.Snapshot.Active);}
        }
        catch(Exception error)
        {
            try
            {
                using var capture=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var durable=new List<LocalSocialParticipant>();
                foreach(string name in new[]{"TcpSocialFirst","TcpSocialSecond"})
                    if(await store.FindSocialCharacterAsync(name,capture.Token) is {} found)
                        durable.Add(await store.ReadSocialParticipantAsync(found.Account,capture.Token));
                await File.WriteAllTextAsync(Path.Combine(folder,"failure-facts.json"),JsonSerializer.Serialize(new
                    {Error=error.ToString(),Sessions=sessions.Select(s=>new{s.Id,s.Snapshot.Active,Account=s.Snapshot.Get<LocalAccountSnapshot>(),Assets=s.Snapshot.Get<LocalAssetsSnapshot>(),Trade=s.Snapshot.Get<LocalPlayerTradeState>()}),Durable=durable}),capture.Token);
                error.Data["SocialTcpFacts"]=folder;
            }
            catch(Exception evidence){error.Data["SocialTcpFactsFailure"]=evidence.GetType().Name;}
            throw;
        }
        finally
        {
            firstSocket?.Dispose();secondSocket?.Dispose();await server.DisposeAsync();
        }
        Check.Equal(0,server.ActiveConnections);Check.Equal(0,server.ClosingConnections);Check.Equal(4,server.AvailableConnectionSlots);
        Check.Equal(2L,server.ClosedConnections);Check.True(sessions.All(s=>s.Completion.IsCompleted));
        // Give this isolated account an existing warehouse, then follow the
        // actual traded UID through new owners and another character. No item
        // data or trade counter is seeded after the bilateral transaction.
        await using(var connection=await database.Factory.OpenAsync(token))
        {
            using var setup=connection.CreateCommand();
            setup.CommandText="UPDATE local_entry_accounts SET cargo_capacity=8 WHERE account=@account";
            setup.Parameters.AddWithValue("@account",Encoding.UTF8.GetBytes(tradedAccount!.Account));
            Check.Equal(1,await setup.ExecuteNonQueryAsync(token));
        }
        await FiniteTradeAccountTransferTests.VerifyAfterTradeAsync(store,()=>new MySqlStateStore(lease),
            tradedAccount!,tradedUid,policy,token);

        async Task<Socket> Open(string account)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
                using var stream=new NetworkStream(socket,ownsSocket:false);
                await stream.WriteAsync(CloudTunnelTicket.Create(key,account,DateTimeOffset.UtcNow),token);
                var proof=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
                await stream.ReadExactlyAsync(proof,token);
                Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(proof));
                Check.Bytes([1],(await Expected(socket,1,1,0,token)).Body);
                return socket;
            }
            catch{socket.Dispose();throw;}
        }
        async Task Quote(Socket owner,Socket peer,ushort slot,uint item,uint amount,ushort tradeSlot,ushort sequence,ushort? requestedSlot=null)
        {
            byte[] request=new PacketWriter().U8(0).U16(slot).U32(item).U32(amount).U8(4).U16(requestedSlot??tradeSlot).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            Check.Equal(28,request.Length);await Send(owner,19,request,sequence,token);
            Check.Bytes(new PacketWriter().U8(1).U8(0).U16(slot).U32(amount).U8(4).U16(tradeSlot).Bytes(),(await Expected(owner,1,19,sequence,token)).Body);
            var preview=(await Expected(peer,0,15,sequence,token)).Body;Check.Equal(153,preview.Length);
            Check.Equal(tradeSlot,BinaryPrimitives.ReadUInt16LittleEndian(preview));
            Check.Equal(item,BinaryPrimitives.ReadUInt32LittleEndian(preview.AsSpan(2)));
            if(item==TicketId)Check.Equal((int)TicketEnd,BinaryPrimitives.ReadInt32LittleEndian(preview.AsSpan(56)));
            Check.Equal(amount,BinaryPrimitives.ReadUInt32LittleEndian(preview.AsSpan(6)));
            Check.True(preview.AsSpan(119).IndexOfAnyExcept((byte)0)<0);
        }
        async Task Stage(Socket owner,Socket peer,ushort actor,byte state,ushort sequence,bool registered=false)
        {
            await Send(owner,24,[state],sequence,token);Check.Bytes([1],(await Expected(owner,1,24,sequence,token)).Body);
            var notice=new PacketWriter().U16(actor).U8(state).Bytes();
            Check.Bytes(notice,(await Expected(owner,0,17,sequence,token)).Body);
            if(registered)Check.Bytes([],(await Expected(owner,0,642,sequence,token)).Body);
            Check.Bytes(notice,(await Expected(peer,0,17,sequence,token)).Body);
            if(registered)Check.Bytes([],(await Expected(peer,0,642,sequence,token)).Body);
        }
    }

    private static LocalAccountSnapshot Account(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()??throw new InvalidDataException("Synthetic social owner was not seeded");
    private static LocalAssetsSnapshot Assets(GameSession session)=>session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Synthetic social inventory was not seeded");
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : SessionCommand;
    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(command is not Seed seed)throw new InvalidOperationException("Only fixture seed and mailbox presentation commands are expected");
            if(seed.Account.OwnerGuid!=context.SessionId)throw new LocalEntryLeaseException();
            return ValueTask.FromResult(new CommandEffect("SyntheticSocialAdmission",new LocalSocialOutcome("Seeded",
                [seed.Account,seed.Assets,new LocalChannelState(LocalChannelKind.Town)])));
        }
    }
    private sealed class ExplicitAccounts(MySqlStateStore store,CancellationToken deadline,LocalItemTemplate ticket) : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)throw new InvalidOperationException("Synthetic social fixture opens game sockets only");
            bool first=context.AuthenticatedAccount=="cloud:1";
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,deadline);var cancel=linked.Token;
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(context.Session.Id,context.AuthenticatedAccount,cancel)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,cancel)){list.Commit();account=list.Proposed;}
            var values=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
                .ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:k=="inventory_limit"?10000L:1L);
            using(var create=await store.PrepareCreateAsync(account,first?"TcpSocialFirst":"TcpSocialSecond",new(0,new(values),Hash),1,cancel)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,cancel)){select.Commit();account=select.Proposed;}
            // New characters start in separate Seria rooms. Trade in the public Elvenguard area.
            var selected=account.Selected!;
            var outdoors=selected with {Town=38,Area=0,X=699,Y=284,Direction=5,Revision=checked(selected.Revision+1)};
            using(var move=await store.PrepareSaveAsync(account,account with {Selected=outdoors,Characters=[outdoors]},false,cancel))
            {move.Commit();account=move.Proposed;}
            var assets=await store.ReadAssetsAsync(account,cancel);
            var character=account.Selected! with {Level=5,State=0,Gameplay=account.Selected!.Gameplay with
                {Initialized=true,Progression=account.Selected.Gameplay.Progression with {Hp=100,Mp=80}}};
            var stack=first?new LocalAssetGrant(Template,10,new(0,0)):LocalGiftBoxRules.Grant(ticket,TicketCount,DateTimeOffset.UtcNow);
            using(var grant=await store.PrepareGameplayChangeAsync(account,assets,character,
                LocalAssetsRules.PlanChange(account,assets,[],[stack],new(Gold:100000)),cancel))
            {grant.Commit();account=grant.ProposedAccount;assets=grant.ProposedAssets;}
            await context.Session.SubmitAsync(new Seed(account,assets),cancel);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,[1]),cancel);
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {if(transport==TransportKind.Game)await store.ReleaseOwnerAsync(session.Id,CancellationToken.None);}
    }
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence,CancellationToken token)
    {
        byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;
        while(at<frame.Length){int sent=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None,token);if(sent==0)throw new EndOfStreamException("Social TCP request closed during send");at+=sent;}
    }
    private static async Task<WirePacket> Expected(Socket socket,byte @class,ushort opcode,ushort sequence,CancellationToken token)
    {
        byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));
        if(length is <16 or >1048576)throw new InvalidDataException("Social TCP reply has an invalid native frame length");
        byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));
        var packet=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(@class,packet.Class);Check.Equal(opcode,packet.Opcode);Check.Equal(sequence,packet.Sequence);Check.True(!packet.Compressed);return packet;
        async Task Exact(Memory<byte> bytes)
        {int at=0;while(at<bytes.Length){int received=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(received==0)throw new EndOfStreamException("Social TCP connection closed before the complete expected frame");at+=received;}}
    }
    private static void AssertActor(WirePacket packet,ushort character)
    {
        Check.True(packet.Body.Length>=78);Check.Equal((byte)0,packet.Body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1)));
        Check.Equal(character,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(76)));
    }
    private static void AssertBag(byte[] body,uint gold,(ushort Slot,uint Count)[] expected,ushort? ticketSlot=null,byte completedTrades=0)
    {
        Check.Equal((byte)0,body[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));Check.Equal(5+153*count,body.Length);
        var rows=new Dictionary<ushort,(uint Template,uint Count)>();
        for(int i=0;i<count;i++)
        {
            var row=body.AsSpan(5+153*i,153);
            ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(row);
            if(slot==ticketSlot)
            {
                Check.Equal((int)TicketEnd,BinaryPrimitives.ReadInt32LittleEndian(row[56..]));
                Check.Equal(completedTrades,row[120]);
            }
            rows.Add(slot,
                (BinaryPrimitives.ReadUInt32LittleEndian(row[2..]),BinaryPrimitives.ReadUInt32LittleEndian(row[6..])));
        }
        Check.Equal(gold,rows[0].Count);Check.Equal(0U,rows[0].Template);Check.Equal(expected.Length+2,rows.Count);
        foreach(var row in expected){Check.Equal(row.Slot==ticketSlot?TicketId:110U,rows[row.Slot].Template);Check.Equal(row.Count,rows[row.Slot].Count);}
    }
}
