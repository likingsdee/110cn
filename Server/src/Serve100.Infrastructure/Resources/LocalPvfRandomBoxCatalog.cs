using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Complete single-result keyed RANDOMBOX sources. Does not open the resulting lucky box.</summary>
public sealed class LocalPvfRandomBoxCatalog:ILocalRandomBoxCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private readonly HashSet<uint> _prepared=[];
    private ImmutableDictionary<uint,LocalRandomBoxDefinition> _definitions=ImmutableDictionary<uint,LocalRandomBoxDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    public LocalPvfRandomBoxCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)){}
    internal LocalPvfRandomBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalRandomBoxDefinition? FindRandomBox(uint template)=>_definitions.GetValueOrDefault(template);
    public IEnumerable<LocalItemTemplate> Templates=>_templates.Values;
    public IReadOnlyDictionary<uint,string> Unavailable=>_unavailable;
    private static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
    {"name","name2","explain","flavor text","grade","rarity","weight","value","usable job","attach type","minimum level",
        "icon","icon mark","field image","stackable type","move wav","stack limit","action type","lucky item list",
        "RANDOMBOX","int data","sealing removal item","action usable place","usable event","need material",
        "expiration date","usable period","daily delete item","weekly delete item"};

    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
            foreach(uint id in roots.Distinct())
            {
                if(_prepared.Contains(id))continue;
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                var script=new GiftResourceScript(_resources.Text(path));
                // Commerce roots also contain ordinary goods and unrelated
                // legacy metadata. Only this source family owns catalog slots.
                if(!script.Fields.Any(field=>field.Name=="stackable type"&&field.Value=="`[random upgradable legacy]` 1"))continue;
                if(_prepared.Count>=4096)throw new InvalidDataException("Random-box source preparation exceeds its bounded snapshot");
                _prepared.Add(id);
                try
                {
                    if(script.Section("stackable type")!="`[random upgradable legacy]` 1"||script.Section("action type")!="`[randombox]` 1")continue;
                    foreach(var field in script.Fields)
                        if(!Fields.Contains(field.Name.TrimStart('/')))throw new InvalidDataException("Random-box source requires an additional verified rule: "+field.Name);
                    if(script.Fields.GroupBy(x=>x.Name,StringComparer.Ordinal).Any(x=>x.Count()!=1))
                        throw new InvalidDataException("Random-box metadata or reward groups are duplicated; the complete source cannot be reduced");
                    RequireBlock(script,"action type");RequireBlock(script,"action usable place");RequireBlock(script,"int data");RequireBlock(script,"sealing removal item");
                    string placePolicy=script.Section("action usable place");
                    bool validPlace=placePolicy=="`[village]` `[seria room]`"
                        ||(_resources.BudgetPolicy.IsClient110 && IsClient110TownOrSeriaPlace(placePolicy));
                    if(!validPlace)
                        throw new InvalidDataException("Random-box place policy is outside the confirmed town/Seria family");
                    if(!ushort.TryParse(script.Section("usable event"),NumberStyles.None,CultureInfo.InvariantCulture,out ushort activity)||activity==0)
                        throw new InvalidDataException("Random-box requires its explicit native activity");
                    var fields=script.Fields.ToArray();
                    int begin=Array.FindIndex(fields,x=>x.Name=="RANDOMBOX"),end=Array.FindIndex(fields,x=>x.Name=="/RANDOMBOX");
                    if(begin<0||end!=begin+5||fields[begin].Value.Length!=0||fields[end].Value.Length!=0
                        ||fields[begin+1].Name!="int data"||fields[begin+2].Name!="/int data"
                        ||fields[begin+3].Name!="sealing removal item"||fields[begin+4].Name!="/sealing removal item")
                        throw new InvalidDataException("Random-box requires the complete fixed reward/material block");
                    uint[] pool=GiftResourceScript.Integers(script.Section("int data"));
                    if(pool.Length!=7||pool[0]!=pool[3]||pool[1]!=1||pool[2]!=0||pool[3] is 0 or uint.MaxValue
                        ||pool[4]==0||pool[5]!=1||pool[6]!=0)
                        throw new InvalidDataException("Random-box requires one complete fixed result; no pool entries may be filtered");
                    uint[] materials=GiftResourceScript.Integers(script.Section("sealing removal item"));
                    if(materials.Length!=5||materials[0]!=2||materials[1] is 0 or uint.MaxValue||materials[1]==id
                        ||materials[2]!=1||materials[3]!=id||materials[4]!=1||pool[3]==id||pool[3]==materials[1])
                        throw new InvalidDataException("Random-box requires exact key/source consumption of one each");
                    if(script.Fields.Any(x=>x.Name=="need material"))
                    {
                        RequireBlock(script,"need material");uint[] price=GiftResourceScript.Integers(script.Section("need material"));
                        if(price.Length==0||price.Length%2!=0||price.Any(x=>x is 0 or >int.MaxValue))
                            throw new InvalidDataException("Random-box NPC acquisition price is malformed");
                    }
                    var source=LocalPvfGiftItemTemplates.Parse(id,false,_resources.Text(path),_resources.Hash(path));
                    string keyPath=_resources.Resolve("stackable",materials[1]);var keyScript=new GiftResourceScript(_resources.Text(keyPath));
                    if(keyScript.Section("stackable type")!="`[material]` 1")
                        throw new InvalidDataException("Random-box key must match the native one-unit material contract");
                    var key=LocalPvfGiftItemTemplates.Parse(materials[1],false,_resources.Text(keyPath),_resources.Hash(keyPath));
                    string rewardPath=_resources.Resolve("stackable",pool[3]);
                    var reward=LocalPvfGiftItemTemplates.Parse(pool[3],false,_resources.Text(rewardPath),_resources.Hash(rewardPath));
                    if(source.Kind!=LocalItemKind.Stackable||key.Kind!=LocalItemKind.Stackable||reward.Kind!=LocalItemKind.Stackable
                        ||source.FirstBagSlot!=65||source.LastBagSlot!=120||reward.FirstBagSlot!=65||reward.LastBagSlot!=120
                        ||source.PetConsumable||key.PetConsumable||reward.PetConsumable||key.AccountCommonInventory||reward.AccountCommonInventory)
                        throw new InvalidDataException("Random-box complete acquisition requires ordinary source, material and reward containers");
                    templates[id]=source;templates[key.TemplateId]=key;templates[reward.TemplateId]=reward;
                    definitions[id]=new(source,key,reward,activity);
                }
                catch(Exception ex) when(ex is InvalidDataException or OverflowException){unavailable[id]=ex.Message;}
            }
            _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();return _definitions.Count;
        }
    }

    private static bool IsClient110TownOrSeriaPlace(string placePolicy)
    {
        var tags=placePolicy.Split('`',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if(tags.Length==0)return false;
        var set=new HashSet<string>(tags,StringComparer.Ordinal);
        return set.Contains("[village]") && set.Contains("[seria room]")
            && set.All(t=>t is "[village]" or "[seria room]" or "[dont use assult]");
    }

    private static void RequireBlock(GiftResourceScript script,string name)
    {
        var fields=script.Fields.ToArray();int at=Array.FindIndex(fields,x=>x.Name==name);
        if(at<0||at+1>=fields.Length||fields[at].Value.Length==0||fields[at+1].Name!="/"+name||fields[at+1].Value.Length!=0)
            throw new InvalidDataException("Random-box resource block is incomplete: "+name);
    }
}
