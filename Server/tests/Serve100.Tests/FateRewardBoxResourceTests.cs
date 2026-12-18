using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Independent focused synthetic scripts exercise the actual startup parser; these are not raw-PVF evidence.
internal static class FateRewardBoxResourceTests
{
    private const string Expiry="2030-11-11 06:00:00";
    private static readonly string Hash=new('A',64);
    private static readonly (uint Source,uint Reward,uint Weight,uint Count)[] Rows=
        [(490023504,490023505,1000,1),(490023506,10319615,1000,50),(490023507,490023508,10000,1)];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate reward box resources freeze three exact exchange sources unique pools and independent use identity",Frozen);
        yield return("Fate reward box resources reject missing remapped identities and complete source template mismatches",Sources);
        yield return("Fate reward box resources enforce single candidate draw weight count and hide integer",Pools);
        yield return("Fate reward box resources freeze ordinary target category ownership qualification expiry and reject special detail",Acquisition);
        yield return("Fate reward box resources preserve child action evidence without enabling transformations or repeated purchase costs",ChildSources);
        yield return("Fate reward box resources release bounded inputs and keep Fate exchange and existing template identities",OwnershipAndIdentity);
    }
    private static string ItemPath(uint id)=>id==10319615?"stackable/10319001/10319615.stk":$"stackable/490023001/chn_{id}.stk";
    private static string TextHash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r",""))));
    private sealed class Fixture
    {
        public Dictionary<string,string> Texts {get;}=new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string,IReadOnlyDictionary<long,string>> Indices {get;}=new(StringComparer.OrdinalIgnoreCase);
        public LocalFateDefinition Fate {get;}=FateRulesTests.Definition();
        public LocalFateExchangeDefinition Exchange {get;set;}
        public Fixture()
        {
            Indices["stackable"]=Rows.SelectMany(row=>new[]{row.Source,row.Reward}).ToDictionary(id=>(long)id,ItemPath);
            foreach(var row in Rows)
            {
                var price=LocalFateExchangeRules.Products[row.Source];
                string period=price.Period switch {0=>"accumulate",1=>"daily",_=>"weekly"};
                Texts[ItemPath(row.Source)]=Core(row.Source,"booster","account")+$"[expiration date]\n`{Expiry}`\n"
                    +$"[booster info]\n[etc]\n1 {row.Reward} {row.Weight} {row.Count}\n[/etc]\n[/booster info]\n"
                    +$"[hide booster info]\n1\n[purchase limit]\n`account` `{period}` 1\n[/purchase limit]\n"
                    +$"[need material]\n490023498 {price.Cost}\n[/need material]\n";
            }
            Texts[ItemPath(490023505)]=Core(490023505,"etc","account")+$"[expiration date]\n`{Expiry}`\n"
                +"[string data]\n`focused target action`\n[/string data]\n[action type]\n`[change to max ability]`\n[/action type]\n"
                +"[except input item]\n[action usable place]\n`[village]` `[seria room]` `[dont use assult]`\n[/action usable place]\n";
            Texts[ItemPath(490023508)]=Core(490023508,"waste","trade")+"[price]\n0\n[action type]\n`[transformation mythology]` 283\n[/action type]\n"
                +"[transformation mythology info]\n"+string.Concat(Enumerable.Range(0,6).Select(i=>$"[transformation input]\n{100050897+i}\n[/transformation input]\n"
                    +$"[transformation output]\n{100050897+i} 100 {100312842+i} 100\n[/transformation output]\n"))
                +"[/transformation mythology info]\n[additional effect ani]\n`equipment/character/Effect/100Lv_mythology.ani`\n"
                +$"[expiration date]\n`{Expiry}`\n[except input item]\n[action usable place]\n`[seria room]` `[village]`\n[/action usable place]\n";
            Texts[ItemPath(10319615)]=Core(10319615,"material","trade")+"[need material]\n490023247 1\n[/need material]\n";
            var material=new LocalItemTemplate(490023498,LocalItemKind.Stackable,121,176,ushort.MaxValue,int.MaxValue,0,1,ushort.MaxValue,Hash)
                {AccountCommonInventory=true};
            var offers=LocalFateExchangeRules.Products.ToImmutableDictionary(pair=>pair.Key,pair=>new LocalFateExchangeOffer(
                new(pair.Key,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,
                    Texts.TryGetValue(ItemPath(pair.Key),out var text)?TextHash(text):Hash),material,pair.Value.Cost,pair.Value.Period,Expiry));
            Exchange=new([new(400001285,400000197,38,1),new(400001286,400000199,135,0)],offers,new('E',64),true);
        }
        private static string Core(uint id,string type,string attach)=>$"[name]\n`focused item {id}`\n[stackable type]\n`[{type}]` 0\n"
            +$"[attach type]\n`[{attach}]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n";
        public LocalFateRewardBoxCatalog Catalog()=>new(Texts,Indices,Exchange);
        public void Item(uint id,string from,string to)
        {string path=ItemPath(id);Check.True(Texts[path].Contains(from,StringComparison.Ordinal),"Focused mutation did not match");Texts[path]=Texts[path].Replace(from,to,StringComparison.Ordinal);}
        public void RefreshSource(uint id)
        {var offer=Exchange.Offers[id];Exchange=Exchange with {Offers=Exchange.Offers.SetItem(id,offer with {Product=offer.Product with {ResourceHash=TextHash(Texts[ItemPath(id)])}})};}
    }
    private static void Reject(Action<Fixture> mutate,bool refresh=false)
    {
        var fixture=new Fixture();mutate(fixture);
        if(refresh)foreach(var row in Rows)fixture.RefreshSource(row.Source);
        var catalog=fixture.Catalog();Check.Throws<InvalidDataException>(()=>catalog.Prepare());
        Check.True(catalog.Definition is null && catalog.ResourceProbes.IsEmpty,"Failed preparation published partial facts");
    }
    private static Task Frozen()
    {
        var fixture=new Fixture();var catalog=fixture.Catalog();Check.True(catalog.Definition is null);
        Check.Equal(1,catalog.Prepare());var definition=catalog.Definition!;LocalFateRewardBoxRules.ValidateDefinition(definition);
        Check.Equal(3,definition.Boxes.Count);Check.True(definition.ArchivedEventReactivated);Check.Equal(6,catalog.ResourceProbes.Length);
        foreach(var row in Rows)
        {
            var rule=definition.Boxes[row.Source];Check.True(ReferenceEquals(fixture.Exchange.Offers[row.Source].Product,rule.Source));
            Check.Equal(row.Reward,rule.Reward.TemplateId);Check.Equal(row.Count,rule.RewardCount);Check.Equal(1,rule.HideBoosterInfo);
            Check.Equal(row.Reward==490023505?(byte)5:(byte)1,rule.RewardAttachType);
            Check.Equal(LocalItemKind.Stackable,rule.Reward.Kind);Check.Equal(uint.MaxValue,rule.Reward.StackLimit);
            Check.True(rule.Reward.FirstBagSlot==(row.Reward==10319615?121:65) && rule.Reward.LastBagSlot==(row.Reward==10319615?176:120)
                && rule.Reward.WornSlot==ushort.MaxValue && rule.Reward.MaximumDurability==0 && rule.Reward.MinimumLevel==1
                && rule.Reward.UsableJobs==ushort.MaxValue && !rule.Reward.AccountCommonInventory && !rule.Reward.FateCollection
                && rule.Reward.WeaponQualification==LocalWeaponQualification.None);
            Check.Equal(TextHash(fixture.Texts[ItemPath(row.Reward)]),rule.Reward.ResourceHash);
        }
        Check.True(definition.ResourceHash!=fixture.Exchange.ResourceHash && definition.ResourceHash!=fixture.Fate.ResourceHash);
        Check.True(catalog.ResourceProbes.All(probe=>probe.Format=="synthetic"),"Synthetic fixture claimed raw evidence");
        return Task.CompletedTask;
    }
    private static Task Sources()
    {
        var empty=new LocalFateRewardBoxCatalog(new Dictionary<string,string>(),new Dictionary<string,IReadOnlyDictionary<long,string>>(),null);
        Check.Equal(0,empty.Prepare());Check.Equal(0,empty.Prepare());Check.True(empty.Definition is null && empty.ResourceProbes.IsEmpty);
        foreach(uint id in Rows.SelectMany(row=>new[]{row.Source,row.Reward}))
        {
            Reject(f=>f.Texts.Remove(ItemPath(id)));
            Reject(f=>((Dictionary<long,string>)f.Indices["stackable"]).Remove(id));
            Reject(f=>((Dictionary<long,string>)f.Indices["stackable"])[id]="stackable/other.stk");
        }
        Reject(f=>f.Indices.Remove("stackable"));Reject(f=>f.Exchange=f.Exchange with {ArchivedEventReactivated=false});
        Reject(f=>f.Exchange=f.Exchange with {Offers=f.Exchange.Offers.Remove(490023507)});
        Reject(f=>((Dictionary<long,string>)f.Indices["stackable"])[10319615]="stackable/../10319615.stk");
        foreach(var row in Rows)
        {
            Reject(f=>f.Texts[ItemPath(row.Source)]+="[explain]\n`source changed after exchange preparation`\n");
            Reject(f=>{var offer=f.Exchange.Offers[row.Source];f.Exchange=f.Exchange with {Offers=f.Exchange.Offers.SetItem(row.Source,
                offer with {Product=offer.Product with {WeaponQualification=LocalWeaponQualification.None}})};});
            Reject(f=>{var offer=f.Exchange.Offers[row.Source];f.Exchange=f.Exchange with {Offers=f.Exchange.Offers.SetItem(row.Source,
                offer with {Product=offer.Product with {StackLimit=7}})};});
        }
        return Task.CompletedTask;
    }
    private static Task Pools()
    {
        foreach(var row in Rows)
        {
            string pool=$"1 {row.Reward} {row.Weight} {row.Count}";
            foreach(string changed in new[]{"",$"0 {row.Reward} {row.Weight} {row.Count}",$"2 {row.Reward} {row.Weight} {row.Count}",
                $"1 {row.Reward+1} {row.Weight} {row.Count}",$"1 {row.Reward} 0 {row.Count}",$"1 {row.Reward} {row.Weight+1} {row.Count}",
                $"1 {row.Reward} {row.Weight} 0",$"1 {row.Reward} {row.Weight} {row.Count+1}",pool+$" {row.Reward} {row.Weight} {row.Count}"})
                Reject(f=>f.Item(row.Source,pool,changed),refresh:true);
            Reject(f=>f.Item(row.Source,"[hide booster info]\n1","[hide booster info]\n-1"),refresh:true);
            Reject(f=>f.Item(row.Source,"[hide booster info]\n1","[hide booster info]\n0"),refresh:true);
            Reject(f=>f.Item(row.Source,"[hide booster info]\n1","[hide booster info]\n4294967295"),refresh:true);
            Reject(f=>f.Item(row.Source,"[booster info]\n","[booster info]\n999\n"),refresh:true);
            Reject(f=>f.Item(row.Source,"[/booster info]\n",""),refresh:true);
            Reject(f=>f.Texts[ItemPath(row.Source)]+="[booster info]\n[etc]\n"+pool+"\n[/etc]\n[/booster info]\n",refresh:true);
        }
        // A single candidate with weight10000 is deterministic and does not require renormalization to1000.
        Check.Equal(1,new Fixture().Catalog().Prepare());
        return Task.CompletedTask;
    }
    private static Task Acquisition()
    {
        foreach(var row in Rows)
        {
            uint id=row.Reward;string type=id==490023505?"etc":id==490023508?"waste":"material";
            Reject(f=>f.Item(id,$"`[{type}]` 0",$"`[{type}]` 1"));
            Reject(f=>f.Item(id,"[minimum level]\n1","[minimum level]\n100"));
            Reject(f=>f.Item(id,"`[all]`","`[swordman]`"));
            Reject(f=>f.Item(id,id==490023505?"`[account]`":"`[trade]`","`[free]`"));
            Reject(f=>f.Texts[ItemPath(id)]+="[stack limit]\n0\n");Reject(f=>f.Texts[ItemPath(id)]+="[stack limit]\n\n");
            foreach(string tag in new[]{"avatar","creature","artifact","required job skill","stack in account inventory",
                "stack in account common item inventory","usable period","durability"})
                Reject(f=>f.Texts[ItemPath(id)]+=$"[{tag}]\n1\n");
            Reject(f=>f.Texts[ItemPath(id)]+="[avatar] 1\n");
        }
        foreach(uint id in new uint[]{490023505,490023508})
        {
            foreach(string expiry in new[]{"2021-11-11 06:00:00","2030-02-30 06:00:00",""})Reject(f=>f.Item(id,Expiry,expiry));
            Reject(f=>f.Item(id,$"[expiration date]\n`{Expiry}`\n",""));
        }
        Reject(f=>f.Texts[ItemPath(10319615)]+=$"[expiration date]\n`{Expiry}`\n");
        Reject(f=>f.Texts[ItemPath(10319615)]+="[expiration date]\n");
        var limited=new Fixture();limited.Texts[ItemPath(10319615)]+="[stack limit]\n99\n";
        var catalog=limited.Catalog();Check.Equal(1,catalog.Prepare());Check.Equal((uint)99,catalog.Definition!.Boxes[490023506].Reward.StackLimit);
        return Task.CompletedTask;
    }
    private static Task ChildSources()
    {
        Reject(f=>f.Item(490023505,"`[change to max ability]`","`[unknown]`"));
        Reject(f=>f.Item(490023505,"[except input item]\n","[except input item]\n123\n"));
        Reject(f=>f.Item(490023508,"[price]\n0","[price]\n1"));
        Reject(f=>f.Item(490023508,"`[transformation mythology]` 283","`[transformation mythology]` 284"));
        Reject(f=>f.Item(490023508,"100050897 100 100312842 100","100050897 0 100312842 100"));
        Reject(f=>f.Item(490023508,"[/transformation mythology info]","[price]\n0\n[/transformation mythology info]"));
        Reject(f=>f.Item(10319615,"490023247 1","490023247 2"));
        var fixture=new Fixture();var catalog=fixture.Catalog();Check.Equal(1,catalog.Prepare());
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,0,Hash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character){Cera=9};
        foreach(var row in Rows)
        {
            var source=new LocalItemAsset(Guid.NewGuid(),fixture.Exchange.Offers[row.Source].Product,2,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
                {Items=[source],Gold=100,Coin=7,Cera=9};
            var body=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(body,65);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),1);
            var plan=LocalFateRewardBoxRules.Plan(account,before,catalog.Definition!,new(1,65,1,body.ToImmutableArray()));
            var target=plan.Next.Items.Single(item=>item.Template.TemplateId==row.Reward);
            Check.Equal(row.Count,target.Count);Check.Equal((byte)0,target.Location);Check.True(LocalItemRules.OrdinaryNew(target));
            Check.Equal(before.Gold,plan.Next.Gold);Check.Equal(before.Coin,plan.Next.Coin);Check.Equal(before.Cera,plan.Next.Cera);
            Check.Equal((uint)1,plan.Next.Items.Single(item=>item.InstanceId==source.InstanceId).Count);
            Check.True(plan.Next.Items.All(item=>!item.Template.AccountCommonInventory),"Opening tried to debit exchange or child purchase material");
        }
        return Task.CompletedTask;
    }
    private static Task OwnershipAndIdentity()
    {
        var fixture=new Fixture();var fate=fixture.Fate;var exchange=fixture.Exchange;var stages=fate.StageBoxes;
        var first=fixture.Catalog();Check.Equal(1,first.Prepare());var definition=first.Definition!;var probes=first.ResourceProbes;
        var expected=LocalPvfItemTemplates.Parse(10319615,false,fixture.Texts[ItemPath(10319615)],TextHash(fixture.Texts[ItemPath(10319615)]));
        Check.Equal(expected,definition.Boxes[490023506].Reward);
        foreach(string field in new[]{"_provider","_exchange","_texts","_indices"})
            Check.True(typeof(LocalFateRewardBoxCatalog).GetField(field,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .GetValue(first) is null,"Prepared reward catalog retained a startup input");
        fixture.Texts.Clear();fixture.Indices.Clear();Check.Equal(1,first.Prepare());Check.Equal(1,first.Prepare(null));
        Check.True(ReferenceEquals(definition,first.Definition));Check.Equal(probes,first.ResourceProbes);
        Check.True(ReferenceEquals(stages,fate.StageBoxes));Check.Equal(fate.ResourceHash,fixture.Fate.ResourceHash);Check.Equal(exchange.ResourceHash,fixture.Exchange.ResourceHash);
        var changed=new Fixture();changed.Texts[ItemPath(490023505)]+="[explain]\n`different frozen child source`\n";
        var second=changed.Catalog();Check.Equal(1,second.Prepare());Check.True(definition.ResourceHash!=second.Definition!.ResourceHash);
        Check.Equal(exchange.ResourceHash,changed.Exchange.ResourceHash);Check.Equal(fate.ResourceHash,changed.Fate.ResourceHash);
        var late=new Fixture();var bound=new LocalFateRewardBoxCatalog(late.Texts,late.Indices,null);Check.Equal(1,bound.Prepare(late.Exchange));
        Reject(f=>f.Texts[ItemPath(490023508)]=new string('x',1024*1024+1));
        var extra=new Fixture();extra.Texts["stackable/unreferenced.stk"]=new string('x',1024*1024+1);Check.Equal(1,extra.Catalog().Prepare());
        return Task.CompletedTask;
    }
}
