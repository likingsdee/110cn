using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class EquipmentDurabilityTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment durability native one-byte C48 and exact instance-only decrement",WireAndRules);
        yield return("Equipment durability free titles and accessories reject wear and are excluded from repair charges",DurabilityFreeAccessories);
        yield return("Equipment durability dedicated transaction rollback forged plan consecutive wear replay and cold restore",Storage);
        yield return("Quick-slot charm slot31 decrements first quick-slot charm repairs cleanly and ignores empty charm slots",QuickSlotCharm);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Equipment durability oversized receipt history reuses committed snapshots without admitting replay or an old owner",OversizedReceiptHistory);}
    private static async Task<(QuestCinematicTests.Fixture F,LocalDungeonState Run)> Create(bool mysql=false)
    {
        var f=mysql?await QuestCinematicTests.Fixture.CreateMySql():await QuestCinematicTests.Fixture.Create("equipment-durability");
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new LocalAssetGrant(EquipmentRepairTests.Template(30),1,new(123,10))],new(Gold:1000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row with {Location=3,Slot=14}));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,0)]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],
            new LocalDungeonDefinition(3,1,1,2,0,room)){RunId=Guid.NewGuid(),Room=room};
        return(f,run);
    }
    private static async Task WireAndRules()
    {
        Check.Equal((byte)18,LocalEquipmentDurabilityPackets.Read([18]));
        foreach(var bytes in new byte[][]{[],[18,0],[18,0,0]})Check.Throws<ProtocolException>(()=>LocalEquipmentDurabilityPackets.Read(bytes));
        var(f,run)=await Create();var before=LocalItemRules.All(f.Assets).Single();
        var plan=LocalEquipmentDurabilityRules.Plan(f.Account,f.Assets,new(324,14),run);
        var after=LocalItemRules.All(plan.Assets).Single();
        Check.True(LocalItemRules.Same(before,after with {Attributes=after.Attributes with {Durability=10}}));
        Check.Equal((ushort)9,after.Attributes.Durability);Check.Equal(f.Assets.Gold,plan.Assets.Gold);
        foreach(var invalidRun in new[]{run with {Epoch=run.Epoch+1},run with {Phase=LocalDungeonPhase.Loading},run with {RunId=Guid.Empty}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentDurabilityRules.Plan(f.Account,f.Assets,new(324,14),invalidRun));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentDurabilityRules.Plan(f.Account,f.Assets,new(324,15),run));
        var zero=LocalItemRules.WithItems(f.Assets,[before with {Attributes=before.Attributes with {Durability=0}}]);
        Check.True(ReferenceEquals(zero,LocalEquipmentDurabilityRules.Plan(f.Account with {Selected=f.Account.Selected! with {Weapon=zero.Equipped,Worn=zero.Worn}},zero,new(324,14),run).Assets));
    }
    private static async Task DurabilityFreeAccessories()
    {
        var(f,run)=await Create();await using var fixture=f;
        var armor=LocalItemRules.All(f.Assets).Single();
        foreach(byte slot in new byte[]{13,19,20,21,22,23,25})
        {
            var accessory=armor with {InstanceId=Guid.NewGuid(),Slot=slot,Template=armor.Template with {WornSlot=slot,MaximumDurability=45}};
            var before=LocalItemRules.WithItems(f.Assets,[armor,accessory]);
            var account=f.Account with {Selected=f.Account.Selected! with {Worn=before.Worn}};
            Check.Throws<InvalidDataException>(()=>LocalEquipmentDurabilityRules.Plan(account,before,new(324,slot),run));
            var catalog=new EquipmentRepairTests.Catalog();
            Check.True(ReferenceEquals(before,LocalEquipmentRepairRules.Plan(account,before,new(1,3,slot,65535,0,0),catalog)));
            var repaired=LocalEquipmentRepairRules.Plan(account,before,new(2,0,65535,65535,0,0),catalog);
            Check.Equal(before.Gold-67,repaired.Gold);
            Check.True(LocalItemRules.Same(accessory,LocalItemRules.All(repaired).Single(x=>x.InstanceId==accessory.InstanceId)));
        }
    }
    private static async Task Storage()
    {
        var(f,run)=await Create();var before=f.Assets;
        var plan=LocalEquipmentDurabilityRules.Plan(f.Account,before,new(324,14),run);
        using(var abort=await f.Store.PrepareEquipmentDurabilityAsync(f.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var forged in new[]{plan with {Assets=plan.Assets with {Gold=1}},plan with {Assets=LocalItemRules.WithItems(plan.Assets,
            LocalItemRules.All(plan.Assets).Select(row=>row with {Attributes=row.Attributes with {Durability=8}}))}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareEquipmentDurabilityAsync(f.Account,before,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        f.Sql("CREATE TRIGGER reject_durability BEFORE UPDATE OF attributes_json ON local_item_assets BEGIN SELECT RAISE(ABORT,'wear rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareEquipmentDurabilityAsync(f.Account,before,plan,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("DROP TRIGGER reject_durability");
        var executor=new LocalEquipmentDurabilityExecutor(f.Store,new FoundationExecutor());LocalEquipmentDurabilityReplay? replay=null;
        async Task<LocalEquipmentDurabilityOutcome> Apply(ushort seq)
        {
            var context=f.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run);
            if(replay is not null)modules=modules.SetItem(typeof(LocalEquipmentDurabilityReplay),replay);
            // Empty recovery remains installed after a previous dungeon return.
            modules=modules.SetItem(typeof(LocalTownRecovery),LocalTownRecovery.Empty);
            var effect=await executor.ExecuteAsync(new LocalEquipmentDurabilityCommand(seq,14),context with {Snapshot=context.Snapshot with {Modules=modules}},default);
            using var prepared=effect.Prepared;Check.True(prepared?.Commit() is null);
            var outcome=(LocalEquipmentDurabilityOutcome)(prepared?.Success.Outcome??effect.Outcome)!;
            if(outcome.Result==LocalEquipmentDurabilityStatus.Applied){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}
            return outcome;
        }
        Check.Equal(LocalEquipmentDurabilityStatus.Applied,(await Apply(324)).Result);
        Check.Equal((ushort)9,LocalItemRules.All(f.Assets).Single().Attributes.Durability);long revision=f.Assets.Revision;
        Check.Equal(LocalEquipmentDurabilityStatus.Replay,(await Apply(324)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalEquipmentDurabilityStatus.Applied,(await Apply(325)).Result);
        Check.Equal((ushort)8,LocalItemRules.All(f.Assets).Single().Attributes.Durability);
        var oldAccount=f.Account;var saved=f.Assets;await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentDurabilityAsync(oldAccount,saved,
            LocalEquipmentDurabilityRules.Plan(oldAccount,saved,new(326,14),run),default);});
    }
    private static async Task QuickSlotCharm()
    {
        var(f,run)=await Create();await using var fixture=f;
        var charmTemplate=new LocalItemTemplate(400360024,LocalItemKind.Equipment,9,64,31,1,100,1,ushort.MaxValue,EquipmentRepairTests.Hash){WornSlotIsNative=true};
        var energyTemplate=charmTemplate with {TemplateId=400360099,CharmEnergy=true};
        var executor=new LocalEquipmentDurabilityExecutor(f.Store,new FoundationExecutor());
        var context=f.Context();
        var modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run);
        var emptyEffect=await executor.ExecuteAsync(new LocalEquipmentDurabilityCommand(400,31),context with {Snapshot=context.Snapshot with {Modules=modules}},default);
        Check.Equal(LocalEquipmentDurabilityStatus.Empty,((LocalEquipmentDurabilityOutcome)emptyEffect.Outcome!).Result);
        Check.True(emptyEffect.Prepared is null);
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new(charmTemplate,1,new(111,100)),new(charmTemplate,1,new(222,100)),new(energyTemplate,1,new(333,100))],new(Gold:10000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var charms=LocalItemRules.All(f.Assets).Where(x=>x.Template.TemplateId==400360024).OrderBy(x=>x.Slot).ToArray();
        var energy=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==400360099);
        var placed=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>
            row.InstanceId==energy.InstanceId?row with {Location=0,Slot=3}
            :row.InstanceId==charms[0].InstanceId?row with {Location=0,Slot=4}
            :row.InstanceId==charms[1].InstanceId?row with {Location=0,Slot=6}:row));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,placed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var bootstrap=new QuickSlotBootstrap(f,executor);
        await using var session=new GameSession(8,bootstrap);
        await f.Reconnect(session.Id);
        bootstrap.Run=run with {Owner=f.Account.OwnerGuid,Epoch=f.Account.Epoch};
        await session.SubmitAsync(new ObserveFrameCommand("CharmBoot"));
        var frames=new List<WirePacket>();
        var route=LocalEquipmentDurabilityModule.Routes([]).Single(r=>r.Key.Opcode==48).Value;
        var routeContext=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await route.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,48,401,false,[31],[]),routeContext,default);
        Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Class);Check.Equal((ushort)14,frames[0].Opcode);
        Check.Equal((byte)0,frames[0].Body[0]);
        f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((ushort)99,LocalItemRules.All(f.Assets).Single(x=>x.Slot==4).Attributes.Durability);
        Check.Equal((ushort)100,LocalItemRules.All(f.Assets).Single(x=>x.Slot==6).Attributes.Durability);
        Check.Equal((ushort)100,LocalItemRules.All(f.Assets).Single(x=>x.Slot==3).Attributes.Durability);
        var repairCatalog=new CharmRepairCatalog(f.Account.Selected!.Town);
        var singleRepaired=LocalEquipmentRepairRules.Plan(f.Account,f.Assets,new(1,0,4,65535,0,0),repairCatalog);
        Check.Equal((ushort)100,LocalItemRules.All(singleRepaired).Single(x=>x.Slot==4).Attributes.Durability);
        var damagedAll=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.Slot==3?x with {Attributes=x.Attributes with {Durability=50}}:x));
        var allRepaired=LocalEquipmentRepairRules.Plan(f.Account,damagedAll,new(2,0,65535,65535,0,0),repairCatalog);
        Check.Equal((ushort)100,LocalItemRules.All(allRepaired).Single(x=>x.Slot==4).Attributes.Durability);
        Check.Equal((ushort)50,LocalItemRules.All(allRepaired).Single(x=>x.Slot==3).Attributes.Durability);
    }
    private sealed record QuickSlotBoot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):IModuleOutcome
    {
        public string Status=>"CharmBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run];
    }
    private sealed class QuickSlotBootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public LocalDungeonState Run {get;set;}=LocalDungeonState.Empty;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CharmBoot"}?ValueTask.FromResult(new CommandEffect("CharmBoot",new QuickSlotBoot(f.Account,f.Assets,Run))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class CharmRepairCatalog(ushort town):ILocalCommerceCatalog
    {
        private readonly EquipmentRepairTests.Catalog _inner=new(town);
        public void RequireNpc(LocalCharacter character,uint npc)=>_inner.RequireNpc(character,npc);
        public void RequireRepair(LocalCharacter character,uint sourceContext)=>_inner.RequireRepair(character,sourceContext);
        public LocalEquipmentRepairDefinition? FindRepair(uint id)=>id==400360024
            ?new(id,EquipmentRepairTests.Hash,20,313807,100,0.08415f):_inner.FindRepair(id);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
    }
}

