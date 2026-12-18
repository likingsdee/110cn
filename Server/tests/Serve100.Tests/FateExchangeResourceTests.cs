using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Independent focused texts exercise the production startup parser. They are not original-PVF evidence.
internal static class FateExchangeResourceTests
{
    private const string Expiry="2030-11-11 06:00:00";
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate exchange resources freeze both shops seven full acquisition templates and unchanged Fate identity",Frozen);
        yield return("Fate exchange resources reject missing sources remapped members and incomplete merchants",Mappings);
        yield return("Fate exchange resources require actual unique merchant placement and source event shop binding",Merchants);
        yield return("Fate exchange resources reject altered account scope maximum period cost and material quantity",CostsAndLimits);
        yield return("Fate exchange resources enforce acquisition core qualification expiry and unsupported detail boundaries",Acquisition);
        yield return("Fate exchange resources require exact existing common template and release bounded startup inputs",DependencyAndBounds);
    }
    private static string ItemPath(uint id)=>$"stackable/490023001/chn_{id}.stk";
    private static string NpcPath(uint id)=>id==400001285?"npc/400001285_overis_decisionsuntodestiny2_seria.npc"
        :"npc/400001286_overis_decisionsuntodestiny2_town.npc";
    private static string ShopPath(uint id)=>id==400000197?"itemshop/chn_decisionsuntodestiny2_00.shp":"itemshop/chn_decisionsuntodestiny2_01.shp";
    private static string TextHash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r",""))));
    private sealed class Fixture
    {
        public Dictionary<string,string> Texts {get;}=new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string,IReadOnlyDictionary<long,string>> Indices {get;}=new(StringComparer.OrdinalIgnoreCase);
        public LocalFateDefinition Fate {get;set;}
        public Fixture()
        {
            Indices["npc"]=new Dictionary<long,string>{[400001285]=NpcPath(400001285),[400001286]=NpcPath(400001286)};
            Indices["itemshop"]=new Dictionary<long,string>{[400000197]=ShopPath(400000197),[400000199]=ShopPath(400000199)};
            var items=LocalFateExchangeRules.Products.Keys.Append(490023498u).ToDictionary(id=>(long)id,id=>ItemPath(id));
            Indices["stackable"]=items;
            Indices["town"]=new Dictionary<long,string>{[38]="town/focused-seria.twn",[135]="town/focused-camp.twn"};
            Texts[NpcPath(400001285)]="[role]\n`[enter town]` 400001286 `[item shop]` 400000197\n[/role]\n[open visible event]\n4171\n[event id]\n4171\n";
            Texts[NpcPath(400001286)]="[role]\n`[exit town]` 0 `[item shop]` 400000199 `[decisions unto destiny storybook open]` 0\n[/role]\n[open visible event]\n4171\n";
            foreach(var pair in new[]{(Npc:400001285u,Shop:400000197u),(Npc:400001286u,Shop:400000199u)})
                Texts[ShopPath(pair.Shop)]=$"[NPC]\n{pair.Npc}\n[type]\n`[etc shop]`\n[sell info]\n[tab]\n`activity`\n[item list]\n{string.Join(" ",LocalFateExchangeRules.Products.Keys.Order())}\n[/item list]\n[/tab]\n[/sell info]\n[show account common inventory item on itemshop]\n490023498\n[/show account common inventory item on itemshop]\n";
            Texts["town/focused-seria.twn"]="[area]\n1 `focused-seria.map`\n[need level]\n1\n[/area]\n";
            Texts["town/focused-camp.twn"]="[area]\n0 `map/focused-camp.map`\n[need level]\n100\n[/area]\n";
            Texts["map/focused-seria.map"]="[NPC]\n400001285 `[right]` 450 234 0\n[/NPC]\n";
            Texts["map/focused-camp.map"]="[NPC]\n400001286 `[left]` 454 207 0\n400001287 `[right]` 500 207 0\n[/NPC]\n";
            Texts[ItemPath(490023498)]=$"[name]\n`focused material`\n[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[expiration date]\n`{Expiry}`\n[stack in account common item inventory]\n";
            foreach(var pair in LocalFateExchangeRules.Products)
            {
                string type=pair.Key switch {490023509=>"`[etc]` 1",490023510 or 490023514=>"`[booster selection]` 0",490023515=>"`[waste]` 0",_=>"`[booster]` 0"};
                string period=pair.Value.Period switch {0=>"accumulate",1=>"daily",_=>"weekly"};
                Texts[ItemPath(pair.Key)]=$"[name]\n`focused product {pair.Key}`\n[stackable type]\n{type}\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[expiration date]\n`{Expiry}`\n[purchase limit]\n`account` `{period}` 1\n[/purchase limit]\n[need material]\n490023498 {pair.Value.Cost}\n[/need material]\n";
            }
            var material=new LocalItemTemplate(490023498,LocalItemKind.Stackable,121,176,ushort.MaxValue,int.MaxValue,0,1,ushort.MaxValue,
                TextHash(Texts[ItemPath(490023498)])){AccountCommonInventory=true};
            Fate=FateRulesTests.Definition() with {StageBoxes=Enumerable.Range(0,5).ToImmutableDictionary(i=>(uint)(490023499+i),i=>
                new LocalFateBoxRule(new((uint)(490023499+i),LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,Hash),material,10,1))};
        }
        public LocalFateExchangeCatalog Catalog()=>new(Texts,Indices,Fate);
        public void Replace(string path,string from,string to)
        {Check.True(Texts[path].Contains(from,StringComparison.Ordinal),"Focused mutation did not match source");Texts[path]=Texts[path].Replace(from,to,StringComparison.Ordinal);}
        public void Item(uint id,string from,string to)=>Replace(ItemPath(id),from,to);
    }
    private static void Reject(Action<Fixture> mutate)
    {
        var fixture=new Fixture();mutate(fixture);var catalog=fixture.Catalog();
        Check.Throws<InvalidDataException>(()=>catalog.Prepare());Check.True(catalog.Definition is null && catalog.ResourceProbes.IsEmpty);
    }
    private static Task Frozen()
    {
        var fixture=new Fixture();string fateHash=fixture.Fate.ResourceHash;var catalog=fixture.Catalog();Check.True(catalog.Definition is null);
        Check.Equal(1,catalog.Prepare());var definition=catalog.Definition!;LocalFateExchangeRules.ValidateDefinition(definition);
        Check.Equal(2,definition.Shops.Length);Check.Equal(7,definition.Offers.Count);Check.True(definition.ArchivedEventReactivated);
        Check.Equal(fateHash,fixture.Fate.ResourceHash);Check.True(definition.ResourceHash!=fateHash);
        foreach(var pair in definition.Offers)
        {
            Check.Equal(LocalFateExchangeRules.Products[pair.Key],(pair.Value.Cost,pair.Value.Period));
            var template=pair.Value.Product;Check.Equal(pair.Key,template.TemplateId);Check.Equal(LocalItemKind.Stackable,template.Kind);
            Check.True(template.FirstBagSlot==65 && template.LastBagSlot==120 && template.WornSlot==ushort.MaxValue
                && template.MaximumDurability==0 && template.StackLimit==uint.MaxValue && template.MinimumLevel==1 && template.UsableJobs==ushort.MaxValue
                && !template.AccountCommonInventory && !template.FateCollection && template.WeaponQualification==LocalWeaponQualification.Unknown);
            Check.Equal(TextHash(fixture.Texts[ItemPath(pair.Key)]),template.ResourceHash);Check.Equal(Expiry,pair.Value.SourceExpiration);
            Check.Equal(fixture.Fate.StageBoxes[490023499].Reward,pair.Value.Material);
        }
        Check.Equal(16,catalog.ResourceProbes.Length);
        Check.True(catalog.ResourceProbes.All(probe=>!probe.Path.Contains("401590142",StringComparison.Ordinal)
            && !probe.Path.Contains("490023505",StringComparison.Ordinal)),"Acquisition unexpectedly loads child or aura templates");
        var probes=catalog.ResourceProbes;fixture.Texts.Clear();fixture.Indices.Clear();Check.Equal(1,catalog.Prepare());
        Check.True(ReferenceEquals(definition,catalog.Definition));Check.Equal(probes,catalog.ResourceProbes);
        var late=new Fixture();var bound=new LocalFateExchangeCatalog(late.Texts,late.Indices,null);
        Check.Equal(1,bound.Prepare(late.Fate));var prepared=bound.Definition;Check.Equal(1,bound.Prepare(null));
        Check.True(ReferenceEquals(prepared,bound.Definition));
        var namedSelector=new Fixture();namedSelector.Texts[ItemPath(490023514)]+="[booster category name]\n`select job` `male slayer`\n[/booster category name]\n[action usable place]\n`[seria room]` `[village]`\n[/action usable place]\n";
        Check.Equal(1,namedSelector.Catalog().Prepare());
        return Task.CompletedTask;
    }
    private static Task Mappings()
    {
        var empty=new LocalFateExchangeCatalog(new Dictionary<string,string>(),new Dictionary<string,IReadOnlyDictionary<long,string>>(),null);
        Check.Equal(0,empty.Prepare());Check.Equal(0,empty.Prepare());Check.True(empty.Definition is null && empty.ResourceProbes.IsEmpty);
        foreach(string path in new[]{NpcPath(400001285),NpcPath(400001286),ShopPath(400000197),ShopPath(400000199),ItemPath(490023498),
            ItemPath(490023514),"town/focused-seria.twn","map/focused-camp.map"})Reject(f=>f.Texts.Remove(path));
        Reject(f=>((Dictionary<long,string>)f.Indices["stackable"])[490023504]=ItemPath(490023506));
        Reject(f=>((Dictionary<long,string>)f.Indices["npc"])[400001285]=NpcPath(400001286));
        Reject(f=>((Dictionary<long,string>)f.Indices["itemshop"])[400000197]=ShopPath(400000199));
        Reject(f=>((Dictionary<long,string>)f.Indices["town"])[38]="town/../unsafe.twn");
        Reject(f=>f.Indices.Remove("town"));
        return Task.CompletedTask;
    }
    private static Task Merchants()
    {
        Reject(f=>f.Replace(NpcPath(400001285),"`[item shop]` 400000197","`[item shop]` 400000199"));
        Reject(f=>f.Replace(NpcPath(400001286),"`[exit town]` 0","`[exit town]` 38"));
        Reject(f=>f.Replace(NpcPath(400001285),"[event id]\n4171","[event id]\n4172"));
        Reject(f=>f.Replace(NpcPath(400001286),"[open visible event]\n4171","[open visible event]\n0"));
        Reject(f=>f.Replace(ShopPath(400000197),"[NPC]\n400001285","[NPC]\n400001293"));
        Reject(f=>f.Replace(ShopPath(400000199),"490023498\n[/show","490023499\n[/show"));
        Reject(f=>f.Replace(ShopPath(400000197),"490023515\n[/item list]","490023515 490023515\n[/item list]"));
        Reject(f=>f.Replace(ShopPath(400000199),"490023515\n[/item list]","490023516\n[/item list]"));
        Reject(f=>f.Texts[ShopPath(400000197)]+="[price type]\n`gold`\n");
        Reject(f=>f.Replace("town/focused-seria.twn","1 `focused-seria.map`","0 `focused-seria.map`"));
        Reject(f=>f.Replace("map/focused-seria.map","400001285","400001293"));
        Reject(f=>f.Replace("map/focused-seria.map","[/NPC]","400001285 `[left]` 400 200 0\n[/NPC]"));
        Reject(f=>f.Replace("map/focused-camp.map","[/NPC]","[unknown condition]\n4171\n[/unknown condition]\n[/NPC]"));
        var imported=new Fixture();imported.Texts["map/common/focused.map"]=imported.Texts["map/focused-seria.map"];
        imported.Texts["map/focused-seria.map"]="[import script]\n`Common/focused.map`\n";
        var importedCatalog=imported.Catalog();Check.Equal(1,importedCatalog.Prepare());Check.Equal(17,importedCatalog.ResourceProbes.Length);
        var fallback=new Fixture();fallback.Texts["map/common/(r)focused.map"]=fallback.Texts["map/focused-seria.map"];
        fallback.Texts["map/focused-seria.map"]="[import script]\n`Common/focused.map`\n";
        Check.Equal(1,fallback.Catalog().Prepare());
        Reject(f=>{f.Texts["map/common/(f)focused.map"]=f.Texts["map/focused-seria.map"];f.Texts["map/focused-seria.map"]="[import script]\n`Common/focused.map`\n";});
        Reject(f=>{f.Texts["map/common/focused.map"]=f.Texts["map/focused-seria.map"];f.Texts["map/focused-seria.map"]="[import script]\n`Common/focused.map`\n[NPC]\n2 `[left]` 0 0 0\n[/NPC]\n";});
        Reject(f=>f.Texts["map/focused-seria.map"]="[condition]\n[event]\n4171\n"+f.Texts["map/focused-seria.map"]+"[/condition]\n");
        Reject(f=>{f.Texts["map/common/focused.map"]="[import script]\n`Common/next.map`\n";f.Texts["map/common/next.map"]=f.Texts["map/focused-seria.map"];f.Texts["map/focused-seria.map"]="[import script]\n`Common/focused.map`\n";});
        Reject(f=>f.Texts["map/focused-seria.map"]="[import script]\n`Common/missing.map`\n");
        Reject(f=>f.Texts["map/focused-seria.map"]="[import script]\n`focused-seria.map`\n");
        var live=new Fixture();live.Replace("town/focused-camp.twn","map/focused-camp.map","Live/focused-camp.map");
        live.Texts["live/focused-camp.map"]=live.Texts["map/focused-camp.map"];live.Texts.Remove("map/focused-camp.map");
        Check.Equal(1,live.Catalog().Prepare());
        return Task.CompletedTask;
    }
    private static Task CostsAndLimits()
    {
        foreach(var pair in LocalFateExchangeRules.Products)
        {
            uint id=pair.Key;string period=pair.Value.Period switch {0=>"accumulate",1=>"daily",_=>"weekly"};
            foreach(string scope in new[]{"character","account legacy",""})Reject(f=>f.Item(id,"`account` `"+period+"` 1","`"+scope+"` `"+period+"` 1"));
            foreach(string count in new[]{"0","2","-1","1.0","1 1"})Reject(f=>f.Item(id,"`"+period+"` 1","`"+period+"` "+count));
            Reject(f=>f.Item(id,"`"+period+"` 1","`unsupported` 1"));
            foreach(string cost in new[]{"0","-1","1.0","4294967296",(pair.Value.Cost+1).ToString()})
                Reject(f=>f.Item(id,"490023498 "+pair.Value.Cost,"490023498 "+cost));
            Reject(f=>f.Item(id,"490023498 "+pair.Value.Cost,"490023499 "+pair.Value.Cost));
            Reject(f=>f.Item(id,"490023498 "+pair.Value.Cost,"490023498 "+pair.Value.Cost+" 3037 1"));
            Reject(f=>f.Texts[ItemPath(id)]+="[purchase limit]\n`account` `daily` 1\n[/purchase limit]\n");
        }
        return Task.CompletedTask;
    }
    private static Task Acquisition()
    {
        foreach(uint id in LocalFateExchangeRules.Products.Keys)
        {
            Reject(f=>f.Item(id,"[minimum level]\n1","[minimum level]\n100"));
            Reject(f=>f.Item(id,"`[all]`","`[swordman]`"));
            Reject(f=>f.Item(id,"`[account]`","`[free]`"));
            foreach(string expiry in new[]{"2021-11-11 06:00:00","2030-11-11 00:00:00","2030-02-30 06:00:00",""})
                Reject(f=>f.Item(id,Expiry,expiry));
            foreach(string unknown in new[]{"avatar","creature","required job skill","stack in account inventory","stack in account common item inventory","usable period"})
                Reject(f=>f.Texts[ItemPath(id)]+=$"  [{unknown}]\n1\n");
            Reject(f=>f.Texts[ItemPath(id)]+="[stack limit]\n0\n");
            Reject(f=>f.Texts[ItemPath(id)]+="[stack limit]\n");
            Reject(f=>f.Texts[ItemPath(id)]+="[avatar] 1\n");
        }
        Reject(f=>f.Item(490023504,"`[booster]` 0","`[waste]` 0"));
        Reject(f=>f.Item(490023509,"`[etc]` 1","`[etc]` 0"));
        Reject(f=>f.Item(490023510,"`[booster selection]` 0","`[booster]` 0"));
        Reject(f=>f.Item(490023515,"`[waste]` 0","`[waste]` 4"));
        var limited=new Fixture();limited.Texts[ItemPath(490023504)]+="[stack limit]\n2\n";var catalog=limited.Catalog();
        Check.Equal(1,catalog.Prepare());Check.Equal((uint)2,catalog.Definition!.Offers[490023504].Product.StackLimit);
        return Task.CompletedTask;
    }
    private static Task DependencyAndBounds()
    {
        Reject(f=>f.Item(490023498,"[stack in account common item inventory]\n",""));
        Reject(f=>f.Item(490023498,"[stack in account common item inventory]\n","[stack in account common item inventory]\n1\n"));
        Reject(f=>f.Item(490023498,"`[material]` 0","`[material]` 1"));
        Reject(f=>f.Texts[ItemPath(490023498)]+="[explain]\n`changed material source`\n");
        Reject(f=>f.Fate=f.Fate with {ArchivedEventReactivated=false});
        Reject(f=>f.Fate=f.Fate with {Town=f.Fate.Town with {EntryNpc=400001293}});
        Reject(f=>f.Fate=f.Fate with {StageBoxes=f.Fate.StageBoxes.Remove(490023499)});
        Reject(f=>f.Fate=f.Fate with {StageBoxes=f.Fate.StageBoxes.SetItem(490023499,f.Fate.StageBoxes[490023499] with
            {Reward=f.Fate.StageBoxes[490023499].Reward with {WeaponQualification=LocalWeaponQualification.None}})});
        Reject(f=>f.Texts[ItemPath(490023504)]=new string('x',1024*1024+1));
        var before=new Fixture();var first=before.Catalog();Check.Equal(1,first.Prepare());
        var changed=new Fixture();changed.Texts[ItemPath(490023504)]+="[explain]\n`changed acquisition source`\n";
        var second=changed.Catalog();Check.Equal(1,second.Prepare());Check.True(first.Definition!.ResourceHash!=second.Definition!.ResourceHash);
        Check.True(first.Definition.Offers[490023504].Product.ResourceHash!=second.Definition.Offers[490023504].Product.ResourceHash);
        Check.Equal(before.Fate.ResourceHash,changed.Fate.ResourceHash);
        foreach(string field in new[]{"_provider","_fate","_texts","_indices"})
            Check.True(typeof(LocalFateExchangeCatalog).GetField(field,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .GetValue(first) is null,"Prepared exchange retained a startup input");
        return Task.CompletedTask;
    }
}
