using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalWeaponRentalCatalog(PvfResourceProvider provider):ILocalWeaponRentalCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private ImmutableArray<LocalWeaponRentalOffer> _offers=[];
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    public uint MaximumPoints {get;private set;}
    public uint GoldPerPoint {get;private set;}
    public uint DungeonClearPoints {get;private set;}
    public IReadOnlySet<uint> ExcludedDungeons {get;private set;}=ImmutableHashSet<uint>.Empty;
    public IEnumerable<LocalItemTemplate> PreparedTemplates=>_offers.Select(o=>o.Template).DistinctBy(t=>t.TemplateId);
    public int Prepare()
    {
        if(!_offers.IsEmpty)return _offers.Length;
        string text=_resources.Text("etc/chnrentsystem/rentsysteminfo.etc");
        uint maximum=uint.Parse(CommerceResourceTexts.Section(text,"limit point").Trim(),CultureInfo.InvariantCulture);
        string charge=CommerceResourceTexts.Block(text,"point charge");
        var prices=Regex.Match(charge,@"^\s*`pdungeon`\s+(\d+)\s+`gold`\s+(\d+)\s*$");
        if(maximum is 0 or >400||!prices.Success||!uint.TryParse(prices.Groups[1].Value,out uint clearPoints)||clearPoints==0||clearPoints>maximum)
            throw new InvalidDataException("Unknown native rental-point policy");
        uint gold=uint.Parse(prices.Groups[2].Value,CultureInfo.InvariantCulture);
        if(gold==0)throw new InvalidDataException("Rental gold quote is absent");
        var sections=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(text,"section")).ToArray();
        if(sections.Length is <7 or >224||sections.Length%7!=0)throw new InvalidDataException("Incomplete rental sections");
        var levels=new Dictionary<int,byte>();
        for(int i=0;i<sections.Length;i+=7)
        {
            // This version's preview declares +7/+3 and a one-day rental.
            if(sections[i+1] is <1 or >100||sections[i+2]!=7||sections[i+3]!=3
                ||sections[i+4]!=1||sections[i+5]!=1||sections[i+6]!=1
                ||!levels.TryAdd(checked((int)sections[i]),checked((byte)sections[i+1])))
                throw new InvalidDataException("Unsupported rental section attributes");
        }
        var result=ImmutableArray.CreateBuilder<LocalWeaponRentalOffer>();
        foreach(Match group in Regex.Matches(text,@"\[group\]\s*`\[([^\]]+)\]`\s+(\d+)\s*\[package selection\]([\s\S]*?)\[/package selection\]\s*\[/group\]"))
        {
            int job=Array.IndexOf(Jobs,group.Groups[1].Value),section=int.Parse(group.Groups[2].Value,CultureInfo.InvariantCulture);
            if(job<0||!levels.TryGetValue(section,out byte min))throw new InvalidDataException("Unknown rental job or section");
            byte max=levels.Values.Where(v=>v>min).DefaultIfEmpty((byte)101).Min();max--;
            var rows=CommerceResourceTexts.Numbers(group.Groups[3].Value).ToArray();
            if(rows.Length==0||rows.Length%2!=0)throw new InvalidDataException("Incomplete rental weapons");
            for(int i=0;i<rows.Length;i+=2)
            {
                uint id=checked((uint)rows[i]),points=checked((uint)rows[i+1]);
                if(points is 0||points>maximum)throw new InvalidDataException("Invalid rental cost");
                string path=_resources.Resolve("equipment",id),definition=_resources.Text(path);
                if(!definition.Contains("24小时",StringComparison.Ordinal)
                    ||CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[trade delete]`"
                    ||CommerceResourceTexts.Section(definition,"equipment grade").Trim()!="`superlative`")
                    throw new InvalidDataException("Rental weapon has an unknown lifetime or ownership policy");
                var template=LocalPvfGiftItemTemplates.Parse(id,true,definition,_resources.Hash(path),
                    LocalPvfItemTemplates.HasQualificationField(definition)?_resources.WeaponRequirementTokens(path):null)
                    with {PvfGiftItem=true,RentalWeapon=true,RelativeLifetimeSeconds=86400};
                if(template.Kind!=LocalItemKind.Weapon||!LocalItemRules.ValidTemplate(template))
                    throw new InvalidDataException("Rental weapon has no complete ordinary template");
                result.Add(new((byte)job,section,id,points,min,max,7,3,template));
            }
        }
        if(result.Count is <1 or >1024||result.Select(o=>(o.Job,o.Section,o.TemplateId)).Distinct().Count()!=result.Count)
            throw new InvalidDataException("Rental catalog is empty, duplicated or exceeds its bound");
        var excluded=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(text,"except dungeon")).Select(n=>checked((uint)n)).ToArray();
        if(excluded.Length>64||excluded.Any(n=>n==0)||excluded.Distinct().Count()!=excluded.Length)
            throw new InvalidDataException("Invalid rental dungeon exclusions");
        ExcludedDungeons=excluded.ToImmutableHashSet();DungeonClearPoints=clearPoints;MaximumPoints=maximum;GoldPerPoint=gold;_offers=result.ToImmutable();return _offers.Length;
    }
    public LocalWeaponRentalOffer Resolve(byte job,byte level,uint template)
        =>_offers.SingleOrDefault(o=>o.Job==job&&o.TemplateId==template&&level>=o.MinimumLevel&&level<=o.MaximumLevel)
            ??throw new InvalidDataException("该武器不属于当前职业和等级的租赁列表");
    public LocalItemTemplate? Template(uint id)=>_offers.FirstOrDefault(o=>o.TemplateId==id)?.Template;
}
