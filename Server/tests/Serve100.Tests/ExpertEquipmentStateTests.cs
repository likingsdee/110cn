using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ExpertEquipmentStateTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Expert complete hidden amplification uses its visible core and retains incomplete input refusals",()=>{Complete();return Task.CompletedTask;});}
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual expert polluted rows require machine4 or upper profession tools",()=>{Actual();return Task.CompletedTask;});
        yield return("Actual complete polluted equipment and three tools preserve atomic storage and stall qualifications",ExpertEquipmentRewardsTests.PollutedStorage);
    }
    private static LocalItemAsset Hidden(LocalItemAsset source)=>source with
    {
        Attributes=source.Attributes with {AmplificationType=0x82,AmplificationValue=40,InitialAmplification=true},
        Raw119=source.Raw119.SetItem(19,0x80).SetItem(20,0).SetItem(21,0)
    };
    private static void Complete()
    {
        var template=new LocalItemTemplate(700,LocalItemKind.Equipment,9,64,17,1,40,1,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var source=Hidden(new(Guid.NewGuid(),template,1,0,9,new(1,40),new byte[119].ToImmutableArray(),[]));
        LocalExpertJobDisassemblyOperations.RequireSource(source,100);
        Check.True(source.Attributes.HasUnidentifiedAmplification);Check.True(!LocalDisassemblySource.From(source).SupportedUpgrade());
        void Reject(LocalItemAsset item)=>Check.Throws<InvalidDataException>(()=>LocalExpertJobDisassemblyOperations.RequireSource(item,100));
        Reject(source with {Attributes=source.Attributes with {InitialAmplification=false}});
        Reject(source with {Attributes=source.Attributes with {AmplificationType=0x80,AmplificationValue=0}});
        Reject(source with {Attributes=source.Attributes with {AmplificationValue=0}});
        Reject(source with {Attributes=source.Attributes with {AmplificationType=0x85}});
        Reject(source with {Raw119=source.Raw119.SetItem(19,0x82).SetItem(20,40)});
        Reject(source with {Raw119=source.Raw119.SetItem(20,40)});
        Reject(source with {Attributes=source.Attributes with {Locked=true}});
        Reject(source with {Attributes=source.Attributes with {ExpiresAt=100}});
        Reject(source with {Template=source.Template with {ResourceExpiration=100}});
        Reject(source with {Attributes=source.Attributes with {DisjointRestricted=true}});
        Reject(source with {Location=2});Reject(source with {Count=0});
        Check.Equal((byte)0x82,source.Attributes.AmplificationType);Check.Equal((ushort)40,source.Attributes.AmplificationValue);
        Check.Equal((byte)0x80,source.Raw119[19]);Check.Equal((byte)0,source.Raw119[20]);
    }
    private static void Actual()
    {
        using var config=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var expert=new LocalExpertJobCatalog(resources);expert.Prepare();expert.PrepareExtraction();expert.PrepareDisassembly([400310334]);
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();commerce.PreheatItems([400310334]);
        var eq=resources.ReadCommerceIndex("equipment").Entries;var stk=resources.ReadIndex("stackable",1048576).Entries;
        LocalItemTemplate Template(uint id,bool gear)
        {
            string path=(gear?eq:stk)[id];
            return gear?LocalPvfItemTemplates.Parse(id,true,resources.ReadText(path,1048576),resources.Probe(path).Sha256)
                :LocalPvfGiftItemTemplates.Parse(id,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256,monsterTemplateSource:true);
        }
        var template=Template(400310334,true);
        var source=Hidden(new(Guid.NewGuid(),template,1,0,9,new(1,template.MaximumDurability),new byte[119].ToImmutableArray(),[]));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[source]};
        var machine=new LocalExpertJobState(3,4,0,300,ImmutableHashSet<uint>.Empty){MachineLevel=4};
        var result=LocalExpertJobDisassemblyOperations.Plan(assets,machine,9,expert,commerce,new Random(9),100);
        Check.True(result.Products.SequenceEqual(new[]{new LocalExpertJobMaterial(10313057,60)}));
        foreach(byte grade in new byte[]{1,3})
            Check.Throws<InvalidDataException>(()=>LocalExpertJobDisassemblyOperations.Plan(assets,machine with {MachineLevel=grade},9,expert,commerce,new Random(9),100));
        foreach(var(job,upper,lower)in new(byte,uint,uint)[]{(1,2600485,2600482),(2,2600466,2600463),(4,2600477,2600474)})
        {
            LocalItemAsset Tool(uint id)=>new(Guid.NewGuid(),Template(id,false),1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
            var tool=Tool(upper);var before=assets with {Items=[source,tool]};
            var state=new LocalExpertJobState(job,7,0,0,ImmutableHashSet<uint>.Empty);
            var plan=LocalExpertJobExtractionOperations.Plan(before,state,9,65,expert,commerce,new Random(9),100);
            var expected=expert.QuoteExtraction(job,upper,source.Template.TemplateId,commerce.SalePrice(source.Template.TemplateId),1,new Random(9))!;
            Check.True(plan.Products.SequenceEqual(expected.Materials));Check.Equal(source,plan.Debit.Expected);Check.Equal(tool,before.Items[1]);
            Check.Throws<InvalidDataException>(()=>LocalExpertJobExtractionOperations.Plan(assets with {Items=[source,Tool(lower)]},state,9,65,expert,commerce,new Random(9),100));
            Check.Throws<InvalidDataException>(()=>LocalExpertJobExtractionOperations.Plan(before,state with {Level=6},9,65,expert,commerce,new Random(9),100));
        }
    }
}
