using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Expert Host shops atomically charge both professions preserve buyer identity roll back and reject stale visitors",ShopFlow);
        yield return("Expert Host shop income follows an earlier weapon-rental charge in the seller wallet projection",ShopProjectionOrder);
        yield return("Expert Host native44 learn and238 craft order committed MySQL state before callbacks and restore205 after reconnect",Flow);
        yield return("Expert Host235 batch disassembly atomically preserves capacity souls durability experience scene and replay",Disassembly);
        yield return("Expert Host239 writes the native ACK and authoritative no-profession and quest projections",GiveUpProjection);
        yield return("Expert Host34 enrollment sends both independently saved skill pages in native page order",EnrollmentPages);
        yield return("Expert Host408 extracts for all three eligible jobs preserves tool and commits products experience once",Extraction);
        yield return("Expert Host593 own enchant stall keeps its generation and accepts consecutive enchants",SelfEnchantStall);
        yield return("Expert Host593 two-input enchant and238 upgraded bead preserve card level through MySQL",EnchantAndBead);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public LocalDungeonState? Dungeon {get;init;}
     public LocalDungeonSettlementState Settlement {get;init;}=LocalDungeonSettlementState.Empty;
     public bool TownReady {get;init;}
     public string Status=>"ExpertTestBoot";public ImmutableArray<IModuleState> StateChanges=>TownReady?[Account,Assets,new LocalChannelState(LocalChannelKind.Town){Ready=true}]:Dungeon is null?[Account,Assets]:[Account,Assets,Dungeon,Settlement];}
    private sealed class Owner:ICommandExecutor
    {
        public Boot Initial=null!;public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("ExpertTestBoot",Initial)):Executor.ExecuteAsync(command,context,token);
    }
    private sealed class Original:IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new RouteResult("Original"));}
    }
    private static async Task Flow()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var owner=new Owner();await using var session=new GameSession(16,owner);
        var account=await MySqlLocalEntryTests.Roster(store,session.Id);var seed=ExpertJobOperationTests.Fixture();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=seed.Account.Selected!.Gameplay with
            {ExpertJob=seed.Account.Selected.Gameplay.ExpertJob! with {Recipes=ImmutableHashSet<uint>.Empty}}};
        using(var create=await store.PrepareCreateAsync(account,"ExpertHost",template,1,default)){create.Commit();account=create.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);var templates=new ExpertJobOperationTests.Templates();
        var grant=LocalAssetsRules.PlanGrant(account,assets,LocalGiftBoxRules.Grant(templates.Get(ExpertJobOperationTests.Book)!,2,DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now)),
            LocalGiftBoxRules.Grant(templates.Get(ExpertJobOperationTests.Material)!,10,DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now)));
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},grant,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var catalog=new ExpertJobOperationTests.Catalog();owner.Initial=new(account,assets);
        owner.Executor=new LocalExpertJobExecutor(store,catalog,templates,ExpertJobOperationTests.Equipment,new ExpertJobOperationTests.Commerce(),new FoundationExecutor(),
            ()=>DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now));
        await session.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));
        var original=new Original();var routes=LocalExpertJobModule.Routes(new ushort[]{44,120}.Select(op=>
            KeyValuePair.Create<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),original)),catalog).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Send(ushort op,ushort seq,byte[] body,bool? isNew=null)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,context with {NativeRequestIsNew=isNew},default);
            Check.True(frames.All(frame=>frame.Sequence==seq));
        }
        ushort slot=assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Book).Slot;
        var learn=new byte[15];BinaryPrimitives.WriteUInt16LittleEndian(learn,slot);BinaryPrimitives.WriteUInt32LittleEndian(learn.AsSpan(3),0x11223344);
        BinaryPrimitives.WriteUInt32LittleEndian(learn.AsSpan(7),ExpertJobOperationTests.Book);
        var room=new LocalDungeonRoom(0,0,100,[]);
        var run=new LocalDungeonState(session.Id,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],
            new(1,1,0,0,0,room)){RunId=Guid.NewGuid(),Room=room};
        owner.Initial=new(account,assets){Dungeon=run};await session.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));
        await Send(44,90,learn);
        Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)44,frames[0].Opcode);
        var accepted=new byte[12];accepted[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(accepted.AsSpan(1),slot);
        BinaryPrimitives.WriteUInt32LittleEndian(accepted.AsSpan(4),0x11223344);BinaryPrimitives.WriteUInt32LittleEndian(accepted.AsSpan(8),ExpertJobOperationTests.Book);
        Check.Bytes(accepted,frames[0].Body);Check.True(frames.FindIndex(frame=>frame.Opcode==13)>0);
        Check.True(frames.All(frame=>frame.Opcode!=2));Check.Equal(run,session.Snapshot.Get<LocalDungeonState>());
        AssertInfo(frames.Single(frame=>frame.Opcode==205).Body,ExpertJobOperationTests.Book);
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Book).Count);
        long learnedRevision=assets.Revision;await Send(44,90,learn);
        Check.Equal((byte)0,frames[0].Body[0]);Check.Equal((ushort)44,frames[0].Opcode);Check.Equal(learnedRevision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        await Send(44,91,learn);Check.Equal((byte)0,frames[0].Body[0]);Check.Equal(1,frames.Count);
        var craft=new byte[8];BinaryPrimitives.WriteUInt32LittleEndian(craft,ExpertJobOperationTests.Book);
        BinaryPrimitives.WriteUInt16LittleEndian(craft.AsSpan(4),1);BinaryPrimitives.WriteInt16LittleEndian(craft.AsSpan(6),-1);
        owner.Initial=new(account,assets){Dungeon=LocalDungeonState.Empty};await session.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));
        await Send(238,92,craft);
        var ack=frames.Single(frame=>frame.Class==1&&frame.Opcode==238);var expected=new byte[19];expected[0]=1;expected[1]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),ExpertJobOperationTests.Product);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),1);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(10),1);Check.Bytes(expected,ack.Body);
        var actor=frames.Single(frame=>frame.Class==0&&frame.Opcode==2);
        Check.Equal((byte)2,actor.Body[^48]);Check.Equal(20u,BinaryPrimitives.ReadUInt32LittleEndian(actor.Body.AsSpan(actor.Body.Length-47,4)));
        Check.True(frames.IndexOf(actor)<frames.IndexOf(ack));Check.True(frames.FindIndex(frame=>frame.Opcode==205)<frames.IndexOf(ack));
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(8u,assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Material).Count);
        long craftedRevision=assets.Revision;await Send(238,92,craft);Check.Bytes(expected,frames.Single(frame=>frame.Class==1&&frame.Opcode==238).Body);
        Check.Equal(craftedRevision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        owner.Initial=new(account,assets){Dungeon=run};await session.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));
        await Send(238,93,craft,isNew:true);Check.Equal((byte)1,frames.Single(frame=>frame.Class==1&&frame.Opcode==238).Body[0]);
        Check.True(frames.All(frame=>frame.Opcode!=2));Check.Equal(run,session.Snapshot.Get<LocalDungeonState>());
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(6u,assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Material).Count);
        await Send(238,92,craft,isNew:false);
        Check.Bytes(LocalExpertJobPackets.Rejected(),frames.Single().Body);
        Check.Equal(account,session.Snapshot.Get<LocalAccountSnapshot>()!);
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
        var missing=craft.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(missing,519999);await Send(238,93,missing);
        Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Body[0]);
        await store.ReleaseOwnerAsync(session.Id,default);
        var reconnectOwner=new Owner();await using var reconnect=new GameSession(8,reconnectOwner);
        using(var login=await store.PrepareLoginAsync(reconnect.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        await database.Factory.ClearPoolAsync();assets=await new MySqlStateStore(lease).ReadAssetsAsync(account,default);
        reconnectOwner.Initial=new(account,assets);reconnectOwner.Executor=owner.Executor;await reconnect.SubmitAsync(new ObserveFrameCommand("ExpertTestBoot"));
        var restoredFrames=new List<WirePacket>();var restoredContext=new RouteContext(reconnect,(raw,_)=>
        {restoredFrames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var ready=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,94,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await routes[120].HandleAsync(ready,restoredContext,default);
        AssertInfo(restoredFrames.Single(frame=>frame.Opcode==205).Body,ExpertJobOperationTests.Book);
        Check.Equal(40u,account.Selected!.Gameplay.ExpertJob!.Experience);Check.Equal((byte)2,account.Selected.Gameplay.ExpertJob.Level);
        Check.Equal(2u,assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Product).Count);
    }
    private static void AssertInfo(byte[] body,uint recipe)
    {
        var expected=new byte[7]{0,2,1,0,0,0,0};BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(3),recipe);Check.Bytes(expected,body);
    }
}
