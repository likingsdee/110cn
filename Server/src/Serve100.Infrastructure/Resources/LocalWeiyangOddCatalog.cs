using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalWeiyangOddResourceText(string Text,string Hash);

public sealed partial class LocalWeiyangOddCatalog:ILocalWeiyangOddCatalog
{
    public const string Root="etc/gcontents/200618_miangdevilpalace/";
    public const string TemplateRoot="equipment/character/common/odd/";
    private readonly Func<string,LocalWeiyangOddResourceText> read;
    private readonly Func<IReadOnlyDictionary<uint,string>> index;
    private readonly Func<IReadOnlySet<uint>> materials;
    private readonly Func<uint,byte?>? stackableRarity;
    private readonly bool isClient110;
    public bool IsClient110=>isClient110;
    private readonly int scriptBudget;
    private readonly object gate=new();
    private Snapshot? snapshot;
    private sealed record Snapshot(ImmutableDictionary<uint,LocalWeiyangOddTemplate> Templates,
        LocalWeiyangOddOptionResources Options,
        ImmutableDictionary<int,LocalWeiyangOddFloorPool> Floors,LocalWeiyangOddCompoundResources Compound,
        LocalWeiyangOddSealResources Seal,LocalWeiyangOddDisjointResources Disjoint);
    public LocalWeiyangOddCatalog(PvfResourceProvider provider):this(path=>ReadProvider(provider,path),
        ()=>provider.ReadCommerceIndex("equipment").Entries.Where(p=>p.Value.StartsWith(TemplateRoot,StringComparison.OrdinalIgnoreCase))
            .ToDictionary(p=>checked((uint)p.Key),p=>p.Value),
        ()=>provider.ReadCommerceIndex("stackable").Entries.Keys.Select(k=>checked((uint)k)).ToImmutableHashSet(),
        provider.BudgetPolicy.IsClient110,provider.BudgetPolicy.MaxScriptBytes,
        id=>ReadStackableRarity(provider,id)){}
    private static byte? ReadStackableRarity(PvfResourceProvider provider,uint id)
    {
        if(!provider.ReadCommerceIndex("stackable").Entries.TryGetValue(id,out string? path))return null;
        string full=path.StartsWith("stackable/",StringComparison.OrdinalIgnoreCase)?path:"stackable/"+path;
        string text=provider.ReadText(full,provider.BudgetPolicy.MaxScriptBytes);
        string raw=CommerceResourceTexts.Section(text,"rarity").Trim();
        return byte.TryParse(raw,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte rarity)?rarity:null;
    }
    private static LocalWeiyangOddResourceText ReadProvider(PvfResourceProvider provider,string path)
    {
        int budget=provider.BudgetPolicy.MaxScriptBytes;
        return new(provider.ReadText(path,budget),Convert.ToHexString(SHA256.HashData(provider.Read(path,budget))));
    }
    /// <summary>Independent text input for parser verification. Inputs are read only during Prepare and never published.</summary>
    public LocalWeiyangOddCatalog(Func<string,LocalWeiyangOddResourceText> read,Func<IReadOnlyDictionary<uint,string>> index,Func<IReadOnlySet<uint>> materials)
        :this(read,index,materials,false,1024*1024,null){}
    internal LocalWeiyangOddCatalog(Func<string,LocalWeiyangOddResourceText> read,Func<IReadOnlyDictionary<uint,string>> index,Func<IReadOnlySet<uint>> materials,bool isClient110,int scriptBudget=1024*1024,Func<uint,byte?>? stackableRarity=null)
    {this.materials=materials??throw new ArgumentNullException(nameof(materials));this.read=read??throw new ArgumentNullException(nameof(read));this.index=index??throw new ArgumentNullException(nameof(index));this.isClient110=isClient110;this.scriptBudget=Math.Max(1024*1024,scriptBudget);this.stackableRarity=stackableRarity;}
    public void Prepare()
    {
        lock(gate)
        {
            if(snapshot is not null)return;
            var texts=new Dictionary<string,Script>(StringComparer.OrdinalIgnoreCase);long characters=0;
            Script Load(string path)
            {
                if(texts.TryGetValue(path,out var cached))return cached;
                var text=read(path);if(text is null||text.Text is null||text.Text.Length>scriptBudget
                    ||text.Hash is not {Length:64}||!text.Hash.All(Uri.IsHexDigit)
                    ||texts.Count>=4096||(characters+=text.Text.Length)>16*1024*1024)
                    throw new InvalidDataException("Weiyang odd resource identity or preparation budget is invalid");
                return texts[path]=new Script(text.Text,new(path,text.Hash));
            }
            var templates=ImmutableDictionary.CreateBuilder<uint,LocalWeiyangOddTemplate>();
            foreach(var row in index())
            {
                if(row.Key==0||!row.Value.StartsWith(TemplateRoot,StringComparison.OrdinalIgnoreCase)
                    ||!row.Value.EndsWith(".equ",StringComparison.OrdinalIgnoreCase)||row.Value.Contains("..",StringComparison.Ordinal))
                    throw new InvalidDataException("Weiyang odd template path is invalid");
                templates.Add(row.Key,ParseTemplate(row.Key,Load(row.Value)));
            }
            if(templates.Count is 0 or >4096)throw new InvalidDataException("Weiyang odd templates are absent or oversized");
            var definitions=ParseOptions(Load(Root+"odddata.etc"),isClient110);
            var floors=ImmutableDictionary.CreateBuilder<int,LocalWeiyangOddFloorPool>();
            for(int floor=1;floor<=18;floor++)floors.Add(floor,ParseFloor(floor,Load(Root+$"optiondata/floor_{floor}.etc")));
            var compound=ParseCompound(Load(Root+"miangdevilpalacecompounddata.etc"),stackableRarity);
            var seal=ParseSeal(Load(Root+"miangdevilpalacesealingdata.etc"));
            var disjoint=isClient110
                ?ParseDisjointClient110(Load(Root+"miangdevilpalacedisjointdata.etc"))
                :ParseDisjoint(Load(Root+"miangdevilpalacedisjointdata.etc"));
            ValidateReferences(templates.ToImmutable(),definitions.Definitions,floors.Values,compound);
            var materialIndex=materials()??throw new InvalidDataException("Weiyang material index is absent");
            var requiredMaterials=compound.Costs.SelectMany(c=>c.OnlyMaterial.Concat(c.Materials)).Select(m=>m.TemplateId)
                .Concat(seal.Exceptions.Select(c=>c.Material)).Concat(seal.Grades.Select(c=>c.Material))
                .Concat(disjoint.Rewards.Select(r=>r.Reward.TemplateId));
            if(requiredMaterials.Any(id=>id!=0&&!materialIndex.Contains(id)))throw new InvalidDataException("Weiyang cost or reward references an unknown material");
            Volatile.Write(ref snapshot,new(templates.ToImmutable(),definitions,floors.ToImmutable(),compound,seal,disjoint));
        }
    }
    private Snapshot Current()=>Volatile.Read(ref snapshot)??throw new InvalidOperationException("Weiyang odd resources have not been prepared");
    public LocalWeiyangOddTemplate? GetTemplate(uint template)=>Current().Templates.GetValueOrDefault(template);
    public LocalWeiyangOddOptionDefinition? GetOption(string key,string mountingSlot)=>Current().Options.Definitions.GetValueOrDefault((key,mountingSlot));
    public LocalWeiyangOddOptionResources GetOptionResources()=>Current().Options;
    public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>Current().Floors.GetValueOrDefault(floor);
    public LocalWeiyangOddCompoundResources GetCompoundResources()=>Current().Compound;
    public LocalWeiyangOddSealResources GetSealResources()=>Current().Seal;
    public LocalWeiyangOddDisjointResources GetDisjointResources()=>Current().Disjoint;
}
