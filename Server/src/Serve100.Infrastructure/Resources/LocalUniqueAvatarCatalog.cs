using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalUniqueAvatarCatalog(PvfResourceProvider provider,LocalAvatarCompoundCatalog inputs,LocalPlayerMailPolicy carrying):ILocalUniqueAvatarCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private readonly Dictionary<byte,LocalUniqueAvatarDefinition> _definitions=[];
    private readonly HashSet<uint> _clones=[];
    private static readonly (string Name,ushort Slot)[] Parts=[("hat",0),("hair",1),("face",2),("coat",3),("pants",4),("shoes",5),("neck",6),("belt",7)];
    public LocalUniqueAvatarDefinition? Definition(byte job){lock(_gate)return _definitions.GetValueOrDefault(job);}
    public LocalAvatarCompoundInput? Input(uint id)=>inputs.Input(id);
    public bool Clone(uint id){lock(_gate)return _clones.Contains(id);}
    public void Prepare(byte job,IEnumerable<uint> materialIds)
    {
        var ids=materialIds.Distinct().ToArray();inputs.Prepare(job,ids);
        lock(_gate)
        {
            foreach(uint id in ids)
            {
                var text=_resources.Text(_resources.Resolve("equipment",id));
                if(new GiftResourceScript(text).Section("item category").Contains("`clear avatar`",StringComparison.Ordinal))_clones.Add(id);
            }
            if(_definitions.ContainsKey(job))return;
            if(job>16||_definitions.Count>=17)throw new InvalidDataException("Unique avatar job exceeds catalog bound");
            string textRules=_resources.Text("etc/chn_compounduniqueavatar.etc");var script=new GiftResourceScript(textRules);
            static uint[] Values(string text)=>Regex.Matches(text,@"\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
                .Select(x=>uint.Parse(x.Value,CultureInfo.InvariantCulture)).ToArray();
            LocalItemTemplate Ordinary(uint id)
            {
                string path=_resources.Resolve("stackable",id);
                return LocalPvfGiftItemTemplates.Parse(id,false,_resources.Text(path),_resources.Hash(path));
            }
            var needs=Values(script.Section("need mystic count info"));var rates=Values(script.Section("upgrade success rate"));
            if(needs.Length!=3||needs.Any(x=>x==0)||rates.Length!=4||rates.Any(x=>x>100))
                throw new InvalidDataException("Unique avatar material/probability table is unsupported");
            int gauge=checked((int)Values(script.Section("upgrade gauge")).Single());
            if(gauge is <1 or >1000)throw new InvalidDataException("Unique avatar gauge exceeds native bounds");
            ImmutableArray<LocalUniqueAvatarReward> Rewards(string name)
            {
                var rows=Values(script.Section(name));
                if(rows.Length==0||rows.Length%3!=0||rows.Length>4096)throw new InvalidDataException("Unique avatar reward triples are incomplete");
                var result=ImmutableArray.CreateBuilder<LocalUniqueAvatarReward>();
                for(int i=0;i<rows.Length;i+=3)
                {
                    if(rows[i+1]==0||rows[i+2]==0)throw new InvalidDataException("Unique avatar reward count/weight is zero");
                    result.Add(new(Ordinary(rows[i]),rows[i+1],rows[i+2]));
                }
                if(result.Sum(x=>(long)x.Weight)>int.MaxValue)throw new InvalidDataException("Unique avatar reward sum overflows");
                return result.ToImmutable();
            }
            var cases=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
            var products=ImmutableArray.CreateBuilder<LocalUniqueAvatarProduct>();
            var seasons=Regex.Matches(textRules,@"\[season\]\s*(\d+)(.*?)\[/season\]",RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            foreach(Match season in seasons)
            {
                int number=int.Parse(season.Groups[1].Value,CultureInfo.InvariantCulture);var seasonScript=new GiftResourceScript(season.Groups[2].Value);
                var targets=Values(seasonScript.Section("target avatar material")).ToImmutableHashSet();
                foreach(var part in Parts)
                {
                    var entries=Values(seasonScript.Section(part.Name+" avatar"));
                    if(entries.Length!=32 && !(isClient110 && entries.Length==34))
                        throw new InvalidDataException("Unique avatar season must contain two entries per native job");
                    if(job*2+1>=entries.Length)continue;
                    for(int clone=0;clone<2;clone++)
                    {
                        uint id=entries[job*2+clone];
                        if(isClient110 && (id==0 || _resources.TryResolve("equipment",id) is null))continue;
                        string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
                        var output=LocalPvfGiftSpecialResources.Parse(id,text,_resources.Hash(path),3,cases:cases);
                        var outputScript=new GiftResourceScript(text);
                        if(outputScript.Section("grade")!="4"||output.Template.WornSlot!=part.Slot||!LocalItemRules.PermitsJob(output.Template.UsableJobs,job)
                            ||output.ResourcePeriod!=0||output.Template.ResourceExpiration is not null||output.Template.RelativeLifetimeSeconds!=0)
                            throw new InvalidDataException("Unique avatar PVF output is not a permanent matching part/job");
                        if(products.Any(x=>x.Season==number&&x.Product.Template.TemplateId==id))throw new InvalidDataException("Unique avatar season repeats an output");
                        var allowed=clone==1?ImmutableHashSet<uint>.Empty:targets;
                        products.Add(new(number,new(output.Template,output.Abilities){Model=3,AttachType=output.AttachType},clone==1,allowed));
                    }
                }
            }
            if(products.Count==0)throw new InvalidDataException("Unique avatar has no supported season");
            var definition=new LocalUniqueAvatarDefinition(Ordinary(needs[0]),needs[1],needs[2],gauge,rates.Select(x=>checked((int)x)).ToImmutableArray(),
                Rewards("mystic material fail reward"),Rewards("avatar material fail reward"),products.ToImmutable());
            // Freeze every possible ordinary result's carry metadata before publishing
            // the rules. Preparing only the selected random reward makes failures intermittent.
            carrying.Prepare(definition.MysticFail.Concat(definition.AvatarFail).Select(x=>x.Template.TemplateId).Append(definition.Material.TemplateId));
            _definitions.Add(job,definition);
        }
    }
}
