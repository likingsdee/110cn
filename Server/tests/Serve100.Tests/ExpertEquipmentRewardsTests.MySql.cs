using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class ExpertEquipmentRewardsTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("Actual expert fixed rewards and three extractions commit once, roll back and restore; stall fees exclude own bonus",Storage);
        yield return ("Actual boss unique state2 source rolls back commits once and cold restores through the expert writer",()=>StorageCore(false,boss:true));
        yield return ("Actual Host registration delivers Anton fixed material through NPC own and paid stall inventory transactions",RegisteredMaterialStorage);
    }
    private sealed class ActualTemplates(IReadOnlyDictionary<uint,LocalItemTemplate> rows):ILocalItemTemplates,ILocalPlayerMailPolicy
    {
        public LocalItemTemplate? Get(uint id)=>rows.GetValueOrDefault(id);
        public long GoldCarryLimit(byte level)=>1_000_000_000;
        public long ItemWeight(uint id)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>null;
    }
    private static Task Storage()=>StorageCore(false);
    internal static Task PollutedStorage()=>StorageCore(true);
    private static async Task StorageCore(bool polluted,bool boss=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=deadline.Token;
        using var config=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var expert=new LocalExpertJobCatalog(resources);expert.Prepare();expert.PrepareExtraction();
        uint sourceId=boss?10203u:400310334u;
        uint[] sources=[sourceId,20238];expert.PrepareDisassembly(sources);
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();commerce.PreheatItems(sources);
        var equipmentIndex=resources.ReadCommerceIndex("equipment").Entries;var stackable=resources.ReadIndex("stackable",1048576).Entries;
        var disassembly=expert.FindJob(3)!.Disassembly!;
        var ids=expert.ExtractionTemplateIds.Concat(sources).Concat(LocalSharedMaterialRules.Templates)
            .Concat(disassembly.Rows.Select(r=>r.ItemId)).Concat(disassembly.Additional.Select(r=>r.ItemId))
            .Concat(disassembly.BigWin.Select(r=>r.ItemId)).Append(disassembly.SelfServiceItem).Append(10313057u).Distinct();
        var rows=new Dictionary<uint,LocalItemTemplate>();
        foreach(uint id in ids)
        {
            bool gear=equipmentIndex.ContainsKey(id);string path=(gear?equipmentIndex:stackable)[id];
            rows.Add(id,gear?LocalPvfItemTemplates.Parse(id,true,resources.ReadText(path,1048576),resources.Probe(path).Sha256)
                :LocalPvfGiftItemTemplates.Parse(id,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256,monsterTemplateSource:true));
        }
        var templates=new ActualTemplates(rows);
        foreach(var(job,toolId)in new(byte,uint)[]{(3,0),(1,2600485),(2,2600466),(4,2600477)})
        {
            if(boss&&job!=3)continue;
            await using var db=await MySqlTestDatabase.CreateAsync(token);
            await using var lease=await MySqlLocalEntryTests.Activate(db);
            var store=new MySqlStateStore(lease);var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
            var definition=expert.FindJob(job)!;byte level=(byte)(job==3?(polluted||boss?4:1):7);
            var state=new LocalExpertJobState(job,level,level==1?0:definition.Levels[level-2].Experience,
                job is 1 or 3?definition.Repairs.Single(r=>r.Level==level).MaximumDurability:(ushort)0,ImmutableHashSet<uint>.Empty)
                {MachineLevel=job is 1 or 3?level:(byte)1};
            var gameplay=ExpertJobOperationTests.Fixture(job).Account.Selected!.Gameplay with {ExpertJob=state};
            var characterTemplate=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=gameplay};
            using(var create=await store.PrepareCreateAsync(account,"ExpertReal"+job,characterTemplate,1,token)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token))
            {select.Commit();account=select.Proposed;}
            var before=await store.ReadAssetsAsync(account,token);
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            var sourceGrant=LocalGiftBoxRules.Grant(templates.Get(sourceId)!,1,DateTimeOffset.FromUnixTimeSeconds(1770000000));
            if(polluted)
            {
                var raw=sourceGrant.Raw119;
                if(!raw.IsDefaultOrEmpty)raw=raw.SetItem(19,0x80).SetItem(20,0).SetItem(21,0);
                sourceGrant=sourceGrant with {Attributes=sourceGrant.Attributes with {AmplificationType=0x82,AmplificationValue=40,InitialAmplification=true},Raw119=raw};
            }
            grants.Add(sourceGrant);
            if(job==3)grants.Add(LocalGiftBoxRules.Grant(templates.Get(20238)!,1,DateTimeOffset.FromUnixTimeSeconds(1770000000)));
            if(toolId!=0)grants.Add(LocalGiftBoxRules.Grant(templates.Get(toolId)!,1,DateTimeOffset.FromUnixTimeSeconds(1770000000)));
            var granted=LocalAssetsRules.PlanChange(account,before,[],grants.ToImmutable(),new(Gold:10000));
            using(var seed=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Level=100},granted,token))
            {seed.Commit();account=seed.ProposedAccount;before=seed.ProposedAssets;}
            if(job==3&&!boss)ActualStall(account,before,expert,commerce,templates);
            var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==sourceId);
            if(polluted)
            {
                Check.True(source.Attributes.InitialAmplification);Check.Equal((byte)0x82,source.Attributes.AmplificationType);
                Check.Equal((ushort)40,source.Attributes.AmplificationValue);Check.Equal((byte)0x80,source.Raw119[19]);Check.Equal((byte)0,source.Raw119[20]);
            }
            var tool=toolId==0?null:LocalItemRules.All(before).Single(r=>r.Template.TemplateId==toolId);
            var request=job==3?new LocalExpertJobCommand(1,LocalExpertJobOperation.Disassemble,Owner:account.Selected!.Id){SourceSlots=[source.Slot]}
                :new LocalExpertJobCommand(1,LocalExpertJobOperation.Extract,SourceSlot:(short)source.Slot){ToolSlot=tool!.Slot,RequestJob=job};
            var plan=LocalExpertJobOperations.Plan(account,before,request,expert,templates,ExpertJobOperationTests.Equipment,commerce,boss?1:7,1770000000);
            if(boss)
            {
                Check.Equal(4u,plan.Result.Products.SingleOrDefault(p=>p.ItemId==3262)?.Count??0);
                Check.True(plan.Result.Products.All(p=>p.ItemId!=3167));
            }
            if(job==3)
            {
                using(await store.PrepareExpertJobAsync(account,before,plan,token)){}
                Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,token)));
                await using var connection=await db.Factory.OpenAsync(token);using var sql=connection.CreateCommand();
                sql.CommandText="CREATE TRIGGER fail_expert_fixed BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='fixed reward rollback'";
                await sql.ExecuteNonQueryAsync(token);
                try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var denied=await store.PrepareExpertJobAsync(account,before,plan,token);});}
                finally{sql.CommandText="DROP TRIGGER fail_expert_fixed";await sql.ExecuteNonQueryAsync(token);}
                Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,token)));
            }
            var executor=new LocalExpertJobExecutor(store,expert,templates,ExpertJobOperationTests.Equipment,commerce,new FoundationExecutor(),()=>DateTimeOffset.FromUnixTimeSeconds(1770000000));
            CommandContext Context(LocalExpertJobReplay? replay=null)=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),before)
                .SetItems(replay is null?[]:new[]{KeyValuePair.Create<Type,IModuleState>(typeof(LocalExpertJobReplay),replay)})));
            var effect=await executor.ExecuteAsync(request,Context(),token);LocalExpertJobReplay receipt;
            using(var prepared=effect.Prepared!)
            {
                Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
                var outcome=(LocalExpertJobOutcome)prepared.Success.Outcome!;account=outcome.Account;before=outcome.Assets!;receipt=outcome.Replay!;
            }
            var replayEffect=await executor.ExecuteAsync(request,Context(receipt),token);
            Check.True(replayEffect.Prepared is null);Check.True(((LocalExpertJobOutcome)replayEffect.Outcome!).Replayed);
            Check.True(LocalItemRules.All(before).All(r=>r.InstanceId!=source.InstanceId));
            if(tool is not null)Check.True(LocalItemRules.Same(tool,LocalItemRules.All(before).Single(r=>r.InstanceId==tool.InstanceId)));
            if(job==3&&boss)Check.True(LocalItemRules.All(before).Any(r=>r.Template.TemplateId is 3262 or 3167));
            else if(job==3)Check.Equal(60u,LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10313057).Count);
            else Check.True(LocalItemRules.All(before).All(r=>r.Template.TemplateId!=10313057));
            Check.Equal(10000L,before.Gold);var savedState=account.Selected!.Gameplay.ExpertJob!;
            await store.ReleaseOwnerAsync(account.OwnerGuid,token);
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),token)){login.Commit();account=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token))
            {select.Commit();account=select.Proposed;}
            await db.Factory.ClearPoolAsync();var cold=new MySqlStateStore(lease);var restored=await cold.ReadAssetsAsync(account,token);
            Check.True(LocalExpertJobRules.Same(savedState,account.Selected!.Gameplay.ExpertJob));
            Check.True(LocalItemRules.SameAssets(before,restored with {Owner=before.Owner,Epoch=before.Epoch}));
        }
    }
    private static void ActualStall(LocalAccountSnapshot customer,LocalAssetsSnapshot assets,LocalExpertJobCatalog expert,
        LocalCommerceCatalog commerce,ActualTemplates templates)
    {
        var definition=expert.FindJob(3)!;var state=new LocalExpertJobState(3,9,definition.Levels[7].Experience,
            definition.Repairs.Single(r=>r.Level==9).MaximumDurability,ImmutableHashSet<uint>.Empty){MachineLevel=9};
        var owner=Guid.NewGuid();var keeper=customer.Selected! with {Id=127,Revision=0,Name="RealKeeper",Gameplay=customer.Selected.Gameplay with {ExpertJob=state}};
        var keeperAccount=new LocalAccountSnapshot("cloud:2",owner,1,LocalEntryPhase.TownReady,[keeper],keeper);
        var seller=new LocalSocialParticipant(keeperAccount,new(owner,1,keeper.Id,0,[]));
        var buyer=new LocalSocialParticipant(customer,assets);
        var shop=LocalExpertJobShopRules.Open(keeperAccount,3,50,keeper.X,keeper.Y,Guid.NewGuid(),expert);
        var normal=LocalItemRules.All(assets).Single(r=>r.Template.TemplateId==20238);
        int seed=Enumerable.Range(0,1000).First(n=>new Random(n).Next(10000) is >=900 and <1400);
        var request=new LocalExpertJobCommand(3,LocalExpertJobOperation.Disassemble,Owner:keeper.Id){SourceSlots=[normal.Slot]};
        var plan=LocalExpertJobShopRules.Plan(buyer,seller,request,shop,expert,templates,ExpertJobOperationTests.Equipment,commerce,seed,1770000000);
        var quote=expert.QuoteDisassembly(20238,9,commerce.SalePrice(20238),0,new Random(seed),selfService:false)!;
        foreach(var item in quote.Materials)Check.Equal(item.Count,plan.Result.Products.Single(p=>p.ItemId==item.ItemId).Count);
        Check.True(plan.Result.Products.All(p=>p.ItemId!=2610045));Check.Equal(50L,plan.Fee);
        Check.Equal(9950L,plan.Transfer.SenderNext.Assets!.Gold);Check.Equal(50L,plan.Transfer.RecipientNext.Assets!.Gold);
        var fixedSource=LocalItemRules.All(assets).Single(r=>r.Template.TemplateId==400310334);
        var fixedPlan=LocalExpertJobShopRules.Plan(buyer,seller,request with {Sequence=4,SourceSlots=[fixedSource.Slot]},shop,
            expert,templates,ExpertJobOperationTests.Equipment,commerce,seed,1770000000);
        Check.True(fixedPlan.Result.Products.SequenceEqual(new[]{new LocalExpertJobMaterial(10313057,60)}));
        if(fixedSource.Attributes.HasUnidentifiedAmplification)
        {
            var low=keeper with {Gameplay=keeper.Gameplay with {ExpertJob=state with {MachineLevel=3,Durability=definition.Repairs.Single(r=>r.Level==3).MaximumDurability}}};
            var lowAccount=keeperAccount with {Selected=low,Characters=[low]};
            var lowSeller=seller with {Account=lowAccount};
            Check.Throws<InvalidDataException>(()=>LocalExpertJobShopRules.Plan(buyer,lowSeller,request with {SourceSlots=[normal.Slot,fixedSource.Slot]},
                shop,expert,templates,ExpertJobOperationTests.Equipment,commerce,seed,1770000000));
            Check.Equal(10000L,assets.Gold);Check.Equal(2,LocalItemRules.All(assets).Count(r=>r.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment));
        }
        Check.Throws<InvalidDataException>(()=>LocalExpertJobShopRules.Plan(buyer,seller,request,shop with {Epoch=shop.Epoch+1},
            expert,templates,ExpertJobOperationTests.Equipment,commerce,seed,1770000000));
        Check.Equal(10000L,assets.Gold);Check.Equal(state,keeper.Gameplay.ExpertJob!);
    }
}
