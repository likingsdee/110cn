using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalQualityBoxTests
{
    private static Task ActualMetadataBatch()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        string sha;
        using(var input=File.OpenRead(config.PvfPath))sha=Convert.ToHexString(SHA256.HashData(input));
        // One read-only archive, no prepared-result/text disk cache. Every run
        // reparses the same records; OS and bounded archive LRUs may be warm.
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:sha,stableSource:true);
        var index=pvf.ReadCommerceIndex("equipment").Entries;
        uint[] sample=index.Keys.Where(id=>id>2).Order().Take(4096).Select(id=>checked((uint)id)).ToArray();
        var items=new LocalPvfItemTemplates(pvf);items.Prepare(sample);
        var sources=new LocalQualityBoxCatalog(pvf);sources.Prepare([],items);items.RegisterGiftTemplates(sources.Templates);
        string? expected=null,expectedCandidates=null;
        foreach(int concurrency in new[]{1,4,6,8})
        {
            var commerce=new LocalCommerceCatalog(pvf);commerce.Prepare();
            var mail=new LocalPlayerMailPolicy(pvf,items);
            var clock=Stopwatch.StartNew();long allocation=GC.GetTotalAllocatedBytes();
            int carry;
            if(concurrency==1)
            {
                foreach(uint id in items.PreparedTemplateIds)commerce.PreheatItem(id);
                commerce.PrepareQualityBoxes(items.PreparedTemplateIds,items);
                var preparation=mail.BeginPreparation();var texts=new CommerceResourceTexts(pvf);
                foreach(uint id in items.PreparedTemplateIds)preparation.Merge(preparation.Read(new(texts,id)));
                carry=preparation.Publish();
            }
            else carry=commerce.PrepareItemMetadata(items.PreparedTemplateIds,items,mail,concurrency:concurrency).CarryTemplates;
            Console.WriteLine($"RESOURCE_METADATA_BENCHMARK sha={sha} concurrency={concurrency} inputs={sample.Length} supported={items.PreparedTemplateIds.Count()} carry={carry} elapsedMs={clock.Elapsed.TotalMilliseconds:F2} allocatedBytes={GC.GetTotalAllocatedBytes()-allocation} workingSet={Environment.WorkingSet}");
            string snapshot=JsonSerializer.Serialize(items.PreparedTemplateIds.Order().Select(id=>new
            {
                Id=id,Sale=Sale(commerce,id),Repair=commerce.FindRepair(id),Quality=commerce.QualityBoxes.Target(id),
                Facts=commerce.QualityBoxes.TargetFacts(id),Weight=mail.ItemWeight(id),Attachment=mail.Attachment(id)
            }));
            if(expected is null)expected=snapshot;else Check.Equal(expected,snapshot);
            var candidates=new List<string>();clock.Restart();allocation=GC.GetTotalAllocatedBytes();
            ResourcePreparationBatch.Run(sample,id=>
            {
                try{return JsonSerializer.Serialize(LocalDungeonDropCatalog.ReadEquipmentCandidate(pvf,id,index[id]));}
                catch(InvalidDataException error){return "rejected:"+id+":"+error.Message;}
            },candidates.Add,concurrency:concurrency);
            Console.WriteLine($"RESOURCE_DROP_BENCHMARK sha={sha} concurrency={concurrency} inputs={sample.Length} elapsedMs={clock.Elapsed.TotalMilliseconds:F2} allocatedBytes={GC.GetTotalAllocatedBytes()-allocation} workingSet={Environment.WorkingSet}");
            string candidateSnapshot=string.Join('\n',candidates);
            if(expectedCandidates is null)expectedCandidates=candidateSnapshot;else Check.Equal(expectedCandidates,candidateSnapshot);
        }
        return Task.CompletedTask;
    }
    private static uint? Sale(LocalCommerceCatalog commerce,uint id)
    {try{return commerce.SalePrice(id);}catch(InvalidDataException){return null;}}
}
