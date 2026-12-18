using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ExpertEquipmentRewardsTests
{
    private static void ActualBossSelection(bool stallFirst=false)
    {
        const long now=1770000000;
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var expert=new LocalExpertJobCatalog(resources);expert.Prepare();expert.PrepareExtraction();
        uint[] sources=[10203,10205,10166,20238];expert.PrepareDisassembly(sources);
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();commerce.PreheatItems(sources);
        var eq=resources.ReadCommerceIndex("equipment").Entries;var stk=resources.ReadIndex("stackable",1048576).Entries;
        var definition=expert.FindJob(3)!;var rules=definition.Disassembly!;
        var ids=sources.Concat(LocalSharedMaterialRules.Templates).Concat(rules.Rows.Select(r=>r.ItemId))
            .Concat(rules.Additional.Select(r=>r.ItemId)).Concat(rules.BigWin.Select(r=>r.ItemId)).Append(rules.SelfServiceItem)
            .Concat(new uint[]{2600485,2600466,2600477}).Concat(expert.ExtractionTemplateIds).Distinct();
        var rows=new Dictionary<uint,LocalItemTemplate>();
        foreach(uint id in ids)
        {
            bool gear=eq.ContainsKey(id);string path=(gear?eq:stk)[id];
            rows.Add(id,gear?LocalPvfItemTemplates.Parse(id,true,resources.ReadText(path,1048576),resources.Probe(path).Sha256)
                :LocalPvfGiftItemTemplates.Parse(id,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256,monsterTemplateSource:true));
        }
        var templates=new ActualTemplates(rows);
        var fixture=ExpertJobOperationTests.Fixture(3);
        var state=new LocalExpertJobState(3,4,definition.Levels[2].Experience,
            definition.Repairs.Single(r=>r.Level==4).MaximumDurability,ImmutableHashSet<uint>.Empty){MachineLevel=4};
        var character=fixture.Account.Selected! with {Gameplay=fixture.Account.Selected!.Gameplay with {ExpertJob=state}};
        var account=fixture.Account with {Selected=character,Characters=[character]};
        var owner=Guid.NewGuid();var keeper=character with {Id=127,Revision=0,Name="BossKeeper"};
        var keeperAccount=new LocalAccountSnapshot("cloud:2",owner,1,LocalEntryPhase.TownReady,[keeper],keeper);
        var seller=new LocalSocialParticipant(keeperAccount,new(owner,1,keeper.Id,0,[]));
        var shop=LocalExpertJobShopRules.Open(keeperAccount,3,50,keeper.X,keeper.Y,Guid.NewGuid(),expert);
        foreach(uint id in sources)
        {
            string text=resources.ReadText(eq[id],1048576);
            var metadata=LocalExpertJobCatalog.ParseDisassemblyEquipment(id,text);
            Check.Equal((byte)3,metadata.Rarity);
            Check.Equal(id==10205?(byte)69:id==20238?(byte)5:(byte)64,metadata.Grade);
            Check.Equal(id==10205?(byte)65:id==20238?(byte)1:(byte)60,metadata.MinimumLevel);
            Check.Equal(metadata.Grade,metadata.ResourceGrade);Check.Equal(id!=10166,metadata.BossDrop);
            var stock=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Gold=10000};
            stock=LocalAssetsRules.PlanGrant(account,stock,LocalGiftBoxRules.Grant(templates.Get(id)!,1,DateTimeOffset.FromUnixTimeSeconds(now)));
            stock=LocalItemRules.WithItems(stock,LocalItemRules.All(stock).Select(row=>row with {InstanceId=Guid.NewGuid(),
                Attributes=row.Attributes with {AmplificationType=0,AmplificationValue=0,InitialAmplification=false},
                Raw119=row.Raw119.SetItem(19,0).SetItem(20,0).SetItem(21,0)}));
            var source=LocalItemRules.All(stock).Single();
            byte selected=id is 10203 or 10205?(byte)2:(byte)0;
            var ownRequest=new LocalExpertJobCommand(10,LocalExpertJobOperation.Disassemble,Owner:character.Id){SourceSlots=[source.Slot]};
            void Verify(LocalAssetsSnapshot before,byte expectedState,ILocalExpertJobCatalog? policy=null)
            {
                policy??=expert;
                var own=LocalExpertJobOperations.Plan(account,before,ownRequest,policy,templates,ExpertJobOperationTests.Equipment,commerce,1,now);
                var ownQuote=expert.QuoteDisassembly(id,4,commerce.SalePrice(id),expectedState,new Random(1))!;
                void VerifyOwn()
                {
                    foreach(var item in ownQuote.Materials)
                        Check.True(item.Count==(own.Result.Products.SingleOrDefault(p=>p.ItemId==item.ItemId)?.Count??0),
                            $"self item{id} must select state{expectedState} reward{item.ItemId}");
                    Check.True(LocalItemRules.All(own.Assets).All(row=>row.InstanceId!=source.InstanceId));
                    Check.Equal(own.Result.Products.Single(p=>p.ItemId==3037).Count,
                        LocalItemRules.All(own.Assets).Single(p=>p.Template.TemplateId==3037).Count);
                    LocalExpertJobOperations.ValidatePlan(account,before,own);
                }
                if(!stallFirst)VerifyOwn();
                var request=ownRequest with {Owner=keeper.Id};
                var stall=LocalExpertJobShopRules.Plan(new(account,before),seller,request,shop,policy,templates,
                    ExpertJobOperationTests.Equipment,commerce,1,now);
                var guestQuote=expert.QuoteDisassembly(id,4,commerce.SalePrice(id),expectedState,new Random(1),selfService:false)!;
                foreach(var item in guestQuote.Materials)
                    Check.True(item.Count==(stall.Result.Products.SingleOrDefault(p=>p.ItemId==item.ItemId)?.Count??0),
                        $"stall item{id} must select state{expectedState} reward{item.ItemId}");
                if(stallFirst)VerifyOwn();
                Check.True(stall.Result.Products.All(p=>p.ItemId!=rules.SelfServiceItem));
                Check.Equal(50L,stall.Fee);Check.Equal(9950L,stall.Transfer.SenderNext.Assets!.Gold);
                Check.Equal(50L,stall.Transfer.RecipientNext.Assets!.Gold);
                Check.True(LocalItemRules.All(stall.Transfer.SenderNext.Assets).All(row=>row.InstanceId!=source.InstanceId));
                foreach(var products in new[]{own.Result.Products,stall.Result.Products})
                {
                    Check.Equal(products.Length,products.Select(p=>p.ItemId).Distinct().Count());
                    if(expectedState==2)
                    {
                        Check.Equal(4u,products.SingleOrDefault(p=>p.ItemId==3262)?.Count??0);
                        Check.True(products.All(p=>p.ItemId!=3167),"NPC upper elements must not be added to the boss machine gold pool");
                    }
                }
            }
            Verify(stock,selected);
            var npc=commerce.NpcDisassemblyRewards(id,new Random(1));
            Check.True(npc.TryGetValue(3167,out uint upper)&&upper>0);
            if(selected==2)
            {
                // Synthetic policy-boundary records over the real source and
                // real quantity tables must retain the ordinary state.
                foreach(var unconfirmed in new[]{metadata with {MinimumLevel=59},metadata with {ResourceGrade=0},
                    metadata with {ResourceGrade=59,Grade=59},metadata with {ResourceGrade=201,Grade=201},
                    metadata with {Rarity=2},metadata with {BossDrop=false}})
                    Verify(stock,0,new BossMetadataCatalog(expert,unconfirmed));
                var identified=source with {Attributes=source.Attributes with {AmplificationType=2,AmplificationValue=40},
                    Raw119=source.Raw119.SetItem(19,2).SetItem(20,40).SetItem(21,0)};
                Verify(LocalItemRules.WithItems(stock,[identified]),2);
                var hidden=source with {Attributes=source.Attributes with {AmplificationType=0x82,AmplificationValue=40,InitialAmplification=true},
                    Raw119=source.Raw119.SetItem(19,0x80).SetItem(20,0).SetItem(21,0)};
                Verify(LocalItemRules.WithItems(stock,[hidden]),1);
                foreach(var(job,toolId)in new(byte,uint)[]{(1,2600485),(2,2600466),(4,2600477)})
                {
                    var tool=Source(templates.Get(toolId)!,65);
                    var extracted=LocalExpertJobExtractionOperations.Plan(stock with {Items=stock.Items.Add(tool)},
                        new(job,7,0,0,ImmutableHashSet<uint>.Empty),checked((short)source.Slot),65,expert,commerce,new Random(1),now);
                    var expected=expert.QuoteExtraction(job,toolId,id,commerce.SalePrice(id),0,new Random(1))!;
                    Check.True(extracted.Products.SequenceEqual(expected.Materials));
                }
            }
            Check.True(npc.OrderBy(p=>p.Key).SequenceEqual(commerce.NpcDisassemblyRewards(id,new Random(1)).OrderBy(p=>p.Key)));
        }
    }
    private sealed class BossMetadataCatalog(ILocalExpertJobCatalog inner,LocalExpertJobDisassemblyEquipment item):ILocalExpertJobCatalog
    {
        public LocalExpertJobDefinition? FindJob(byte job)=>inner.FindJob(job);
        public LocalExpertJobRecipe? FindRecipe(uint recipe)=>inner.FindRecipe(recipe);
        public LocalExpertJobRecipe? FindRecipe(byte job,uint index)=>inner.FindRecipe(job,index);
        public LocalExpertJobCard? FindCard(uint card)=>inner.FindCard(card);
        public LocalExpertJobDisassemblyEquipment? FindDisassemblyEquipment(uint template)
            =>template==item.TemplateId?item:inner.FindDisassemblyEquipment(template);
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machine,uint sale,byte state,Random random,bool selfService=true)
            =>inner.QuoteDisassembly(template,machine,sale,state,random,selfService);
    }
}
