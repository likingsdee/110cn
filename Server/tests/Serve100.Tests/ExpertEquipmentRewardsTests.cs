using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ExpertEquipmentRewardsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Expert machine9 root big-win bonus belongs only to the owner's own machine",()=>{OwnMachineBonus();return Task.CompletedTask;});
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual boss unique machine selection uses the gold pool for self and stalls without duplicate ordinary rewards",()=>{ActualBossSelection();return Task.CompletedTask;});
        yield return ("Actual boss unique stall selection checks the customer reward before the owner's own machine",()=>{ActualBossSelection(stallFirst:true);return Task.CompletedTask;});
        yield return ("Actual expert independent equipment retains fixed replacement and profession extraction products",()=>{ActualIndependent();return Task.CompletedTask;});
    }
    private sealed class ThresholdRandom:Random
    { public override int Next(int max)=>max==10000?1000:max-1; }
    private static void OwnMachineBonus()
    {
        const string job="[skill]\n194 1\n[/skill]\n[expertness exp]\n20 0 `first` 133 0 `second`\n[/expertness exp]\n[endurance initial value]\n300\n[endurance repair cost]\n10000 300 15000 400\n[/endurance repair cost]";
        string text=job+"\n"+LocalExpertJobDisassemblyResourceTests.Text.Replace("[/disjoint result]","8 1 0 3037 1.62 1 1 9\n[/disjoint result]");
        const string root="[expertjob level limit]\n1 20 2 20\n[/expertjob level limit]\n[disjointer big win rate]\n9 5\n[/disjointer big win rate]";
        var rules=LocalExpertJobCatalog.ParseJob(3,text,root).Disassembly!;
        var equipment=new LocalExpertJobDisassemblyEquipment(100,1,90,false);
        var own=LocalExpertJobCatalog.RollDisassembly(rules,equipment,9,13680,0,new ThresholdRandom());
        Check.Equal(310u,own.Materials.Single(m=>m.ItemId==3033).Count);
        var guest=LocalExpertJobCatalog.RollDisassembly(rules,equipment,9,13680,0,new ThresholdRandom(),selfService:false);
        Check.Equal(11u,guest.Materials.Single(m=>m.ItemId==3033).Count);
        var otherGrade=LocalExpertJobCatalog.RollDisassembly(rules,equipment,7,13680,0,new ThresholdRandom());
        Check.Equal(11u,otherGrade.Materials.Single(m=>m.ItemId==3033).Count);
        foreach(string invalid in new[]{"9 5 9 5","0 5","9 101","9 -1"})
            Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseJob(3,text,root.Replace("9 5",invalid)));
    }
    private static LocalItemAsset Source(LocalItemTemplate template,ushort slot=9)
        =>new(Guid.NewGuid(),template,1,0,slot,new(0,template.MaximumDurability),new byte[119].ToImmutableArray(),[]);
    private static void ActualIndependent()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();
        var expert=new LocalExpertJobCatalog(resources);expert.Prepare();Check.Equal(18,expert.PrepareExtraction());
        uint[] inputs=[10400,101020542,400310334];expert.PrepareDisassembly(inputs);commerce.PreheatItems(inputs);
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        var stackable=resources.ReadIndex("stackable",1048576).Entries;
        LocalItemTemplate Template(uint id,bool gear)
        {
            string path=(gear?equipment:stackable)[id];
            return gear?LocalPvfItemTemplates.Parse(id,true,resources.ReadText(path,1048576),resources.Probe(path).Sha256)
                :LocalPvfGiftItemTemplates.Parse(id,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256,monsterTemplateSource:true);
        }
        foreach(var (id,result,count) in new[]{(101020542u,10161538u,4u),(400310334u,10313057u,60u)})
        {
            var source=Source(Template(id,true));var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[source]};
            var machine=new LocalExpertJobState(3,1,0,300,ImmutableHashSet<uint>.Empty){MachineLevel=1};
            Check.Equal(count,commerce.NpcDisassemblyRewards(id,new Random(7))[result]);
            foreach(bool self in new[]{true,false})
            {
                var plan=LocalExpertJobDisassemblyOperations.Plan(assets,machine,9,expert,commerce,new Random(7),100,self);
                Check.True(plan.Products.SequenceEqual(new[]{new LocalExpertJobMaterial(result,count)}));
                Check.Equal(source,plan.Debit.Expected);Check.True(plan.DurabilityLoss is >=1 and <=3);
            }
            foreach(var(job,toolId)in new(byte,uint)[]{(1,2600485),(2,2600466),(4,2600477)})
            {
                var tool=Source(Template(toolId,false),65);var withTool=assets with {Items=[source,tool]};
                var state=new LocalExpertJobState(job,7,0,0,ImmutableHashSet<uint>.Empty);
                var plan=LocalExpertJobExtractionOperations.Plan(withTool,state,9,65,expert,commerce,new Random(7),100);
                var expected=expert.QuoteExtraction(job,toolId,id,commerce.SalePrice(id),0,new Random(7))!;
                Check.True(plan.Products.SequenceEqual(expected.Materials));
                Check.True(plan.Products.All(p=>p.ItemId!=result));Check.Equal(source,plan.Debit.Expected);
                Check.Equal(tool,withTool.Items[1]);
            }
        }
        var ordinary=Source(Template(10400,true));
        var control=LocalExpertJobDisassemblyOperations.Plan(new(Guid.NewGuid(),1,1,0,[]){Items=[ordinary]},
            new(3,1,0,300,ImmutableHashSet<uint>.Empty){MachineLevel=1},9,expert,commerce,new Random(7),100);
        Check.True(control.Products.Any(p=>p.ItemId==3037));
        Check.True(control.Products.Any(p=>LocalSharedMaterialRules.Templates.Skip(6).Contains(p.ItemId)));
    }
}
