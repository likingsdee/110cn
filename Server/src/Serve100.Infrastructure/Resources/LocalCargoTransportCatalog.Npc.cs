using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCargoTransportCatalog
{
    private const string NpcItemListPath="etc/cargotransportstone_itemlist.etc";
    private NpcRules? _npcQuoteRules;
    public string? NpcQuoteUnavailableReason {get;private set;}
    public LocalNpcCargoTransportQuote? QuoteNpc(uint id)=>Volatile.Read(ref _snapshot).NpcQuotes.GetValueOrDefault(id);
    public LocalNpcCargoTransportQuote? QuoteNpc(uint id,sbyte adjustment)
    {
        var snapshot=Volatile.Read(ref _snapshot);
        if(adjustment==0)return snapshot.NpcQuotes.GetValueOrDefault(id);
        return snapshot.Equipment.GetValueOrDefault(id) is {} equipment&&_npcQuoteRules is {} rules
            ?QuoteNpc(equipment,rules,adjustment):null;
    }
    private sealed record Particular(byte Rarity,byte Level,uint Template,uint Count);
    private sealed record NpcExtras(ImmutableHashSet<uint> Epics,LocalNpcCargoTransportCost? EpicCost,
        ImmutableHashSet<uint> Mythology,ImmutableDictionary<byte,LocalNpcCargoTransportCost> MythologyCosts);
    private sealed record NpcRules(LocalCargoTransportDefinition Definition,string Hash,
        ImmutableDictionary<byte,uint> Souls,ImmutableDictionary<byte,ImmutableArray<float>> SoulWeights,
        uint Chronicle,uint Crystal,ImmutableDictionary<byte,ImmutableArray<float>> CrystalWeights,
        ImmutableArray<float> PieceWeights,ImmutableArray<Particular> Particulars,NpcExtras Extra);
    /// <summary>Uses matched native05A5D430 six-slot pricing; eligibility and NPC presence have their own owners.</summary>
    public static LocalNpcCargoTransportQuote? ReadNpcQuote(LocalCargoTransportEquipment equipment,
        string config,string configHash,string itemList,string itemListHash)
        =>QuoteNpc(equipment,ReadNpcRules(config,configHash,itemList,itemListHash));
    private static NpcRules ReadNpcRules(string config,string hash,string itemList,string itemListHash)
    {
        RequireHash(hash);RequireHash(itemListHash);
        var definition=ReadDefinitions(config,hash).GetValueOrDefault(7)
            ??throw new InvalidDataException("NPC cargo transport definition7 is unavailable");
        var fields=new GiftResourceScript(config).Fields;int start=-1,end=-1;
        for(int i=0;i<fields.Count;i++)
        {
            if(fields[i].Name!="stone type"||fields[i].Value!="7")continue;
            if(start>=0)throw new InvalidDataException("NPC cargo transport definition7 is ambiguous");
            start=i+1;end=start;while(end<fields.Count&&fields[end].Name!="/stone type")end++;
        }
        if(start<0||end>=fields.Count)throw new InvalidDataException("NPC cargo transport definition7 is incomplete");
        var block=fields.Skip(start).Take(end-start).ToArray();
        string Value(string name)=>block.SingleOrDefault(f=>f.Name==name)?.Value
            ??throw new InvalidDataException("NPC cargo transport cost field is absent: "+name);
        var souls=ImmutableDictionary.CreateBuilder<byte,uint>();uint[] values=Numbers(Value("cargo transport stone soul index"));
        if(values.Length%2!=0)throw new InvalidDataException("NPC cargo transport soul identities require pairs");
        for(int i=0;i<values.Length;i+=2)
        {
            RequireCost(values[i+1],1);
            if(values[i]>8||!souls.TryAdd((byte)values[i],values[i+1]))throw new InvalidDataException("NPC cargo transport soul rarity is duplicated or unknown");
        }
        var soulWeights=FamilyWeights(Value("cargo transport stone soul weight"));
        values=Numbers(Value("cargo transport stone chronicle cost"));
        if(values.Length!=1||values[0]>int.MaxValue)throw new InvalidDataException("NPC chronicle soul quantity is malformed");
        uint chronicle=values[0];
        string[] crystals=Tokens(Value("cargo transport stone element crystals cost weight"));
        if(crystals.Length<6||!uint.TryParse(crystals[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint crystal))
            throw new InvalidDataException("NPC cargo transport crystal identity is absent");
        RequireCost(crystal,1);var crystalWeights=FamilyWeights(string.Join(' ',crystals.Skip(1)));
        var pieces=Weights(Value("cargo transport stone epic piece cost weight"));
        if(pieces.Length!=4||pieces.Any(n=>n<0))throw new InvalidDataException("NPC cargo transport epic piece family weights are incomplete");
        values=Numbers(Value("cargo transport stone particular cost"),true);
        if(values.Length%4!=0)throw new InvalidDataException("NPC particular costs require rarity level material count tuples");
        var particular=ImmutableArray.CreateBuilder<Particular>();var keys=new HashSet<(byte,byte)>();
        for(int i=0;i<values.Length;i+=4)
        {
            if(values[i]>8||values[i+1] is 0 or >255||!keys.Add(((byte)values[i],(byte)values[i+1])))
                throw new InvalidDataException("NPC particular cost qualifier is invalid or duplicated");
            RequireCost(values[i+2],values[i+3]);particular.Add(new((byte)values[i],(byte)values[i+1],values[i+2],values[i+3]));
        }
        string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash+"\n"+itemListHash)));
        return new(definition,identity,souls.ToImmutable(),soulWeights,chronicle,crystal,crystalWeights,pieces,particular.ToImmutable(),ReadNpcExtras(itemList));
    }
    private static LocalNpcCargoTransportQuote? QuoteNpc(LocalCargoTransportEquipment equipment,NpcRules rules,sbyte adjustment=0)
    {
        RequireHash(equipment.ResourceHash);
        int family=equipment.EquipmentType switch
        {
            "weapon"=>0,"coat" or "shoulder" or "pants" or "shoes" or "waist"=>1,
            "amulet" or "wrist" or "ring"=>2,"support" or "magic stone" or "earring"=>3,_=>-1
        };
        int effectiveLevel=equipment.MinimumLevel+adjustment;
        var grade=rules.Definition.Grades.SingleOrDefault(g=>effectiveLevel>=g.Minimum&&effectiveLevel<=g.Maximum);
        if(family<0||grade is null||!rules.Definition.RarityWeights.TryGetValue(equipment.Rarity,out uint rarityWeight)
            ||!rules.Souls.TryGetValue(equipment.Rarity,out uint soul)
            ||!rules.SoulWeights.TryGetValue(equipment.Rarity,out var soulWeights)
            ||!rules.CrystalWeights.TryGetValue(equipment.Rarity,out var crystalWeights))return null;
        // Native multiplies the two integer factors before converting their product to single precision.
        float basis=checked((int)checked(grade.Count*rarityWeight));
        var costs=ImmutableArray.CreateBuilder<LocalNpcCargoTransportCost>();
        void Add(uint template,uint count,bool piece=false)
        {if(count==0)return;RequireCost(template,count);costs.Add(new(template,count,piece));}
        uint Quantity(float weight)
        {
            float value=MathF.Truncate(basis*weight);
            if(!float.IsFinite(value)||value<0||value>=2147483648f)throw new InvalidDataException("NPC cargo transport quantity exceeds its native signed range");
            return checked((uint)value);
        }
        Add(soul,equipment.Rarity==5?rules.Chronicle:Quantity(soulWeights[family]));
        Add(rules.Crystal,Quantity(crystalWeights[family]));
        bool listedEpic=equipment.Rarity==4&&rules.Extra.Epics.Contains(equipment.TemplateId);
        // The ID collection suppresses slot2. Particular-cost levels do not affect this branch.
        if(equipment.Rarity==4&&equipment.MinimumLevel>65&&!listedEpic)Add(equipment.TemplateId,Quantity(rules.PieceWeights[family]),true);
        foreach(var row in rules.Particulars.Where(p=>p.Rarity==equipment.Rarity&&p.Level==equipment.MinimumLevel))Add(row.Template,row.Count);
        if(listedEpic&&rules.Extra.EpicCost is {} epic)Add(epic.Template,epic.Count);
        if(equipment.Rarity==7&&rules.Extra.Mythology.Contains(equipment.TemplateId))
            foreach(byte slot in new byte[]{4,5})
            {var item=rules.Extra.MythologyCosts[slot];Add(item.Template,item.Count);}
        var combined=costs.GroupBy(row=>(row.Template,row.EpicPiece)).Select(group=>new LocalNpcCargoTransportCost(group.Key.Template,
            checked((uint)group.Sum(row=>(long)row.Count)),group.Key.EpicPiece)).ToImmutableArray();
        if(combined.IsEmpty)return null;
        return new(equipment.TemplateId,equipment.ResourceHash,rules.Hash,combined);
    }
    private static NpcExtras ReadNpcExtras(string text)
    {
        var fields=new GiftResourceScript(text).Fields;var seen=new HashSet<string>();
        var epics=ImmutableHashSet<uint>.Empty;LocalNpcCargoTransportCost? epicCost=null;
        var mythology=ImmutableHashSet<uint>.Empty;var mythologyCosts=ImmutableDictionary.CreateBuilder<byte,LocalNpcCargoTransportCost>();
        for(int at=0;at<fields.Count;at++)
        {
            var heading=fields[at];
            if(heading.Name is not ("epic item list 100lv" or "mythology item list 100lv")||heading.Value.Length!=0||!seen.Add(heading.Name))
                throw new InvalidDataException("NPC cargo transport has an unknown or repeated supplementary group");
            int end=at+1;while(end<fields.Count&&fields[end].Name!="/"+heading.Name)end++;
            if(end>=fields.Count||fields[end].Value.Length!=0)throw new InvalidDataException("NPC supplementary item group is not closed");
            var block=fields.Skip(at+1).Take(end-at-1).ToArray();
            if(block.Any(f=>f.Name is not ("require item" or "/require item" or "item list" or "/item list"))
                ||block.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))throw new InvalidDataException("NPC supplementary item group has unknown or duplicate fields");
            foreach(var close in block.Where(f=>f.Name.StartsWith('/')))
                if(close.Value.Length!=0||block.LastOrDefault(f=>f.End==close.Start)?.Name!=close.Name[1..])
                    throw new InvalidDataException("NPC supplementary list field close is mismatched");
            string Value(string name)=>block.SingleOrDefault(f=>f.Name==name)?.Value??throw new InvalidDataException("NPC supplementary item group is incomplete");
            var ids=Numbers(Value("item list"),true).ToImmutableHashSet();
            if(ids.Any(id=>id is 0 or uint.MaxValue)||!block.Any(f=>f.Name=="/item list"))throw new InvalidDataException("NPC supplementary item identities are invalid");
            uint[] require=Numbers(Value("require item"));
            if(heading.Name=="epic item list 100lv")
            {
                if(require.Length!=2)throw new InvalidDataException("NPC epic supplementary cost requires one material pair");
                RequireCost(require[0],require[1]);epicCost=new(require[0],require[1]);epics=ids;
            }
            else
            {
                if(require.Length!=6)throw new InvalidDataException("NPC mythology supplementary costs require the two native slots");
                for(int i=0;i<require.Length;i+=3)
                {
                    RequireCost(require[i+1],require[i+2]);
                    if(require[i] is not (4 or 5)||!mythologyCosts.TryAdd((byte)require[i],new(require[i+1],require[i+2])))
                        throw new InvalidDataException("NPC mythology supplementary cost slot is unsupported or duplicated");
                }
                mythology=ids;
            }
            at=end;
        }
        return new(epics,epicCost,mythology,mythologyCosts.ToImmutable());
    }
    private static ImmutableDictionary<byte,ImmutableArray<float>> FamilyWeights(string text)
    {
        string[] raw=Tokens(text);if(raw.Length%5!=0)throw new InvalidDataException("NPC material weights require rarity and four families");
        var result=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<float>>();
        for(int i=0;i<raw.Length;i+=5)
        {
            if(!byte.TryParse(raw[i],NumberStyles.None,CultureInfo.InvariantCulture,out byte rarity)||rarity>8
                ||!result.TryAdd(rarity,Weights(string.Join(' ',raw.Skip(i+1).Take(4)))))
                throw new InvalidDataException("NPC material family rarity is unknown or duplicated");
        }
        return result.ToImmutable();
    }
    private static ImmutableArray<float> Weights(string text)
        =>Tokens(text).Select(value=>float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float weight)&&float.IsFinite(weight)
            ?weight:throw new InvalidDataException("NPC material family weight is invalid")).ToImmutableArray();
    private static string[] Tokens(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static void RequireCost(uint template,uint count)
    {if(template is 0 or uint.MaxValue||count==0||count>int.MaxValue)throw new InvalidDataException("NPC material identity or quantity is unsupported");}
}
