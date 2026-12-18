using System.Diagnostics;

namespace Serve100.Infrastructure.Resources;

public sealed record StartupItemMetadataResult(int CarryTemplates,double Milliseconds,
    double PriceWorkerMilliseconds,double QualityWorkerMilliseconds,double MailWorkerMilliseconds);

public sealed partial class LocalCommerceCatalog
{
    /// <summary>Startup-only preparation on immutable templates; publication stays on this owner.</summary>
    public StartupItemMetadataResult PrepareItemMetadata(IEnumerable<uint> roots,LocalPvfItemTemplates items,
        LocalPlayerMailPolicy? mail,LocalOculusBossEquipmentCatalog? mythology=null,
        CancellationToken cancellationToken=default,int concurrency=6)
    {
        cancellationToken.ThrowIfCancellationRequested();
        mail?.RequireSource(_resources);
        var clock=Stopwatch.StartNew();
        // Capture the original sale/target roots before quality sources are registered.
        uint[] original=roots.Distinct().ToArray();
        var saleIds=items.PreparedTemplateIds.ToHashSet();
        var quality=QualityBoxes.BeginPreparation(items,mythology);
        items.RegisterGiftTemplates(QualityBoxes.Templates);
        var carrying=mail?.BeginPreparation();
        long priceTicks=0,qualityTicks=0,mailTicks=0;
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        ResourcePreparationBatch.Run(original.Concat(QualityBoxes.Templates.Select(row=>row.TemplateId)),id=>
        {
            var facts=new ResourceItemFacts(_resources,id);
            long start=Stopwatch.GetTimestamp();
            CommerceItemPreheat? price=null;
            if(saleIds.Contains(id)&&!_preheatedItems.Contains(id))
            {
                if(!isClient110)price=ReadItemPreheat(facts);
                else { try{price=ReadItemPreheat(facts);}catch(InvalidDataException){}catch(FileNotFoundException){} }
            }
            Interlocked.Add(ref priceTicks,Stopwatch.GetTimestamp()-start);start=Stopwatch.GetTimestamp();
            LocalQualityBoxCatalog.PreparedTarget? target=null;
            if(!isClient110)target=quality.Read(facts);
            else { try{target=quality.Read(facts);}catch(InvalidDataException){}catch(FileNotFoundException){} }
            Interlocked.Add(ref qualityTicks,Stopwatch.GetTimestamp()-start);start=Stopwatch.GetTimestamp();
            LocalPlayerMailPolicy.PreparedMailItem? attachment=null;
            if(carrying is not null)
            {
                if(!isClient110)attachment=carrying.Read(facts);
                else { try{attachment=carrying.Read(facts);}catch(InvalidDataException){}catch(FileNotFoundException){} }
            }
            Interlocked.Add(ref mailTicks,Stopwatch.GetTimestamp()-start);
            return (Id:id,Price:price,Target:target,Attachment:attachment);
        },row=>
        {
            if(row.Price is not null)PublishItemPreheat(row.Id,row.Price);
            quality.Merge(row.Target);carrying?.Merge(row.Attachment);
        },cancellationToken,concurrency);
        cancellationToken.ThrowIfCancellationRequested();
        quality.Publish();int count=carrying?.Publish()??0;
        double Milliseconds(long ticks)=>ticks*1000.0/Stopwatch.Frequency;
        return new(count,clock.Elapsed.TotalMilliseconds,Milliseconds(priceTicks),Milliseconds(qualityTicks),Milliseconds(mailTicks));
    }
}
