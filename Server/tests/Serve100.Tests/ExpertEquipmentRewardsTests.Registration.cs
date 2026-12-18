using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class ExpertEquipmentRewardsTests
{
    private static async Task RegisteredMaterialStorage()
    {
        const uint sourceId=100300212,materialId=10093974;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(110));var token=deadline.Token;
        using var config=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        // A deliberately incomplete startup proves why a direct Parse/Prepare
        // probe cannot represent the Host's earlier purchase-template registration.
        var incomplete=new LocalPvfItemTemplates(resources);incomplete.Prepare([sourceId,materialId,uint.MaxValue]);
        Check.True(incomplete.Get(sourceId) is not null);Check.True(incomplete.Get(materialId) is null);
        Check.True(incomplete.Get(uint.MaxValue) is null);
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();commerce.PreheatItems([sourceId]);
        var expert=new LocalExpertJobCatalog(resources);expert.Prepare();expert.PrepareExtraction();expert.PrepareTemplates();expert.PrepareDisassembly([sourceId]);
        var items=new LocalPvfItemTemplates(resources);
        // Program registers these before both ordinary preparation passes.
        items.RegisterGiftTemplates(commerce.NpcPurchaseTemplates);items.RegisterGiftTemplates(expert.PreparedTemplates);
        items.Prepare(commerce.TemplateIds.Concat(new[]{sourceId}));
        var material=items.Get(materialId)!;
        Check.True(commerce.TemplateIds.Contains(materialId));Check.True(commerce.NpcPurchaseTemplates.Any(t=>t.TemplateId==materialId));
        Check.True(material is {Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,ResourceExpiration:null,RelativeLifetimeSeconds:0,
            DailyDeletion:false,WeeklyDeletionDay:null,FatigueTimeMonthlyDeletion:false,AccountCommonInventory:false});
        Check.Equal(resources.Probe(resources.ReadIndex("stackable",1048576).Entries[materialId]).Sha256,material.ResourceHash);
        Check.True(items.Get(uint.MaxValue) is null);Check.Equal(18345u,commerce.SalePrice(sourceId));
        Check.True(commerce.NpcDisassemblyRewards(sourceId).SequenceEqual(new[]{KeyValuePair.Create(materialId,10u)}));
        var policy=new ActualTemplates(items.PreparedTemplateIds.ToDictionary(id=>id,id=>items.Get(id)!));
        await using var db=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(db);
        var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(policy);
        var buyer=await Create("cloud:1","MaterialBuyer",true);var keeper=await Create("cloud:2","MaterialKeeper",false);
        var expected=LocalItemRules.All(buyer.Assets!).Single(r=>r.Template.TemplateId==materialId);
        Guid mergedUid=expected.InstanceId;Check.Equal(7u,expected.Count);
        var npc=new LocalCommerceExecutor(store,commerce,items,new FoundationExecutor());
        var npcCommand=new LocalDisassembleCommand(701,0,ushort.MaxValue,100000829,[SourceSlot()]);
        commerce.RequireDisassembly(buyer.Account.Selected!,npcCommand.Npc);
        // Failed end-of-transaction writes must retain all three sources and the old stack.
        await Sql("CREATE TRIGGER fixed_material_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='fixed material rollback'");
        try
        {
            var failed=await npc.ExecuteAsync(npcCommand,Context(),token);
            if(failed.Prepared is {} prepared){using(prepared){Check.True(prepared.Commit() is not null);}}
            else Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
        }
        finally{await Sql("DROP TRIGGER fixed_material_failure");}
        Check.True(LocalItemRules.SameAssets(buyer.Assets!,await store.ReadAssetsAsync(buyer.Account,token)));
        var effect=await npc.ExecuteAsync(npcCommand,Context(),token);LocalCommerceReplay npcReplay;
        using(var write=effect.Prepared!)
        {
            Check.True(write is not null);Check.True(write!.Commit() is null);
            var result=(LocalCommerceOutcome)write.Success.Outcome!;Check.Equal(LocalCommerceStatus.Disassembled,result.Result);
            buyer=new(result.Account,result.Assets);npcReplay=result.Replay!;
        }
        AssertStack(17,2);
        var replay=await npc.ExecuteAsync(npcCommand,Context(npcReplay),token);
        Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
        var ownCommand=new LocalExpertJobCommand(702,LocalExpertJobOperation.Disassemble,Owner:buyer.Account.Selected!.Id){SourceSlots=[SourceSlot()]};
        var executor=new LocalExpertJobExecutor(store,expert,items,ExpertJobOperationTests.Equipment,commerce,new FoundationExecutor());
        var ownEffect=await executor.ExecuteAsync(ownCommand,Context(),token);LocalExpertJobReplay ownReplay;
        using(var write=ownEffect.Prepared!)
        {
            Check.True(write is not null);Check.True(write!.Commit() is null);
            var result=(LocalExpertJobOutcome)write.Success.Outcome!;buyer=new(result.Account,result.Assets);ownReplay=result.Replay!;
        }
        AssertStack(27,1);
        var ownAgain=await executor.ExecuteAsync(ownCommand,Context(ownReplay),token);
        Check.True(ownAgain.Prepared is null);Check.True(((LocalExpertJobOutcome)ownAgain.Outcome!).Replayed);
        var shop=LocalExpertJobShopRules.Open(keeper.Account,3,50,keeper.Account.Selected!.X,keeper.Account.Selected.Y,Guid.NewGuid(),expert);
        var shopCommand=new LocalExpertJobCommand(703,LocalExpertJobOperation.Disassemble,Owner:keeper.Account.Selected!.Id){SourceSlots=[SourceSlot()]};
        var plan=LocalExpertJobShopRules.Plan(buyer,keeper,shopCommand,shop,expert,items,ExpertJobOperationTests.Equipment,commerce,9,1770000000);
        using(await store.PrepareSocialTransferAsync(plan.Transfer,token)){}
        Check.True(LocalItemRules.SameAssets(buyer.Assets!,await store.ReadAssetsAsync(buyer.Account,token)));
        using(var write=await store.PrepareSocialTransferAsync(plan.Transfer,token))
        {write.Commit();buyer=write.ProposedSender;keeper=write.ProposedRecipient;}
        AssertStack(37,0);Check.Equal(9950L,buyer.Assets!.Gold);Check.Equal(10050L,keeper.Assets!.Gold);
        Check.True(LocalExpertJobShopRules.IsReplay(buyer,shopCommand));
        var shopReceipt=buyer.Assets.Receipts.Single(p=>p.Key.StartsWith("expert-shop:",StringComparison.Ordinal)).Value;
        Check.True(LocalItemRules.All(keeper.Assets).All(r=>r.Template.TemplateId!=materialId));
        await store.ReleaseOwnerAsync(buyer.Account.OwnerGuid,token);await store.ReleaseOwnerAsync(keeper.Account.OwnerGuid,token);await db.Factory.ClearPoolAsync();
        var cold=new MySqlStateStore(lease);cold.BindAssetCarryPolicy(policy);
        buyer=await Restore("cloud:1");keeper=await Restore("cloud:2");AssertStack(37,0);
        Check.True(LocalItemRules.SameReceipt(shopReceipt,buyer.Assets!.Receipts[shopReceipt.Key]));
        // New owners do not reuse an old session's sequence identity. The saved
        // fact survives, while retrying its consumed source is an inert refusal.
        Check.True(!LocalExpertJobShopRules.IsReplay(buyer,shopCommand));
        var reopened=LocalExpertJobShopRules.Open(keeper.Account,3,50,keeper.Account.Selected!.X,keeper.Account.Selected.Y,Guid.NewGuid(),expert);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobShopRules.Plan(buyer,keeper,shopCommand,reopened,
            expert,items,ExpertJobOperationTests.Equipment,commerce,9,1770000000));
        AssertStack(37,0);Check.Equal(9950L,buyer.Assets.Gold);Check.Equal(10050L,keeper.Assets!.Gold);
        Check.True(LocalItemRules.All(keeper.Assets).All(r=>r.Template.TemplateId!=materialId));

        ushort SourceSlot()=>LocalItemRules.All(buyer.Assets!).First(r=>r.Template.TemplateId==sourceId).Slot;
        void AssertStack(uint count,int sources)
        {
            var row=LocalItemRules.All(buyer.Assets!).Single(r=>r.Template.TemplateId==materialId);
            Check.Equal(mergedUid,row.InstanceId);Check.Equal(count,row.Count);Check.Equal((byte)0,row.Location);Check.True(row.Slot is >=121 and <=176);
            Check.Equal(sources,LocalItemRules.All(buyer.Assets!).Count(r=>r.Template.TemplateId==sourceId));Check.Equal(material.ResourceHash,row.Template.ResourceHash);
        }
        CommandContext Context(IModuleState? replay=null)=>new(buyer.Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),buyer.Account).Add(typeof(LocalAssetsSnapshot),buyer.Assets!)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town){Ready=true})
                .SetItems(replay is null?[]:new[]{KeyValuePair.Create(replay.GetType(),replay)})));
        async Task Sql(string statement){await using var connection=await db.Factory.OpenAsync(token);using var command=connection.CreateCommand();command.CommandText=statement;await command.ExecuteNonQueryAsync(token);}
        async Task<LocalSocialParticipant> Create(string identity,string name,bool seed)
        {
            LocalAccountSnapshot account;using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),identity,token)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){write.Commit();account=write.Proposed;}
            var profile=ExpertJobOperationTests.Fixture(3).Account.Selected!.Gameplay;
            profile=profile with {ExpertJob=profile.ExpertJob! with {Recipes=[]},Quests=profile.Quests with {Cleared=profile.Quests.Cleared.SetItem(12412,1)}};
            var characterTemplate=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            using(var write=await store.PrepareCreateAsync(account,name,characterTemplate with {Gameplay=profile,
                Stats=new(characterTemplate.Stats.Values.SetItem("inventory_limit",10000))},1,token)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){write.Commit();account=write.Proposed;}
            var positioned=account.Selected! with {Town=97,Area=0,Revision=checked(account.Selected!.Revision+1)};
            using(var write=await store.PrepareSaveAsync(account,account with {Selected=positioned,Characters=[positioned]},false,token)){write.Commit();account=write.Proposed;}
            var assets=await store.ReadAssetsAsync(account,token);
            var grants=seed?new[]{sourceId,sourceId,sourceId,materialId}.Select(id=>LocalGiftBoxRules.Grant(items.Get(id)!,id==materialId?7u:1u,DateTimeOffset.FromUnixTimeSeconds(1770000000))).ToImmutableArray():[];
            var next=LocalAssetsRules.PlanChange(account,assets,[],grants,new(Gold:10000));
            using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},next,token))
            {write.Commit();return new(write.ProposedAccount,write.ProposedAssets);}
        }
        async Task<LocalSocialParticipant> Restore(string identity)
        {
            LocalAccountSnapshot account;using(var write=await cold.PrepareLoginAsync(Guid.NewGuid(),identity,token)){write.Commit();account=write.Proposed;}
            using(var write=await cold.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){write.Commit();account=write.Proposed;}
            return new(account,await cold.ReadAssetsAsync(account,token));
        }
    }
}
