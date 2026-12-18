using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalExpertJobCatalog : ILocalExpertJobExtractionCatalog
{
    private sealed record ExtractionSnapshot(ImmutableDictionary<byte,LocalExpertJobExtractionRules> Rules,ImmutableDictionary<uint,LocalExpertJobExtractor> Tools);
    private ExtractionSnapshot? _extraction;
    public IEnumerable<uint> ExtractionTemplateIds
    {
        get
        {
            var snapshot=Volatile.Read(ref _extraction);
            return snapshot is null?[]:snapshot.Tools.Keys.Concat(snapshot.Rules.Values.SelectMany(rule=>rule.Rows.Select(row=>row.ItemId)
                .Concat(rule.Additional.Select(row=>row.ItemId)).Concat(rule.BigWin.Select(row=>row.ItemId)))).Distinct().ToArray();
        }
    }
    public int PrepareExtraction()
    {
        lock(_gate)
        {
            if(_extraction is {} ready)return ready.Tools.Count;
            Prepare();var rules=ImmutableDictionary.CreateBuilder<byte,LocalExpertJobExtractionRules>();var tools=ImmutableDictionary.CreateBuilder<uint,LocalExpertJobExtractor>();
            var index=_index();
            foreach(var (job,name) in new (byte,string)[]{(1,"enchanter"),(2,"alchemist"),(4,"doll_controller")})
            {
                string source=_read("character/expertjob/"+name+".exj");rules.Add(job,ParseExtraction(job,source));
                var experience=Numbers(Section(source,"extract exp"),3);Require(experience.Length is >0 and <=768,"extraction tool capacity");
                foreach(var row in experience.Chunk(3))
                {
                    uint id=U(row[0]);Require(id>0&&row[1]>=0&&row[2]>=row[1]&&index.TryGetValue(id,out _),"extractor identity or experience");
                    string item=_read(index[id]);Require(Section(item,"stackable type")=="`[unlimited town and dungeon]` 0","extractor source class");
                    var qualification=Regex.Match(Section(item,"expertjob only"),"^`"+Regex.Escape(name)+"`\\s+([1-9]|1[01])$");
                    Require(qualification.Success&&Section(item,"expert type")=="`["+name+"]`","extractor profession qualification");
                    _=Scalar(item,name+" extraction");
                    byte level=byte.Parse(qualification.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                    Require(_snapshot!.Recipes.Values.Any(recipe=>recipe.Job==job&&recipe.OutputItemId==id&&recipe.RequiredLevel==level),"extractor recipe ownership");
                    Require(tools.TryAdd(id,new(id,job,level,U(row[1]),U(row[2]))),"duplicate extractor");
                }
                Require(rules[job].Rows.All(row=>tools.TryGetValue(row.Tool,out var tool)&&tool.Job==job),"unknown extraction tool row");
            }
            Volatile.Write(ref _extraction,new(rules.ToImmutable(),tools.ToImmutable()));return tools.Count;
        }
    }
    public LocalExpertJobExtractor? FindExtractor(uint template)=>Volatile.Read(ref _extraction)?.Tools.GetValueOrDefault(template);
    public LocalExpertJobExtractionQuote? QuoteExtraction(byte job,uint tool,uint equipment,uint saleGold,byte equipmentState,Random random)
    {
        var snapshot=Volatile.Read(ref _extraction);
        if(snapshot is null||!snapshot.Rules.TryGetValue(job,out var rules)||!snapshot.Tools.TryGetValue(tool,out var extractor)
            ||!Volatile.Read(ref _disassemblyEquipment).TryGetValue(equipment,out var metadata))return null;
        return RollExtraction(rules,extractor,metadata,saleGold,equipmentState,random);
    }
    public static LocalExpertJobExtractionRules ParseExtraction(byte job,string text)
    {
        Require(job is 1 or 2 or 4,"extraction profession");
        var values=Decimals(Section(text,"extraction result"),8);Require(values.Length is >0 and <=32768,"extraction row capacity");
        var rows=ImmutableArray.CreateBuilder<LocalExpertJobExtractionRow>();
        for(int i=0;i<values.Length;i+=8)
        {
            Require(values[i]>0&&values[i+1] is >=0 and <=7&&values[i+2] is >=0 and <=2&&values[i+3]>0&&values[i+4]>0
                &&values[i+7] is >=0 and <=100,"extraction result row");
            rows.Add(new(Integer(values[i]),(byte)Integer(values[i+1]),(byte)Integer(values[i+2]),Integer(values[i+3]),values[i+4],
                Integer(values[i+5]),Integer(values[i+6]),(byte)Integer(values[i+7])));
        }
        Require(rows.Select(row=>(row.Tool,row.Rarity,row.State)).Distinct().Count()==rows.Count,"duplicate extraction result");
        uint basis=0;
        if(job==1)
        {
            var pair=Numbers(Section(text,"enchanter extraction result item"),2);
            Require(pair.Length==2&&pair[0]>0&&pair[1]>0&&rows.All(row=>row.ItemId==pair[0]),"enchanter extraction base");basis=U(pair[1]);
        }
        return new(job,basis,rows.ToImmutable(),DisassemblyPool(Section(text,"additional result")),DisassemblyPool(Section(text,"big win result")));
    }
    // Independently expressed compatibility math from Cec1c/ServerS5A3 catalog.go.
    // The original DNF100 server formula has not been recovered. Extraction pool coefficients multiply
    // equipment grade; disassembly coefficients in the separate quote divide it.
    public static LocalExpertJobExtractionQuote RollExtraction(LocalExpertJobExtractionRules rules,LocalExpertJobExtractor tool,
        LocalExpertJobDisassemblyEquipment equipment,uint saleGold,byte equipmentState,Random random)
    {
        ArgumentNullException.ThrowIfNull(random);Require(tool.Job==rules.Job&&saleGold>0,"extraction owner or sale value");
        var row=rules.Rows.SingleOrDefault(row=>row.Tool==tool.TemplateId&&row.Rarity==equipment.Rarity&&row.State==equipmentState)
            ??throw Invalid("extractor does not support equipment state");
        var products=new Dictionary<uint,uint>();
        void Add(uint id,decimal amount)
        {Require(amount<=uint.MaxValue,"extraction quantity overflow");uint count=checked((uint)Math.Max(1,decimal.Floor(amount)));products[id]=checked(products.GetValueOrDefault(id)+count);}
        Add(row.ItemId,(rules.BaseConstant>0?(decimal)saleGold/rules.BaseConstant:equipment.Grade)*row.Multiplier);
        bool critical=random.Next(10000)<row.BigWinPercent*100;
        var pool=(critical?rules.BigWin:rules.Additional).Where(entry=>entry.Group==(critical?row.BigWinGroup:row.AdditionalGroup)
            &&equipment.Grade>=entry.MinimumGrade&&equipment.Grade<=entry.MaximumGrade).ToArray();
        if(pool.Length>0)
        {
            int pick=random.Next(checked((int)pool.Sum(entry=>(long)entry.Weight)));
            foreach(var entry in pool){if(pick<entry.Weight){Add(entry.ItemId,equipment.Grade*entry.Divisor);break;}pick-=checked((int)entry.Weight);}
        }
        uint experience=checked((uint)random.NextInt64(tool.MinimumExperience,(long)tool.MaximumExperience+1));
        return new(products.OrderBy(pair=>pair.Key).Select(pair=>new LocalExpertJobMaterial(pair.Key,pair.Value)).ToImmutableArray(),experience);
    }
}
