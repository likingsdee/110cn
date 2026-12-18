using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCashAvatarCatalog
{
    private ImmutableDictionary<uint,LocalAvatarBoxDefinition> _giftBoxes=ImmutableDictionary<uint,LocalAvatarBoxDefinition>.Empty;
    private IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> _giftAbilityCases=ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>.Empty;
    private readonly object _giftPrepareGate=new();
    private HashSet<uint> _giftAttempted=[];
    public LocalAvatarBoxDefinition? FindBox(uint template)=>_giftBoxes.GetValueOrDefault(template);
    private void PrepareBoxes(IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
    {
        _giftAbilityCases=cases;
        PrepareGiftBoxesCore([LocalAvatarBoxRules.AutumnBox]);
    }
    public int PrepareGiftBoxes(IEnumerable<uint> sourceIds)
    {
        lock(_giftPrepareGate)
        {
            if(!_prepared)Prepare();
            return PrepareGiftBoxesCore(sourceIds);
        }
    }
    private sealed record CachedAvatarBoxBatch(Dictionary<uint,LocalAvatarBoxDefinition> Boxes);
    private int PrepareGiftBoxesCore(IEnumerable<uint> sourceIds)
    {
        var resources=_resources??throw new InvalidOperationException("Gift box preparation requires its resource owner");
        var attempted=new HashSet<uint>(_giftAttempted);
        var pending=new List<uint>();
        foreach(uint sourceId in sourceIds.Distinct())
        {
            if(attempted.Contains(sourceId))continue;
            if(attempted.Count>=32768)throw new InvalidDataException("Avatar gift source preparation exceeds its template budget");
            attempted.Add(sourceId);
            pending.Add(sourceId);
        }
        if(pending.Count==0)return _giftBoxes.Count;
        CachedAvatarBoxBatch ParsePending()
        {
            bool isClient110=resources.BudgetPolicy.IsClient110;
            var found=new Dictionary<uint,LocalAvatarBoxDefinition>();
            (uint Id,LocalAvatarBoxDefinition? Box) ParseOne(uint sourceId)
            {
                string? path=resources.TryResolve("stackable",sourceId);if(path is null)return (sourceId,null);
                string text=resources.Text(path);
                if(!text.Contains("[booster select category]",StringComparison.OrdinalIgnoreCase))return (sourceId,null);
                try
                {
                    return (sourceId,ParseAvatarBox(sourceId,text,resources.Hash(path),id=>
                    {
                        string equipment=resources.Resolve("equipment",id);
                        return(resources.Text(equipment),resources.Hash(equipment));
                    },_giftAbilityCases,isClient110));
                }
                catch(InvalidDataException){return (sourceId,null);}
            }
            if(pending.Count>128)
                ResourcePreparationBatch.Run(pending,ParseOne,row=>{if(row.Box is not null)found[row.Id]=row.Box;});
            else
                foreach(uint sourceId in pending){var row=ParseOne(sourceId);if(row.Box is not null)found[row.Id]=row.Box;}
            return new(found);
        }
        var batch=pending.Count>1
            ?resources.Cached("cash-avatar-boxes-v3",CommerceResourceTexts.KeyHash(pending),ParsePending,replaceCategory:pending.Count>=4096)
            :ParsePending();
        if(batch.Boxes.Count>0)
        {
            var next=_giftBoxes.ToBuilder();
            foreach(var (id,box) in batch.Boxes)next[id]=box;
            _giftBoxes=next.ToImmutable();
        }
        _giftAttempted=attempted;return _giftBoxes.Count;
    }
    public static LocalAvatarBoxDefinition ParseAvatarBox(string definition,string hash,
        Func<uint,(string Definition,string Hash)> read,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
        =>ParseAvatarBox(LocalAvatarBoxRules.AutumnBox,definition,hash,read,cases);
    public static LocalAvatarBoxDefinition ParseAvatarBox(uint sourceId,string definition,string hash,
        Func<uint,(string Definition,string Hash)> read,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases,bool isClient110=false)
    {
        var source=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(sourceId,false,definition,hash,isClient110:isClient110);
        var skeleton=LocalPvfGiftBoxCatalog.Parse(source,definition,(id,count,reason)=>new(id,count,null,reason),resolveSpecial:null,isClient110:isClient110);
        if(skeleton.SelectionCount<0)throw new InvalidDataException("Avatar selection requires explicit resource categories");
        if(!skeleton.Materials.IsEmpty || skeleton.UsableFrom is not null || skeleton.Usage is not null || skeleton.MaximumLevel!=byte.MaxValue
            || skeleton.SetEpicExchangeInstanceType || skeleton.SetDisjointInstanceType || skeleton.SetBanTransportStone)
            throw new InvalidDataException("Avatar source usage policy requires the complete generic gift command");
        var categories=ImmutableArray.CreateBuilder<LocalAvatarBoxCategory>();
        var templates=new Dictionary<(uint,uint),LocalAvatarBoxProduct>();
        foreach(Match block in Regex.Matches(definition,@"(?ims)^\[booster select category\]\s*(.*?)^\[/booster select category\]",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            string content=block.Groups[1].Value;
            var header=Regex.Match(content,@"^\s*(\d+)\s+(\d+)\s+");
            if(!header.Success || !byte.TryParse(header.Groups[1].Value,out byte index)
                || !byte.TryParse(header.Groups[2].Value,out byte color)
                || categories.Any(c=>c.Index==index && c.Color==color))
                throw new InvalidDataException("Avatar box category identity is invalid");
            string remainder=content[header.Length..];
            var avatar=Regex.Match(remainder,@"\A\s*\[avatar\]\s*(.*?)\[/avatar\]\s*\z",RegexOptions.Singleline);
            if(!avatar.Success)throw new InvalidDataException("Avatar box contains unsupported reward kinds");
            var values=avatar.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                .Select(value=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:throw new InvalidDataException("Avatar box reward row is invalid")).ToArray();
            if(values.Length is <4 or >1020 || values.Length%4!=0)
                throw new InvalidDataException("Avatar box category requires complete bounded reward tuples");
            var products=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();
            for(int i=0;i<values.Length;i+=4)
            {
                uint id=values[i],model=values[i+2];
                if(values[i+1]!=1 || values[i+3]!=0 || model is not (3 or 4))
                    throw new InvalidDataException("Avatar box count, period or model is unsupported");
                if(!templates.TryGetValue((id,model),out var product))
                {
                    var resource=read(id);
                    var special=LocalPvfGiftSpecialResources.Parse(id,resource.Definition,resource.Hash,model,values[i+3],cases,isClient110:isClient110);
                    if(special.Template.Kind!=LocalSpecialItemKind.Avatar)
                        throw new InvalidDataException("Avatar box reward is not a complete avatar");
                    product=new(special.Template,special.Abilities){Model=special.Model,ResourcePeriod=special.ResourcePeriod,AttachType=special.AttachType,AllowsUnselectedAbility=special.AllowsUnselectedAbility};
                    templates.Add((id,model),product);
                }
                products.Add(product);
            }
            if(products.Select(p=>p.Template.TemplateId).Distinct().Count()!=products.Count
                || skeleton.SelectionCount==0 && products.Select(p=>p.Template.WornSlot).Distinct().Count()!=products.Count
                || skeleton.SelectionCount>products.Count)
                throw new InvalidDataException("Avatar box category repeats costume parts");
            categories.Add(new(index,color,products.ToImmutable()));
        }
        var shape=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(definition,"booster category num"));
        int expected=shape.Length==0?categories.Count:shape[0] switch
        {0=>1,1=>checked((int)Math.Max(1,shape[1])),2=>checked((int)(Math.Max(1,shape[1])*Math.Max(1,shape[2]))),
            _=>throw new InvalidDataException("Avatar box category dimensions are invalid")};
        if(categories.Count==0 || categories.Count!=skeleton.Categories.Length || categories.Count!=expected)
            throw new InvalidDataException("Avatar box resource categories are incomplete");
        return new(source,categories.ToImmutable()){SelectionCount=skeleton.SelectionCount};
    }
}
