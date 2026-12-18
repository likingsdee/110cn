using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class WestCoastSaleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("WestCoast sale merchant rejects wrong area quest phase and changed resource bindings",Catalog);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("WestCoast single and batch sale commit exact gold with rollback replay and persisted inventory",Sale);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("WestCoast actual readonly NPC317 shop95 and initial area7 sale eligibility",Actual);}
    private static LocalCharacter Qualified(LocalCharacter c)=>c with {Level=17,Town=40,Area=7,
        Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3161,1)}}};
    private static LocalCommerceCatalog Fixture(Action<Dictionary<string,string>>? change=null)
    {
        var texts=new Dictionary<string,string>
        {
            ["town/local.twn"]="[area]\n0 `local.map`\n[permission]\n[need level]\n1\n[/permission]\n[/area]\n",
            ["map/local.map"]="[NPC]\n[/NPC]\n",
            ["town/west.twn"]="[area]\n7 `west.map`\n[permission]\n[need level]\n17\n[need quest]\n3161\n[/need quest]\n[/permission]\n[phase]\n"+
                string.Join(" ",Enumerable.Range(0,7).Select(i=>$"`phase{i}.map`"))+"\n[/phase]\n[/area]\n"+
                string.Join("\n",Enumerable.Range(0,7).Select(i=>$"[phase shift]\n[condition]\n"+
                    (i<4?$"`[completed quest]` {new[]{6352,12151,12301,12312}[i]}":$"`[depend townarea event]` {i-3}")+$"\n[phase Index]\n{i}\n[/phase shift]\n")),
            ["map/west.map"]="[NPC]\n317 `[right]` 544 119 0\n[/NPC]\n",
            ["npc/machine.npc"]="[role]\n`[item shop]` 95 `[disjoint item]` 0\n[/role]\n",
            ["itemshop/machine.shp"]="[NPC]\n317\n[type]\n`[weapon shop]`\n[sell info]\n[item list]\n[/item list]\n[/sell info]\n",
            ["stackable/filler.stk"]="[price]\n5\n[value]\n10\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n",
            ["equipment/test.equ"]="[price]\n100\n[value]\n100\n[rarity]\n0\n[minimum level]\n1\n[equipment type]\n`[weapon]`\n",
            ["equipment/pricetable.tbl"]="[rate]\n200\n",
            ["etc/chn_coupon.etc"]="",["etc/disjoint.etc"]="",["etc/chn_cerashop_multibonus.etc"]="",
            ["etc/(r)cerashop.etc"]="[recoveryitem]\n99 10 1 0 0 1 `filler` 0 0\n[/recoveryitem]\n"
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["town"]=new Dictionary<long,string>{{38,"town/local.twn"},{40,"town/west.twn"}},
            ["npc"]=new Dictionary<long,string>{{317,"npc/machine.npc"}},["itemshop"]=new Dictionary<long,string>{{95,"itemshop/machine.shp"}},
            ["stackable"]=new Dictionary<long,string>{{10,"stackable/filler.stk"}},["equipment"]=new Dictionary<long,string>{{20,"equipment/test.equ"}}
        };
        change?.Invoke(texts);var catalog=LocalCommerceCatalog.Parse(texts,indices);catalog.Prepare();catalog.PreheatItem(20);return catalog;
    }
    private static Task Catalog()
    {
        var c=Qualified(new(1,0,"Sale",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""));
        var catalog=Fixture();catalog.RequireNpc(c,317);
        foreach(var invalid in new[]{c with {Town=38},c with {Area=3},c with {Level=16},c with {Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty}},
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(3161,0)}}}})
            Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(invalid,317));
        foreach(ushort id in new ushort[]{6352,12151,12301,12312})
            Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(id,1)}}},317));
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(c,100000425));
        foreach(var (path,oldText,newText) in new[]{("map/west.map","317","100000425"),("map/west.map","544 119 0","544 119 0 [condition] 1"),
            ("npc/machine.npc","95","96"),("itemshop/machine.shp","317","318"),("town/west.twn","3161","3160")})
            Check.Throws<InvalidDataException>(()=>Fixture(t=>t[path]=t[path].Replace(oldText,newText,StringComparison.Ordinal)).RequireSale(c,317,95));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,317,96));
        return Task.CompletedTask;
    }
    private static async Task Sale()
    {
        await using var f=await NewMySql();var character=Qualified(f.Account.Selected!);
        await f.Save(character with {Town=f.Account.Selected!.Town,Area=f.Account.Selected.Area},f.Assets);
        character=f.Account.Selected! with {Town=40,Area=7,Revision=f.Account.Selected.Revision+1};
        using(var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Selected=character},false,default)){write.Commit();f.Account=write.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var items=new CommerceIntegrationTests.Items();
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(20)!,4,new(77,45))],new(Gold:100)));
        var executor=new LocalCommerceExecutor(f.AssetsStore,Fixture(),items,new FoundationExecutor());
        async Task<LocalCommerceOutcome> Execute(ushort seq,string hex,LocalCommerceReplay? replay=null)
        {
            var request=LocalCommercePackets.ReadSale(Convert.FromHexString(hex));var context=f.Context;
            if(replay is not null)context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)}};
            return(LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(new LocalSellCommand(seq,request.Npc,request.Shop,
                request.Rows.Select(r=>new LocalSaleInput(r.List,r.Slot,r.Count)).ToImmutableArray()),context,default)).Outcome!;
        }
        const string single="3D0100005F000000010009000100000015000000";
        const string batch="3D0100005F00000002000A000100000017000000000B000100000019000000";
        var sold=await Execute(1,single);Check.Equal(LocalCommerceStatus.Sold,sold.Result);Check.Equal(118L,f.Assets.Gold);Check.Equal(3,f.Assets.Weapons.Length);
        var before=f.Assets;Check.Equal(LocalCommerceStatus.Replayed,(await Execute(1,single,sold.Replay)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalCommerceStatus.Rejected,(await Execute(2,"3D0100005F00000002000A000100000017000000003F000100000081000000")).Result);await f.ColdUnchanged(before);
        await ExecuteMySql(f,"""
            CREATE TRIGGER sale_fail BEFORE DELETE ON local_weapon_assets FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='sale rollback'
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Execute(3,batch)).Result);await f.ColdUnchanged(before);
        await ExecuteMySql(f,"DROP TRIGGER sale_fail");
        var survivor=LocalItemRules.All(before).Single(w=>w.Slot==12);
        Check.Equal(LocalCommerceStatus.Sold,(await Execute(4,batch)).Result);Check.Equal(154L,f.Assets.Gold);
        Check.True(LocalItemRules.Same(survivor,LocalItemRules.All(f.Assets).Single()));await f.ColdUnchanged(f.Assets);
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(10)!,5,new(0,0))],new()));
        var stack=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==10);
        var mixed=new PacketWriter().U32(317).U32(95).U8(2).U8(0).U16(survivor.Slot).U32(1).U32((uint)(survivor.Slot+1)*2)
            .U8(0).U16(stack.Slot).U32(3).U32((uint)(stack.Slot+3)*2).Bytes();
        var outcome=await Execute(5,Convert.ToHexString(mixed));
        Check.Equal(LocalCommerceStatus.Sold,outcome.Result);
        Check.Equal(178L,f.Assets.Gold);
        var remainder=LocalItemRules.All(f.Assets).Single();
        Check.Equal(stack.InstanceId,remainder.InstanceId);Check.Equal(2u,remainder.Count);
        before=f.Assets;Check.Equal(LocalCommerceStatus.Replayed,(await Execute(5,Convert.ToHexString(mixed),outcome.Replay)).Result);
        await f.ColdUnchanged(before);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        Check.Equal("0C3C37F0A200935E57CDC2975706BC062ADD50DE292F8A8358C4509BE50D7A91",provider.Probe("Npc/Repair_Machine_Arad.npc").Sha256);
        Check.Equal("D68DE02769DF579230DE51EF8B135DD6373778DDF722F01D7F8CEDFC8F70547B",provider.Probe("ItemShop/95_Repair_Machine.shp").Sha256);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var c=Qualified(new(1,0,"Sale",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""));
        catalog.RequireNpc(c,317);Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(c with {Area=3},317));
        return Task.CompletedTask;
    }
}
