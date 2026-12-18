using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic resources, real business executor and isolated SQLite; no client or player saves.
internal static class EmblemPurchaseTests
{
    private static readonly string Hash=new('A',64);
    private static readonly uint[] Ids=Enumerable.Range(0,4).SelectMany(group=>Enumerable.Range(0,5).Select(i=>(uint)(2500000+group*10000+i))).ToArray();
    private static LocalItemTemplate Emblem(uint id=2500000,uint limit=1)=>new(id,LocalItemKind.Stackable,289,360,ushort.MaxValue,limit,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,Hash);
    private static LocalItemTemplate Material=>new(200,LocalItemKind.Stackable,121,176,ushort.MaxValue,1,0,1,1,Hash);
    private sealed class Items : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>Ids.Contains(id)?Emblem(id):id==120?Weapon:id==200?Material:null;}
    private sealed class Catalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)
        {RequireNpc(c,npc);if(shop!=33 || !Ids.Contains(id))throw new InvalidDataException("Unknown synthetic emblem offer");return new(id,10000,false);}
        public void RequireNpc(LocalCharacter c,uint npc)
        {if(npc!=30 || c.Town!=40 || c.Area!=3 || c.Level<17 || c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3159)==0)throw new InvalidDataException("Synthetic Daphne area is not eligible");}
        public LocalCashOffer ResolveCash(LocalCharacter c,uint commodity)=>throw new InvalidDataException("No synthetic cash product");
        public uint SalePrice(uint id)=>0;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException("No synthetic recipe");
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem native17 buy body and pinned Daphne catalog reject wrong area prerequisites phases and special product rules",ResourceCatalog);
        yield return("Emblem real SQLite purchase uses first289 separate from full ordinary bags with exact fee replay rollback and restart",Purchase);
        yield return("Emblem fixed72 slots stay open with expansion0 or24 and full page rejection never charges",Capacity);
    }
    private static void Sql(string path,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
    }
    private static async Task<LocalGmGameTests.Fixture> New(string name)
    {
        var f=await LocalGmGameTests.New("emblem-"+name);
        var character=f.Account.Selected! with {Level=17,Gameplay=f.Account.Selected.Gameplay with {Quests=f.Account.Selected.Gameplay.Quests with
            {Cleared=f.Account.Selected.Gameplay.Quests.Cleared.SetItem(3159,1)}}};
        await f.Save(character,f.Assets);
        var moved=f.Account.Selected! with {Town=40,Area=3,Revision=f.Account.Selected.Revision+1};
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=moved},false,default)){write.Commit();f.Account=write.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);return f;
    }
    private static LocalCommerceExecutor Executor(LocalGmGameTests.Fixture f)=>new(f.Store,new Catalog(),new Items(),new FoundationExecutor());
    private static async Task<LocalCommerceOutcome> Buy(LocalGmGameTests.Fixture f,LocalNpcBuyCommand command,LocalCommerceReplay? replay=null)
    {
        var context=f.Context;if(replay is not null)context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)}};
        return(LocalCommerceOutcome)f.Apply(await Executor(f).ExecuteAsync(command,context,default)).Outcome!;
    }
    private static async Task Purchase()
    {
        var f=await New("purchase");var plan=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(Weapon,32,new(77,45)),new(Material,32,new(0,0))],new(Gold:1000000));
        await f.Save(f.Account.Selected!,plan);var ordinary=LocalItemRules.All(f.Assets);long accountRevision=f.Account.AssetRevision;
        var request=new LocalNpcBuyCommand(81,2500000,1,30,33);var bought=await Buy(f,request);Check.Equal(LocalCommerceStatus.Bought,bought.Result);
        var emblem=f.Assets.Items.Single(r=>r.Template.TemplateId==2500000);Check.Equal((ushort)289,emblem.Slot);Check.Equal(1u,emblem.Count);Check.True(emblem.InstanceId!=Guid.Empty);
        Check.Equal(119,emblem.Raw119.Length);Check.True(emblem.Detail.IsEmpty);Check.Equal(new LocalItemAttributes(0,0),emblem.Attributes);
        Check.Equal(990000L,f.Assets.Gold);Check.Equal(accountRevision,f.Account.AssetRevision);Check.True(ordinary.All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        var grant=bought.Grants.Single();Check.Equal(emblem.InstanceId,grant.InstanceId);Check.Equal((ushort)289,grant.Slot);Check.Equal(1u,grant.Granted);
        var before=f.Assets;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(f,request,bought.Replay)).Result);await f.ColdUnchanged(before);
        Sql(f.Path,"CREATE TRIGGER reject_emblem BEFORE INSERT ON local_item_assets WHEN json_extract(NEW.template_json,'$.TemplateId')=2500000 BEGIN SELECT RAISE(ABORT,'emblem purchase rollback'); END;");
        var failed=await Buy(f,new(82,2500000,1,30,33));Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.True(!failed.Apply);await f.ColdUnchanged(before);Sql(f.Path,"DROP TRIGGER reject_emblem");
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=f.Account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);emblem=f.Assets.Items.Single(r=>r.Template.TemplateId==2500000);
        Check.Equal(grant.InstanceId,emblem.InstanceId);Check.Equal((ushort)289,emblem.Slot);Check.Equal(990000L,f.Assets.Gold);Check.True(ordinary.All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
    }
    private static async Task Capacity()
    {
        foreach(ushort expansion in new ushort[]{0,24})
        {
            var f=await New("capacity-"+expansion);
            if(expansion!=f.Assets.BagExpansion){Sql(f.Path,"UPDATE local_entry_characters SET bag_expansion=24");f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
            Check.Equal(expansion,f.Assets.BagExpansion);Check.Equal((ushort)360,LocalItemRules.BagLastSlot(Emblem(),f.Assets));
            await f.Save(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(Emblem(),72,new(0,0))],new(Gold:10000)));
            Check.True(f.Assets.Items.Select(r=>r.Slot).Order().SequenceEqual(Enumerable.Range(289,72).Select(i=>(ushort)i)));Check.Equal(72,f.Assets.Items.Select(r=>r.InstanceId).Distinct().Count());
            var before=f.Assets;var rejected=await Buy(f,new(91,2500000,1,30,33));Check.Equal(LocalCommerceStatus.Rejected,rejected.Result);Check.True(!rejected.Apply);Check.Equal(10000L,f.Assets.Gold);await f.ColdUnchanged(before);
            var last=f.Assets.Items.Single(r=>r.Slot==360);await f.Save(f.Account.Selected!,LocalAssetMutations.Consume(f.Account,f.Assets,new LocalAssetDebit(last.InstanceId,1,last)));
            var bought=await Buy(f,new(92,2500000,1,30,33));Check.Equal(LocalCommerceStatus.Bought,bought.Result);Check.Equal(0L,f.Assets.Gold);
            var replacement=f.Assets.Items.Single(r=>r.Slot==360);Check.True(replacement.InstanceId!=Guid.Empty);Check.Equal((ushort)360,bought.Grants.Single().Slot);Check.Equal(72,f.Assets.Items.Length);await f.ColdUnchanged(f.Assets);
        }
    }
    private static string Definition(uint id)
    {
        char target="ABCD"[(int)((id-2500000)/10000)];
        return "[price]\n10000\n[value]\n10000\n[stackable type]\n`[avatar emblem]` 0\n[attach type]\n`[trade delete]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[stack limit]\n1\n[avatar emblem target type]\n`["+target+" socket]`\n";
    }
    private static LocalCommerceCatalog ResourceFixture(Action<Dictionary<string,string>>? change=null)
    {
        string[] phases=Enumerable.Range(0,7).Select(i=>"west/phase"+i+".map").ToArray();int[] quests=[6352,12151,12301,12312];
        string shifts=string.Concat(Enumerable.Range(0,7).Select(i=>"[phase shift]\n[condition]\n"+(i<4?"`[completed quest]` "+quests[i]:"`[depend townarea event]` "+(i-3))+"\n[/condition]\n[phase Index]\n"+i+"\n[/phase shift]\n"));
        var texts=new Dictionary<string,string>
        {
            ["town/local.twn"]="[area]\n0 `local.map`\n[permission]\n[need level]\n1\n[/permission]\n[/area]\n",
            ["town/west.twn"]="[area]\n3 `west/default.map`\n[permission]\n[need level]\n17\n[need quest]\n3159\n[/need quest]\n[/permission]\n[phase]\n"+string.Join('\n',phases.Select(p=>"`"+p+"`"))+"\n[/phase]\n[/area]\n"+shifts,
            ["map/local.map"]="[NPC]\n[/NPC]\n",["map/west/default.map"]="[NPC]\n30 `[left]` 100 100 0\n[/NPC]\n",
            ["npc/daphne.npc"]="[role]\n`[item shop]` 33\n[/role]\n",
            ["itemshop/daphne.shp"]="[NPC]\n30\n[type]\n`[etc shop]`\n[sell info]\n[use category]\n`basic job`\n[category entry]\n[id]\n0\n[item list]\n"+string.Join(" ",Ids)+" 2500005\n[/item list]\n[/category entry]\n[/sell info]\n",
            ["stackable/filler.stk"]="[price]\n1\n[value]\n1\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n",
            ["etc/(r)cerashop.etc"]="[recoveryitem]\n99 10 1 0 0 1 `filler` 0 0\n[/recoveryitem]\n",
            ["etc/chn_coupon.etc"]="",["etc/chn_cerashop_multibonus.etc"]="",["etc/disjoint.etc"]="",["equipment/pricetable.tbl"]="[rate]\n200\n"
        };
        for(int i=0;i<phases.Length;i++)texts["map/"+phases[i]]=i==0?texts["map/west/default.map"]:"[NPC]\n[/NPC]\n";
        var stackable=new Dictionary<long,string>{{10,"stackable/filler.stk"}};
        foreach(uint id in Ids){string path="stackable/emblem"+id+".stk";stackable[id]=path;texts[path]=Definition(id);}
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["town"]=new Dictionary<long,string>{{38,"town/local.twn"},{40,"town/west.twn"}},["npc"]=new Dictionary<long,string>{{30,"npc/daphne.npc"}},
            ["itemshop"]=new Dictionary<long,string>{{33,"itemshop/daphne.shp"}},["equipment"]=new Dictionary<long,string>(),["stackable"]=stackable
        };
        change?.Invoke(texts);var catalog=LocalCommerceCatalog.Parse(texts,indices);catalog.Prepare();return catalog;
    }
    private static Task ResourceCatalog()
    {
        byte[] body=Convert.FromHexString("A025260001000000210000001E00000000");var request=LocalCommercePackets.ReadBuy(body);
        Check.Equal(2500000u,request.TemplateId);Check.Equal(1u,request.Count);Check.Equal(33u,request.Shop);Check.Equal(30u,request.Npc);Check.Equal(17,body.Length);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadBuy(body[..16]));var wrong=(byte[])body.Clone();wrong[^1]=1;Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadBuy(wrong));
        var c=new LocalCharacter(1,0,"DaphneRules",0,17,1,1,new(ImmutableDictionary<string,long>.Empty),40,3,0,0,0,0,Hash)
            {Gameplay=LocalGameplayProfile.Empty with {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3159,1)}}};
        var catalog=ResourceFixture();Check.True(Ids.All(id=>catalog.TemplateIds.Contains(id)));
        foreach(uint id in Ids)
        {
            var offer=catalog.ResolveNpc(c,30,33,id);Check.Equal(id,offer.TemplateId);Check.Equal(10000u,offer.UnitPrice);Check.True(!offer.Equipment && offer.Materials.IsEmpty);
            var template=LocalPvfItemTemplates.Parse(id,false,Definition(id),Hash);Check.True(LocalEmblemRules.IsEmblem(template));Check.Equal((ushort)289,template.FirstBagSlot);Check.Equal((ushort)360,template.LastBagSlot);
        }
        Check.Equal(10000u,catalog.ResolveNpc(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6352,1)}}},30,33,2500000).UnitPrice);
        foreach(var invalid in new[]{c with {Town=38},c with {Area=2},c with {Level=16},c with {Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty}}})
            Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(invalid,30,33,2500000));
        foreach(ushort id in new ushort[]{12151,12301,12312})
            Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(id,1)}}},30,33,2500000));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,31,33,2500000));Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,30,34,2500000));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,30,33,2500005));
        foreach(string special in new[]{"[purchase limit]\n1\n","[need material]\n3037 1\n","[cash price]\n1\n","[expiration date]\n2030 1 1\n"})
            Check.Throws<InvalidDataException>(()=>ResourceFixture(texts=>texts["stackable/emblem2500000.stk"]+=special).ResolveNpc(c,30,33,2500000));
        Check.Equal(20000u,ResourceFixture(texts=>texts["stackable/emblem2500000.stk"]=texts["stackable/emblem2500000.stk"].Replace("10000","20000",StringComparison.Ordinal)).ResolveNpc(c,30,33,2500000).UnitPrice);
        Check.Throws<InvalidDataException>(()=>ResourceFixture(texts=>texts["npc/daphne.npc"]=texts["npc/daphne.npc"].Replace("33","34",StringComparison.Ordinal)).ResolveNpc(c,30,33,2500000));
        Check.Throws<InvalidDataException>(()=>ResourceFixture(texts=>texts["itemshop/daphne.shp"]=texts["itemshop/daphne.shp"].Replace("[NPC]\n30","[NPC]\n31",StringComparison.Ordinal)).ResolveNpc(c,30,33,2500000));
        foreach(string map in new[]{"map/west/default.map","map/west/phase0.map"})
        {
            var phaseCharacter=map.Contains("phase0",StringComparison.Ordinal)?c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6352,1)}}}:c;
            Check.Throws<InvalidDataException>(()=>ResourceFixture(texts=>texts[map]="[NPC]\n[/NPC]\n").ResolveNpc(phaseCharacter,30,33,2500000));
        }
        var alliance=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12151,1)}}};
        Check.Equal(10000u,ResourceFixture(texts=>texts["map/west/phase1.map"]=texts["map/west/default.map"]).ResolveNpc(alliance,30,33,2500000).UnitPrice);
        Check.Throws<InvalidDataException>(()=>ResourceFixture(texts=>texts["town/west.twn"]=texts["town/west.twn"].Replace("[need quest]\n3159","[need quest]\n3158",StringComparison.Ordinal)).ResolveNpc(c,30,33,2500000));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(2500000,false,Definition(2500000).Replace("[A socket]","[B socket]",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(2500005,false,Definition(2500000),Hash));
        Check.Equal(5+3*153,LocalAssetsPackets.OrdinaryBag(0,0,[new(360,2500000,1,0,new byte[119])]).Length);
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[new(360,200,1,0,new byte[119])]));return Task.CompletedTask;
    }
}
