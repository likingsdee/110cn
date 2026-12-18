using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalAuraEmblemMoveTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Aura233 MySQL atomically consumes material detail and ticket; late failure cancellation forgery and old owner preserve assets",Storage);
        yield return("Aura233 committed native handler publishes full destination detail and send failure cannot repeat debit",Handler);
    }
    private sealed class EmblemCatalog:ILocalEmblemCatalog
    {
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>[];
        public int EmblemColor(uint id)=>id==2500000?1:0;
    }
    private static async Task<(QuestCinematicTests.Fixture Fixture,Catalog Catalog,LocalAuraEmblemMoveCommand Request)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new Catalog();
        try
        {
            LocalSpecialAsset Pending(uint id,ushort slot)
            {
                var t=Template(id);return new(Guid.Empty,t,1,slot,new(1234567,37),new byte[153].ToImmutableArray(),
                    new(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(t),[],0));
            }
            await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([Pending(401590070,2),Pending(401590071,3)])}});
            var emblem=new LocalItemTemplate(2500000,LocalItemKind.Stackable,289,360,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash);
            var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(catalog.Source!.Template,2,DateTimeOffset.UtcNow),new LocalAssetGrant(emblem,1,new(1234567,0)));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var source=f.Assets.Items.Single(x=>x.Template.TemplateId==2500000);
            var embedded=LocalEmblemRules.Plan(f.Account,f.Assets,new(201,1,2,456,[new(source.Slot,123,0)]),new EmblemCatalog(),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            using(var write=await f.AssetsStore.PrepareAvatarEmblemAsync(f.Account,f.Assets,embedded,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return(f,catalog,new(1,f.Assets.Items.Single(x=>x.Template.TemplateId==490709660).Slot,123,2,456,3,789));
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task Storage()
    {
        var(f,catalog,request)=await Create();await using var cleanup=f;var store=(ILocalAuraEmblemMoveStore)f.AssetsStore;var towns=new LocalDamageFontTests.Towns();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var plan=LocalAuraEmblemMoveRules.Plan(f.Account,f.Assets,request,catalog,towns,now);
        var destination=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Slot==3);var before=f.Assets;string facts=await f.ReadFactsAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareAuraEmblemMoveAsync(f.Account,before,plan with {Assets=plan.Assets with {Gold=1}},default);});
        var changed=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with {Items=
            plan.Character.Gameplay.SpecialAssets.Items.Select(x=>x with {Avatar=x.Avatar! with {DetailId=Guid.NewGuid()}}).ToImmutableArray()}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareAuraEmblemMoveAsync(f.Account,before,plan with {Character=changed},default);});
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_aura_source BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic late aura ticket failure'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await store.PrepareAuraEmblemMoveAsync(f.Account,before,plan,default);});
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,restored.Selected!.Gameplay.SpecialAssets));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_aura_source");}
        using(var cancel=new CancellationTokenSource())
        {cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var rejected=await store.PrepareAuraEmblemMoveAsync(f.Account,before,plan,cancel.Token);});}
        Check.Equal(facts,await f.ReadFactsAsync());
        var stale=f.Account;
        using(var write=await store.PrepareAuraEmblemMoveAsync(f.Account,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(before.Revision+1,f.Assets.Revision);Check.Equal(before.AccountRevision,f.Assets.AccountRevision);
        var saved=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();Check.Equal(destination.InstanceId,saved.InstanceId);Check.Equal(destination.Avatar!.DetailId,saved.Avatar!.DetailId);
        Check.Equal(2500000,BinaryPrimitives.ReadInt32LittleEndian(saved.Avatar.Sockets.AsSpan(2,4)));Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==490709660).Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareAuraEmblemMoveAsync(stale,before,plan,default);});
        await f.Reconnect(Guid.NewGuid());var coldStore=await f.ColdMySqlStoreAsync();var coldAccount=await coldStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.Same(saved,coldAccount.Selected!.Gameplay.SpecialAssets.Items.Single()));
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(f.Account,f.Assets,request,catalog,towns,now));
    }
    private sealed record BootOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"AuraBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"AuraBoot"}?ValueTask.FromResult(new CommandEffect("AuraBoot",new BootOutcome(fixture.Account,fixture.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private static async Task Handler()
    {
        var(f,catalog,request)=await Create();await using var cleanup=f;
        var executor=new LocalAuraEmblemMoveExecutor(f.AssetsStore,(ILocalAuraEmblemMoveStore)f.AssetsStore,catalog,new LocalDamageFontTests.Towns(),new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
        var handler=LocalAuraEmblemMoveModule.Routes((_,_,_)=>{}).Single().Value;
        var raw=new PacketWriter(24).U32(request.CouponSlot).U32(request.CouponReference).U32(request.SourceSlot).U32(request.SourceReference)
            .U32(request.DestinationSlot).U32(request.DestinationReference).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1647,1,raw),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new[]{((byte)0,(ushort)13),((byte)0,(ushort)13),((byte)1,(ushort)1647)}));
        Check.Bytes([1],frames[2].Body);Check.Equal((byte)1,frames[0].Body[0]);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        string facts=await f.ReadFactsAsync();frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.Bytes([0,1,0],frames.Single().Body);Check.Equal(facts,await f.ReadFactsAsync());
        var(second,secondCatalog,secondRequest)=await Create();await using var secondCleanup=second;
        await using var failedOwner=new GameSession(8,new Bootstrap(second,new LocalAuraEmblemMoveExecutor(second.AssetsStore,(ILocalAuraEmblemMoveStore)second.AssetsStore,
            secondCatalog,new LocalDamageFontTests.Towns(),new FoundationExecutor())));
        await second.Reconnect(failedOwner.Id);await failedOwner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
        var failedContext=new RouteContext(failedOwner,(_,_)=>throw new IOException("synthetic aura send failure"),(_,_)=>ValueTask.CompletedTask);
        // Fixtures use identical slot layout, but independent owner and durable identities.
        Check.Equal(request.CouponSlot,secondRequest.CouponSlot);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,failedContext,default));
        second.Account=failedOwner.Snapshot.Get<LocalAccountSnapshot>()!;second.Assets=failedOwner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,second.Assets.Items.Single(x=>x.Template.TemplateId==490709660).Count);Check.Equal(1,second.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        facts=await second.ReadFactsAsync();var rejected=new List<WirePacket>();var retry=new RouteContext(failedOwner,(bytes,_)=>{rejected.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(packet,retry,default);Check.Bytes([0,1,0],rejected.Single().Body);Check.Equal(facts,await second.ReadFactsAsync());
    }
}
