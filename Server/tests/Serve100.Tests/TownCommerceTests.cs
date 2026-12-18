using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

internal static partial class TownCommerceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Town commerce shared map permissions phase precedence and exact NPC shop ownership",()=>Run(Scenes));
        yield return("Town commerce Ozma episode requires its prerequisite and closes after quest 12422",()=>Run(OzmaEpisode));
        yield return("Town commerce default hidden quest visibility ambiguous roles and missing resources fail closed",()=>Run(Visibility));
        yield return("Town commerce signed offscreen NPC rows preserve visible neighbours without admitting hidden coordinates",()=>Run(OffscreenNpcs));
        yield return("Town commerce completed mandatory quest descendants restore earlier hides without opening unrelated or ambiguous histories",()=>Run(VisibilityRestoration));
        yield return("Town commerce comma separated NPC visibility retains quest conditions and rejects unknown tokens",()=>Run(CommaVisibility));
        yield return("Town commerce native visibility resolves only comma tokens inside NPC target lists",()=>Run(NativeVisibilitySeparators));
        yield return("Town commerce second shop and nonfilter expert categories preserve merchant ownership",()=>Run(SecondaryShops));
        yield return("Town commerce deferred clearable show does not poison a completed clear show",()=>Run(DeferredShow));
        yield return("Town commerce balloon visibility does not change NPC or shop eligibility",()=>Run(BalloonVisibility));
        yield return("Town commerce event visibility cannot bypass qualification through case indentation or duplicate tags",()=>Run(EventVisibility));
        yield return("Town commerce Ozma shop potion keeps its weekly consumable stack",()=>Run(OzmaShopStatSource));
        yield return("Town commerce stat potion shop acquisition retains the intact source without use permission",()=>Run(ShopStatSources));
        yield return("Town commerce four-step reference chain splits index absence from missing scripts and resolves (r) fallbacks",()=>Run(FourStepReferenceChainDiagnostics));
        yield return("Town commerce splits inactive activity summaries from unsupported active event rules and admits Exile 12361 actors",()=>Run(ActivityVisibilitySplitAndExile12361Actors));
        yield return("Town commerce pvp-job category selector isolates combat classes while blocking medal-priced items",()=>Run(PvpJobCategorySelectorAndMedalGuard));
    }

    private static void FourStepReferenceChainDiagnostics()
    {
        var catalog=Fixture((texts,indices)=>
        {
            texts["map/base.map"]="""
                [NPC]
                1 `[left]` 100 100 0
                501 `[left]` 120 100 0
                502 `[left]` 140 100 0
                503 `[left]` 160 100 0
                504 `[left]` 180 100 0
                505 `[left]` 200 100 0
                [/NPC]
                """;
            var npcs=(Dictionary<long,string>)indices["npc"];
            var shops=(Dictionary<long,string>)indices["itemshop"];
            // 501: absent from list/npc.lst
            // 502: indexed in npc.lst, script missing
            npcs[502]="npc/missing_actor.npc";
            // 503: valid NPC -> shop 603 absent from list/itemshop.lst
            npcs[503]="npc/actor503.npc";
            texts["npc/actor503.npc"]="[role]\n`[item shop]` 603\n[/role]\n";
            // 504: valid NPC -> shop 604 indexed in itemshop.lst, script missing
            npcs[504]="npc/actor504.npc";
            texts["npc/actor504.npc"]="[role]\n`[item shop]` 604\n[/role]\n";
            shops[604]="itemshop/missing_shop.shp";
            // 505: both NPC and shop resolve via regional (r) members
            npcs[505]="npc/regional_actor.npc";
            texts["npc/(r)regional_actor.npc"]="[role]\n`[item shop]` 605\n[/role]\n";
            shops[605]="itemshop/regional_shop.shp";
            texts["itemshop/(r)regional_shop.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n505",StringComparison.Ordinal);
        });

        var buyer=Character(10,11,12);
        catalog.RequireSale(buyer,505,605);
        Check.Equal(5u,catalog.ResolveNpc(buyer,505,605,10).UnitPrice);
        Check.True(!catalog.MerchantGaps.Any(g=>g.Npc==505));

        var gap501=catalog.MerchantGaps.Single(g=>g.Npc==501);
        Check.Equal("NpcIndex",gap501.Stage);
        Check.Equal("list/npc.lst",gap501.Path);
        Check.True(gap501.References.Contains("40/4 (map/base.map)",StringComparison.OrdinalIgnoreCase));

        var gap502=catalog.MerchantGaps.Single(g=>g.Npc==502);
        Check.Equal("NpcScript",gap502.Stage);
        Check.Equal("npc/missing_actor.npc",gap502.Path);
        Check.True(gap502.References.Contains("40/4 (map/base.map)",StringComparison.OrdinalIgnoreCase));

        var gap503=catalog.MerchantGaps.Single(g=>g.Npc==503&&g.Shop==603);
        Check.Equal("ShopIndex",gap503.Stage);
        Check.Equal("list/itemshop.lst",gap503.Path);
        Check.True(gap503.References.Contains("40/4 (map/base.map) -> npc 503 (npc/actor503.npc) -> shop 603",StringComparison.OrdinalIgnoreCase));

        var gap504=catalog.MerchantGaps.Single(g=>g.Npc==504&&g.Shop==604);
        Check.Equal("ShopScript",gap504.Stage);
        Check.Equal("itemshop/missing_shop.shp",gap504.Path);
        Check.True(gap504.References.Contains("40/4 (map/base.map) -> npc 504 (npc/actor504.npc) -> shop 604 (itemshop/missing_shop.shp)",StringComparison.OrdinalIgnoreCase));
    }

    private static void ActivityVisibilitySplitAndExile12361Actors()
    {
        ushort activeActivity=LocalServerActivities.Current[0];
        var catalog=Fixture((texts,indices)=>
        {
            texts["map/base.map"]="""
                [NPC]
                1 `[left]` 100 100 0
                701 `[left]` 120 100 0
                702 `[left]` 140 100 0
                703 `[left]` 160 100 0
                704 `[left]` 180 100 0
                [/NPC]
                """;
            var npcs=(Dictionary<long,string>)indices["npc"];
            var shops=(Dictionary<long,string>)indices["itemshop"];
            // 701: confirmed inactive [open visible event] (plus empty trailing [role] like 20225)
            npcs[701]="npc/inactive_visible.npc";
            shops[701]="itemshop/s701.shp";
            texts["itemshop/s701.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n701",StringComparison.Ordinal);
            texts["npc/inactive_visible.npc"]="[role]\n`[item shop]` 701\n[/role]\n[role]\n[/role]\n[open visible event]\n65534\n";
            // 702: confirmed inactive [event open] referencing an unindexed event shop 9999
            npcs[702]="npc/inactive_event_open.npc";
            texts["npc/inactive_event_open.npc"]="[role]\n`[item shop]` 9999\n[/role]\n[event open]\n65533 120 30\n";
            // 703: active [event open] with window parameters that server does not evaluate -> warning retained!
            npcs[703]="npc/active_window_event.npc";
            texts["npc/active_window_event.npc"]=$"[role]\n`[item shop]` 2\n[/role]\n[event open]\n{activeActivity} 120 30\n";
            // 704: active [open visible event] combined with unsupported dynamic proc visibility -> warning retained!
            npcs[704]="npc/active_dynamic_event.npc";
            shops[704]="itemshop/s704.shp";
            texts["itemshop/s704.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n704",StringComparison.Ordinal);
            texts["npc/active_dynamic_event.npc"]=$"[role]\n`[item shop]` 704\n[/role]\n[open visible event]\n{activeActivity}\n[set invisible on proc]\n";
        });

        var buyer=Character(10,11,12);
        catalog.RequireSale(buyer,1,2);
        // Inactive activities go to summary, emit zero warnings, and stay closed at runtime.
        Check.True(catalog.InactiveActivityNpcs.Any(n=>n.Npc==701&&n.ActivityId==65534));
        Check.True(catalog.InactiveActivityNpcs.Any(n=>n.Npc==702&&n.ActivityId==65533));
        Check.True(!catalog.MerchantGaps.Any(g=>g.Npc is 701 or 702 || g.Shop is 701 or 9999));
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(buyer,701));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer,701,701));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer,702,9999));

        // Active activities with unsupported visibility predicates keep explicit warnings and fail closed.
        Check.True(catalog.MerchantGaps.Any(g=>g.Npc==703&&g.Stage=="Visibility"));
        Check.True(catalog.MerchantGaps.Any(g=>g.Npc==704&&g.Stage=="Visibility"));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer,704,704));

        // Verify MtRangeOfExile_Act_12 (quest 12361) actors under the Lucille sequence.
        var visTexts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/hiddenNpc.etc"]="""
                [hidden npc]
                100000601 100000602 100000603 100000605 100000606
                [/hidden npc]
                [npc visibility quest sequence]
                12372 12361 1 12373 12361 2 12374 12361 3
                [/npc visibility quest sequence]
                """,
            ["quest/12361.qst"]="""
                [npc visibility]
                [npc]
                100000601 100000602 100000603 100000605 100000606
                [/npc]
                [condition]
                `[clear]`
                [visibility]
                `[show]`
                [/npc visibility]
                [npc visibility]
                [npc]
                310 100000327 100000328
                [/npc]
                [condition]
                `[clear]`
                [visibility]
                `[hide]`
                [/npc visibility]
                """
        };
        var visIndices=new Dictionary<string,IReadOnlyDictionary<long,string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["quest"]=new Dictionary<long,string>{{12361,"quest/12361.qst"}},
            ["npc"]=new uint[]{310,100000327,100000328,100000601,100000602,100000603,100000605,100000606}
                .ToDictionary(id=>(long)id,id=>$"npc/{id}.npc")
        };
        foreach(var kv in visIndices["npc"])visTexts[kv.Value]="[role]\n[/role]\n";
        var visGaps=new List<TownCommerceGap>();
        var visibility=TownCommerceVisibility.Read(new CommerceResourceTexts(visTexts,visIndices),
            visIndices["npc"].ToDictionary(kv=>(uint)kv.Key,kv=>visTexts[kv.Value]),visGaps);
        Check.Equal(0,visGaps.Count);

        var before12361=TownRouteCatalogTests.Character(100);
        var after12361=TownRouteCatalogTests.Character(100,12361);
        foreach(uint shownAfter in new uint[]{100000601,100000602,100000603,100000605,100000606})
        {
            Check.True(!visibility.Allows(before12361,shownAfter));
            Check.True(visibility.Allows(after12361,shownAfter));
        }
        foreach(uint hiddenAfter in new uint[]{310,100000327,100000328})
        {
            Check.True(visibility.Allows(before12361,hiddenAfter));
            Check.True(!visibility.Allows(after12361,hiddenAfter));
        }
    }

    private static void PvpJobCategorySelectorAndMedalGuard()
    {
        var catalog=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            var stacks=(Dictionary<long,string>)indices["stackable"];
            stacks[11]="stackable/job7.stk";
            stacks[12]="stackable/flat.stk";
            stacks[13]="stackable/medal.stk";
            texts["stackable/job7.stk"]=texts["stackable/local.stk"];
            texts["stackable/flat.stk"]=texts["stackable/local.stk"];
            texts["stackable/medal.stk"]="[name]\n`medal box`\n[stackable type]\n`[waste]` 0\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[medal]\n7000\n";
            texts["itemshop/local.shp"]="""
                [NPC]
                1
                [type]
                `[weapon shop]`
                [sell info]
                [use category]
                `pvp job`
                [tab]
                `categorized`
                [category entry]
                [id]
                0
                [item list]
                10 13
                [/item list]
                [/category entry]
                [category entry]
                [id]
                7
                [item list]
                11
                [/item list]
                [/category entry]
                [/tab]
                [tab]
                `tournament`
                [item list]
                12
                [/item list]
                [/tab]
                [/sell info]
                """;
        });

        Check.Equal(0,catalog.MerchantGaps.Length);
        Check.True(catalog.ProductGaps.Any(g=>g.Item==13));
        var job0=TownRouteCatalogTests.Character(30) with {Town=38,Area=0,Job=0};
        var job7=job0 with {Job=7};
        Check.Equal(10u,catalog.ResolveNpc(job0,1,2,10).TemplateId);
        Check.Equal(12u,catalog.ResolveNpc(job0,1,2,12).TemplateId);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(job0,1,2,11));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(job0,1,2,13));

        Check.Equal(11u,catalog.ResolveNpc(job7,1,2,11).TemplateId);
        Check.Equal(12u,catalog.ResolveNpc(job7,1,2,12).TemplateId);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(job7,1,2,10));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(job7,1,2,13));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Raid lobby NPC exchanges and consumables use actual channel placements prices and grants",ActualRaidLobbyShops);
        yield return("Town commerce actual full PVF directory admits ordinary regional merchants and changed story variants",Actual);
        yield return("Town commerce Lucille exchanges in Chantri across her visibility sequence",ActualLucille);
        yield return("Town commerce Jasra Mia raid Lucille and Lindsay honor their original and replacement scenes",ActualReplacementMerchants);
        yield return("Town commerce actual Helga shop admits all seven products after either story branch",ActualHelga);
        yield return("Town commerce Seberin exchanges fragments after Silver Haired Girl until the replacement quest clears",ActualSeberin);
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static void SecondaryShops()
    {
        LocalCommerceCatalog Parse(bool secondaryOnly=false)=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["npc/local.npc"]="[role]\n"+(secondaryOnly?"":"`[item shop]` 2 ")+"`[item shop 2nd]` 3\n[/role]\n";
            ((Dictionary<long,string>)indices["itemshop"])[3]="itemshop/second.shp";
            texts["itemshop/second.shp"]=texts["itemshop/local.shp"].Replace("`basic job`","`expert job non filter`",StringComparison.Ordinal)
                .Replace("[/sell info]","[category entry]\n[id]\n7\n[item list]\n11\n[/item list]\n[/category entry]\n[/sell info]",StringComparison.Ordinal);
            ((Dictionary<long,string>)indices["stackable"])[11]="stackable/second.stk";
            texts["stackable/second.stk"]=texts["stackable/local.stk"];
        });
        var buyer=TownRouteCatalogTests.Character(30) with {Town=38,Area=0};
        foreach(bool secondaryOnly in new[]{false,true})
        {
            var catalog=Parse(secondaryOnly);
            foreach(byte job in new byte[]{0,7,15})foreach(uint item in new uint[]{10,11})
                Check.Equal(item,catalog.ResolveNpc(buyer with {Job=job},1,3,item).TemplateId);
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer,2,3));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer with {Area=1},1,3));
            Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(buyer,1,3,12));
            if(secondaryOnly)Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer,1,2));
            else catalog.RequireSale(buyer,1,2);
        }
        const string categorized="[NPC]\n1\n[type]\n`[etc shop]`\n[sell info]\n[use category]\n`expert job non filter`\n[tab]\n`shop`\n[category entry]\n[id]\n0\n[item list]\n10\n[/item list]\n[/category entry]\n[/tab]\n[/sell info]\n";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(categorized,15).SetEquals(new long[]{10}));
        foreach(string invalid in new[]{categorized.Replace("[category entry]\n[id]\n0\n","").Replace("[/category entry]\n",""),
            categorized.Replace("[/category entry]\n",""),categorized.Replace("[id]\n0","[id]\n256"),
            categorized.Replace("[/tab]","[category entry]\n[id]\n0\n[item list]\n11\n[/item list]\n[/category entry]\n[/tab]")})
            Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.ParseProducts(invalid,0));
    }
    private static void EventVisibility()
    {
        var buyer=TownRouteCatalogTests.Character(100) with {Town=38,Area=0};
        foreach(string tag in new[]{"[open visible event]","[OPEN VISIBLE EVENT]","  [open visible event]","\t[Open Visible Event]"})
        {
            LocalCommerceCatalog Parse(string value)=>CommerceTests.FixtureCatalog(change:(texts,_)=>texts["npc/local.npc"]+="\n"+tag+"\n"+value+"\n");
            Check.Throws<InvalidDataException>(()=>Parse("65534").RequireSale(buyer,1,2));
            Parse(LocalServerActivities.Current[0].ToString()).RequireSale(buyer,1,2);
            foreach(string invalid in new[]{"0","bad","4171 65534","4171\n[open visible event]\n4171"})
                Check.Throws<InvalidDataException>(()=>Parse(invalid).RequireSale(buyer,1,2));
        }
    }
    private static void DeferredShow()
    {
        LocalCommerceCatalog Parse(string action="show",bool clear=true,bool sequence=false,string extra="")
            =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
            {
                texts["etc/hiddenNpc.etc"]="[hidden npc]\n1\n[/hidden npc]\n[npc visibility quest sequence]\n"+(sequence?"15 16 1\n":"")+"[/npc visibility quest sequence]\n";
                indices["quest"]=new Dictionary<long,string>{{15,"quest/deferred.qst"}};
                texts["quest/deferred.qst"]=Visible("clearable",action).Replace("[/npc visibility]",extra+"[/npc visibility]",StringComparison.Ordinal)
                    +(clear?Visible("clear","show"):"");
            });
        var shown=TownRouteCatalogTests.Character(30,15) with {Town=38,Area=0};
        var catalog=Parse();catalog.RequireSale(shown,1,2);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(TownRouteCatalogTests.Character(30) with {Town=38,Area=0},1,2));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(shown with {Gameplay=shown.Gameplay with
            {Quests=shown.Gameplay.Quests with {Cleared=shown.Gameplay.Quests.Cleared.SetItem(15,0)}}},1,2));
        foreach(var invalid in new[]{Parse(clear:false),Parse("hide"),Parse("delete"),Parse(sequence:true),Parse(extra:"[unknown]\n1\n")})
            Check.Throws<InvalidDataException>(()=>invalid.RequireSale(shown,1,2));
    }
    private static void ShopStatSources()
    {
        const string definition="[stackable type]\n`[waste]` 4\n[minimum level]\n3\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[item group name]\n`potion`\n[appendage group]\n3\n[stat change]\n`+` 23 `physical attack`\n[/stat change]\n[stat change duration]\n600000 `myself`\n";
        const string hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var template=LocalPvfGiftItemTemplates.Parse(1026,false,definition,hash,shopProductSource:true);
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)65,template.FirstBagSlot);
        Check.Equal(hash,template.ResourceHash);Check.True(template.PvfGiftItem);
        Check.True(LocalPvfGiftItemTemplates.Parse(1029,false,definition.Replace("physical attack","magical attack")
            .Replace("[appendage group]\n3","[appendage group]\n4"),hash,shopProductSource:true).PvfGiftItem);
        var potions=new LocalPvfPotionCatalog();Check.True(!potions.Prepare(template,definition));
        Check.True(potions.GetPotion(template.TemplateId) is null);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1026,false,definition,hash));
        foreach(string invalid in new[]{definition.Replace("`[waste]` 4","`[waste]` 5"),definition.Replace("[appendage group]\n3","[appendage group]\n4"),
            definition.Replace("[/stat change]\n",""),definition.Replace("600000 `myself`","600000 `party`"),
            definition.Replace("[stat change]\n`+` 23 `physical attack`\n[/stat change]","[/stat change]\n[stat change]\n`+` 23 `physical attack`"),
            definition.Replace("23 `physical attack`","2147483648 `physical attack`")})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1026,false,invalid,hash,shopProductSource:true));
    }
    private static void OzmaShopStatSource()
    {
        const uint product=490021209;
        const string source="""
            [stackable type]
            `[waste]` 4
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [item group name]
            `potion`
            [stack limit]
            2
            [stat change]
            `%` 30 `physical attack bonus` `%` 30 `magical attack bonus`
            [/stat change]
            [stat change duration]
            30000 `myself`
            [weekly delete item]
            6
            [action usable place]
            `[dungeon]`
            [/action usable place]
            """;
        string hash=new('A',64);
        var template=LocalPvfGiftItemTemplates.Parse(product,false,source,hash,shopProductSource:true);
        Check.Equal(2u,template.StackLimit);Check.Equal((byte)6,template.WeeklyDeletionDay!.Value);
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)65,template.FirstBagSlot);
        var saturday=new DateTimeOffset(2026,11,21,6,0,0,TimeSpan.FromHours(8));
        var grant=LocalGiftBoxRules.Grant(template,1,saturday.AddMinutes(-1));
        Check.Equal(saturday.ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
        foreach(var invalid in new[]{source.Replace("magical attack bonus","unknown stat"),source.Replace("30000 `myself`","30000 `party`")})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(product,false,invalid,hash,shopProductSource:true));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(product,false,source,hash));
    }

    private static LocalCharacter Character(params ushort[] cleared)=>TownRouteCatalogTests.Character(30,cleared) with {Town=40,Area=4};
    internal const string Permission="[need level]\n20\n[need quest]\n10 11\n[/need quest]\n[need quest or]\n12 13\n[/need quest or]\n[except quest]\n14\n[/except quest]\n";
    private static string Phase(int id,int index,string kind="completed quest")=>$"[phase shift]\n[condition]\n`[{kind}]` {id}\n[phase Index]\n{index}\n[/phase shift]\n";
    internal static LocalCommerceCatalog Fixture(Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>? change=null)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            ((Dictionary<long,string>)indices["town"])[40]="town/region.twn";
            texts["town/region.twn"]="[area]\n4 `base.map`\n[permission]\n"+Permission+"[/permission]\n[phase]\n`first.map` `second.map`\n[/phase]\n[/area]\n"+Phase(200,0)+Phase(100,1);
            texts["map/base.map"]="[NPC]\n1 `[left]` 100 100 0\n[/NPC]\n";
            texts["map/first.map"]="[NPC]\n2 `[right]` 150 100 0\n[/NPC]\n";
            texts["map/second.map"]="[NPC]\n3 `[right]` 200 100 0\n[/NPC]\n";
            for(int id=2;id<=3;id++)
            {
                ((Dictionary<long,string>)indices["npc"])[id]=$"npc/n{id}.npc";
                ((Dictionary<long,string>)indices["itemshop"])[id+1]=$"itemshop/n{id}.shp";
                texts[$"npc/n{id}.npc"]=$"[role]\n`[item shop]` {id+1}\n[/role]\n";
                texts[$"itemshop/n{id}.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1",$"[NPC]\n{id}",StringComparison.Ordinal);
            }
            change?.Invoke(texts,indices);
        });
    private static void Scenes()
    {
        var catalog=Fixture();var c=Character(10,11,12);
        catalog.RequireSale(c,1,2);Check.Equal(5u,catalog.ResolveNpc(c,1,2,10).UnitPrice);catalog.RequireDisassembly(c,1);
        Check.Equal(2,catalog.TownCount);Check.Equal(2,catalog.AreaCount);Check.Equal(3,catalog.ShopCount);
        foreach(var invalid in new[]{c with {Town=39},c with {Area=3},c with {Level=19},Character(10,12),Character(10,11),Character(10,11,12,14),
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(10,0)}}}})
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(invalid,1,2));
        catalog.RequireSale(Character(10,11,13),1,2);
        var shared=Fixture((t,_)=>t["itemshop/local.shp"]=t["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2"));
        shared.RequireSale(c,2,2);Check.Equal(5u,shared.ResolveNpc(c,2,2,10).UnitPrice);Check.Equal(1,shared.SharedShopPlacementCount);
        Check.Throws<InvalidDataException>(()=>shared.RequireSale(c,1,2));
        Check.Throws<InvalidDataException>(()=>shared.RequireSale(Character(10,11,12,200),2,2));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,1,3));Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,2,3));
        catalog.RequireSale(Character(10,11,12,100),3,4);
        catalog.RequireSale(Character(10,11,12,100,200),2,3);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Character(10,11,12,100,200),3,4));
        Check.Throws<InvalidDataException>(()=>catalog.RequireDisassembly(Character(10,11,12,200),2));
        var eventCatalog=Fixture((t,_)=>t["town/region.twn"]+=Phase(1,0,"depend townarea event"));eventCatalog.RequireSale(c,1,2);
        var unknownEvent=Fixture((t,_)=>t["town/region.twn"]+=Phase(0,0,"by event"));
        Check.Throws<InvalidDataException>(()=>unknownEvent.RequireSale(c,1,2));unknownEvent.RequireSale(Character(10,11,12,200),2,3);
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t["town/region.twn"]+=Phase(1,0,"recent clear dungeon")).RequireSale(c,1,2));
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t.Remove("map/first.map")).RequireSale(Character(10,11,12,200),2,3));
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t["town/region.twn"]=t["town/region.twn"].Replace("[except quest]","[unknown quest]").Replace("[/except quest]","[/unknown quest]")).RequireSale(c,1,2));
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t["map/base.map"]="[NPC]\n1 `[left]` 1 1 0 [condition] 9\n[/NPC]\n").RequireSale(c,1,2));
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t["itemshop/local.shp"]=t["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2")).RequireSale(c,1,2));
    }
    private static void OzmaEpisode()
    {
        LocalCommerceCatalog Prepare(int town=97,bool placeMachine=true,bool unverifiedVisibility=false)=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            ((Dictionary<long,string>)indices["town"])[town]="town/ozma.twn";
            texts["town/ozma.twn"]="[area]\n0 `ozma.map`\n[permission]\n[need level]\n100\n[need quest]\n12412\n[/need quest]\n[off quest]\n12422\n[/off quest]\n[/permission]\n[/area]\n";
            texts["map/ozma.map"]="[NPC]\n100000815 `[right]` 594 180 0\n"+(placeMachine?"100000829 `[right]` 963 242 0\n":"")+"[/NPC]\n";
            var npcs=(Dictionary<long,string>)indices["npc"];
            npcs[317]="npc/repair.npc";
            npcs[100000815]="npc/cross.npc";
            npcs[100000829]="npc/ozma-repair.npc";
            texts["npc/repair.npc"]=texts["npc/ozma-repair.npc"]="[role]\n`[item shop]` 95 `[disjoint item]` 0\n[/role]\n";
            texts["npc/cross.npc"]="[role]\n`[narration speech]` 0\n[/role]\n";
            ((Dictionary<long,string>)indices["itemshop"])[95]="itemshop/repair.shp";
            texts["itemshop/repair.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1\n","[NPC]\n317\n",StringComparison.Ordinal);
            if(unverifiedVisibility)
            {
                const string path="Contents/2021/Ozma_Raid/Quest/Ozma/Ozma_Act_12.qst";
                indices["quest"]=new Dictionary<long,string>{{12422,path}};
                texts[path]=Visible("clear","hide").Replace("[npc]\n1\n","[npc]\n100000601\n{7=``}100000829\n",StringComparison.Ordinal);
            }
        });

        var visitor=TownRouteCatalogTests.Character(100,12412) with {Town=97,Area=0};
        var catalog=Prepare();
        catalog.RequireSale(visitor,317,95);
        catalog.RequireDisassembly(visitor,100000829);
        var pending=visitor with {Gameplay=visitor.Gameplay with {Quests=visitor.Gameplay.Quests with
        {
            Active=visitor.Gameplay.Quests.Active.Add(12422,new(new string('A',64),[0],ImmutableHashSet<string>.Empty)),
            Cleared=visitor.Gameplay.Quests.Cleared.SetItem(12422,0)
        }}};
        catalog.RequireSale(pending,317,95);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(visitor,100000829,95));
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(visitor,100000815));
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(visitor,317));
        foreach(var invalid in new[]{visitor with {Level=99},TownRouteCatalogTests.Character(100) with {Town=97,Area=0},
            TownRouteCatalogTests.Character(100,12412,12422) with {Town=97,Area=0}})
        {
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(invalid,317,95));
            Check.Throws<InvalidDataException>(()=>catalog.RequireDisassembly(invalid,100000829));
        }
        Check.Throws<InvalidDataException>(()=>Prepare(placeMachine:false).RequireSale(visitor,317,95));
        Check.Throws<InvalidDataException>(()=>Prepare(town:96).RequireSale(visitor with {Town=96},317,95));
        Check.Throws<InvalidDataException>(()=>Prepare(unverifiedVisibility:true).RequireSale(visitor,317,95));
    }
    private static string Visible(string condition,string visibility)=>$"[npc visibility]\n[npc]\n1\n[/npc]\n[condition]\n`[{condition}]`\n[visibility]\n`[{visibility}]`\n[/npc visibility]\n";
    private static void CommaVisibility()
    {
        LocalCommerceCatalog Parse(string targets)=>Fixture((texts,indices)=>
        {
            texts["etc/hiddenNpc.etc"]="[hidden npc]\n1\n[/hidden npc]\n";
            indices["quest"]=new Dictionary<long,string>{{15,"quest/show.qst"},{16,"quest/hide.qst"}};
            texts["quest/show.qst"]=Visible("clear","show").Replace("[npc]\n1\n","[npc]\n"+targets+"\n",StringComparison.Ordinal);
            texts["quest/hide.qst"]=Visible("accept","hide");
        });
        var shown=Character(10,11,12,15);
        foreach(string targets in new[]{"2 , 1 , 3","2,1,3","2 1 3"})
        {
            var catalog=Parse(targets);catalog.RequireSale(shown,1,2);
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Character(10,11,12),1,2));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Character(10,11,12,15,16),1,2));
        }
        foreach(string invalid in new[]{",1","1,","2,,1","2 {7=``}1","2 ; 1","2 `unknown` 1"})
            Check.Throws<InvalidDataException>(()=>Parse(invalid).RequireSale(shown,1,2));
    }
    private static void NativeVisibilitySeparators()
    {
        var strings=new Dictionary<int,string>{{1,"[npc visibility]"},{2,"[npc]"},{3,"[/npc]"},
            {4,"[/npc visibility]"},{5,","},{6,"unknown"},{7,"[pre required quest]"}};
        byte[] Tokens(params (byte Type,int Value)[] rows)=>rows.SelectMany(row=>
            new[]{row.Type}.Concat(BitConverter.GetBytes(row.Value))).ToArray();
        string Decode(byte[] raw)=>PvfArchive.DecodeNpcVisibilityScriptBounded(raw,id=>strings[id],id=>strings[id],true,4096);
        byte[] raw=Tokens((3,1),(3,2),(0,2),(7,5),(0,1),(3,3),(3,4),(3,7),(0,15),(7,5),(0,16));
        string decoded=Decode(raw);
        Check.True(CommerceResourceTexts.Section(CommerceResourceTexts.Block(decoded,"npc visibility"),"npc").Contains(", ",StringComparison.Ordinal));
        Check.True(CommerceResourceTexts.Section(decoded,"pre required quest").Contains("{7=``}",StringComparison.Ordinal));
        Check.True(Decode(Tokens((3,1),(3,2),(0,2),(7,6),(0,1),(3,3),(3,4))).Contains("{7=``}",StringComparison.Ordinal));
        Check.True(PvfArchive.DecodeScriptBounded(raw,id=>strings[id],4096).Contains("{7=``}",StringComparison.Ordinal));
        Check.Throws<InvalidDataException>(()=>Decode(raw[..^1]));
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeNpcVisibilityScriptBounded(raw,id=>strings[id],id=>strings[id],true,3));
    }
    private static Task ActualSeberin()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);
        catalog.Prepare();
        const uint npc=611, shop=100000000, fragment=10307438;
        var visitor=TownRouteCatalogTests.Character(100,5936) with {Town=54,Area=1};
        var buyer=visitor with {Gameplay=visitor.Gameplay with
            {Quests=visitor.Gameplay.Quests with {Cleared=visitor.Gameplay.Quests.Cleared.Add(5962,1)}}};
        var offer=catalog.ResolveNpc(buyer,npc,shop,fragment);
        Check.True(catalog.NpcPurchaseOffers(buyer,npc).Any(o=>o.TemplateId==fragment));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(visitor,npc,shop));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer with {Town=38,Area=0},npc,shop));
        var replaced=buyer with {Gameplay=buyer.Gameplay with
            {Quests=buyer.Gameplay.Quests with {Cleared=buyer.Gameplay.Quests.Cleared.Add(6356,1)}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(replaced,npc,shop));

        var payment=offer.Purchase!.Payments.Single();
        Check.Equal(10307917u,payment.Template.TemplateId);
        Check.Equal(1u,payment.Count);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var material=new LocalItemAsset(Guid.NewGuid(),payment.Template,1,0,payment.Template.FirstBagSlot,
            new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,0,[]){Items=[material]};
        var proof=new LocalNpcPurchaseProof(new(1,fragment,1,npc,shop),DateTimeOffset.UtcNow,0);
        var result=LocalNpcPurchaseRules.Plan(account,assets,proof,catalog);
        var granted=result.Assets.Items.Single();
        Check.Equal(fragment,granted.Template.TemplateId);
        Check.Equal(1u,granted.Count);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,assets with {Items=[]},proof,catalog));
        return Task.CompletedTask;
    }
    private static Task ActualLucille()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);
        catalog.Prepare();
        const uint npc=100000602, shop=100000348, box=490019755;
        LocalCharacter Buyer(params ushort[] history)=>TownRouteCatalogTests.Character(100,history) with {Town=92,Area=0,Job=6};
        LocalCharacter Accept(LocalCharacter c,ushort quest)=>c with {Gameplay=c.Gameplay with
            {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(quest,new(new string('A',64),[1],[]))}}};
        var buyer=Accept(Buyer(12353,12360),12361);
        var offer=catalog.ResolveNpc(buyer,npc,shop,box);
        var cost=offer.Purchase!.Payments.Single();
        Check.Equal(10317419u,cost.Template.TemplateId);
        Check.Equal(235u,cost.Count);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var material=new LocalItemAsset(Guid.NewGuid(),cost.Template,770,0,cost.Template.FirstBagSlot,
            new(0,0),new byte[119].ToImmutableArray(),[]);
        var bag=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,0,[]){Items=[material]};
        var proof=new LocalNpcPurchaseProof(new(1,box,1,npc,shop),DateTimeOffset.UtcNow,0);
        var result=LocalNpcPurchaseRules.Plan(account,bag,proof,catalog);
        Check.Equal(535u,result.Assets.Items.Single(i=>i.Template.TemplateId==cost.Template.TemplateId).Count);
        Check.Equal(1u,result.Assets.Items.Single(i=>i.Template.TemplateId==box).Count);
        catalog.RequireSale(Accept(Buyer(12363),12371),npc,shop);
        catalog.RequireSale(Buyer(12353,12360,12361,12372),npc,shop);
        foreach(ushort replacement in new ushort[]{12373,12374})
        {
            var after=Buyer(12353,12360,12361,12372,replacement);
            catalog.RequireSale(after,npc,shop);
            foreach(ushort hide in new ushort[]{12384,12401})
                Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Buyer(12353,12360,12361,12372,replacement,hide),npc,shop));
        }
        foreach(var hidden in new[]{Buyer(12353),Accept(Buyer(12353,12360,12361),12372),
            buyer with {Area=1},buyer with {Level=99},Buyer(12360)})
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(hidden,npc,shop));
        return Task.CompletedTask;
    }
    private static Task ActualReplacementMerchants()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);
        catalog.Prepare();
        void Offer(LocalCharacter buyer,uint npc,uint shop,uint item)
        {
            Check.True(catalog.NpcPurchaseOffers(buyer,npc).Any(o=>o.TemplateId==item));
            Check.Equal(item,catalog.ResolveNpc(buyer,npc,shop,item).Purchase!.Product.TemplateId);
        }
        LocalCharacter BlackMarket(params ushort[] quests)=>TownRouteCatalogTests.Character(100,quests) with {Town=54,Area=1};
        var before=BlackMarket(5936,5962,6045,6352);
        var after=BlackMarket(5936,5962,6045,6352,6356);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(before,100000175,100000065));
        Offer(after,100000175,100000065,10307438);
        Offer(after,100000175,100000065,10308623);
        Offer(after,100000175,100000065,10308813);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(after,611,100000000));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(after with {Area=2},100000175,100000065));

        LocalCharacter Chantri(params ushort[] quests)=>TownRouteCatalogTests.Character(100,quests) with {Town=92,Area=0};
        var mia=Chantri(12353,12360,12361);
        Offer(mia,100000606,100000350,10318092);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Chantri(12353),100000606,100000350));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(mia with {Area=1},100000606,100000350));
        foreach(ushort branch in new ushort[]{12373,12374})
        {
            var replacement=Chantri(12353,12360,12361,12372,branch) with {Town=93,Area=1};
            Offer(replacement,100000608,100000349,10317419);
            catalog.RequireNpc(replacement,100000650);
            Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(replacement,100000608));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(replacement with {Level=99},100000608,100000349));
        }
        var original=mia with {Town=93,Area=1};
        catalog.RequireNpc(original,100000608);
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(original,100000650));
        ActualLindsay(catalog);
        return Task.CompletedTask;
    }
    private static Task ActualHelga()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        uint[] ids=[10317915,10317916,10317917,10317918,490019755,490019984,10317419];
        foreach(ushort[] history in new ushort[][]{[12353,12384],[12363,12401]})
        {
            var qualified=TownRouteCatalogTests.Character(100,history) with {Town=92,Area=0};
            catalog.RequireSale(qualified,100000672,100000362);
            foreach(uint id in ids)
            {
                var offer=catalog.ResolveNpc(qualified,100000672,100000362,id);
                Check.Equal(id,offer.Purchase!.Product.TemplateId);
                Check.True(offer.Purchase.Payments.Length>0);
            }
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(qualified with {Level=99},100000672,100000362));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(qualified with {Town=80,Area=0},100000672,100000362));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(TownRouteCatalogTests.Character(100,history[0]) with {Town=92,Area=0},100000672,100000362));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(TownRouteCatalogTests.Character(100,history[1]) with {Town=92,Area=0},100000672,100000362));
        }
        Check.True(!catalog.MerchantGaps.Any(gap=>gap.Npc==100000672));
        Check.True(!catalog.ProductGaps.Any(gap=>gap.Npc==100000672&&ids.Contains(gap.Item)));
        return Task.CompletedTask;
    }
    private static void OffscreenNpcs()
    {
        var c=Character(10,11,12);
        string Row(int id,string x,string y)=>$"{id} `[left]` {x} {y} 0";
        LocalCommerceCatalog Parse(string body)=>Fixture((t,_)=>t["map/base.map"]="[NPC]\n"+body+"\n[/NPC]\n");
        foreach(string body in new[]{Row(2,"-156","89")+"\n"+Row(1,"473","105"),
            Row(1,"473","105")+"\n"+Row(2,"2","-1"),Row(1,"+473","+105")+"\n"+Row(2,"-32768","0")})
        {
            var catalog=Parse(body);catalog.RequireSale(c,1,2);
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,2,3));
        }
        foreach(string bad in new[]{Row(1,"-1","100"),Row(1,"100","-1"),Row(1,"473","105")+"\n"+Row(2,"-32769","0"),
            Row(1,"473","105")+"\n"+Row(2,"32768","0"),Row(1,"473","105")+"\n"+Row(2,"bad","0"),
            Row(1,"473","105")+" [condition] 7"})
            Check.Throws<InvalidDataException>(()=>Parse(bad).RequireSale(c,1,2));
        var conditional=Fixture((t,_)=>t["map/base.map"]="[condition]\n1\n[NPC]\n"+Row(1,"473","105")+"\n[/NPC]\n[/condition]\n");
        Check.Throws<InvalidDataException>(()=>conditional.RequireSale(c,1,2));
    }
    private static void VisibilityRestoration()
    {
        LocalCommerceCatalog Parse(string requirements="[pre required quest]\n16\n[/pre required quest]\n",string middle="",string earlier="",bool clearHide=true)
            =>Fixture((texts,indices)=>
            {
                indices["quest"]=new Dictionary<long,string>{{15,"quest/show.qst"},{16,"quest/hide.qst"},{17,"quest/middle.qst"}};
                texts["quest/show.qst"]=Visible("clear","show")+requirements;
                texts["quest/hide.qst"]=Visible("accept","hide")+(clearHide?Visible("clear","hide"):"")+earlier;
                texts["quest/middle.qst"]=middle;
            });
        var hidden=Character(10,11,12,16);var restored=Character(10,11,12,15,16,17);
        var catalog=Parse();Check.Throws<InvalidDataException>(()=>catalog.RequireSale(hidden,1,2));catalog.RequireSale(restored,1,2);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(restored with {Gameplay=restored.Gameplay with
            {Quests=restored.Gameplay.Quests with {Cleared=restored.Gameplay.Quests.Cleared.SetItem(15,0)}}},1,2));
        var active=restored with {Gameplay=restored.Gameplay with {Quests=restored.Gameplay.Quests with
            {Active=restored.Gameplay.Quests.Active.Add(16,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(active,1,2));
        string Required(string rows)=>"[pre required quest]\n"+rows+"\n[/pre required quest]\n";
        Parse(Required("17"),Required("16")).RequireSale(restored,1,2); // Indirect order, not numeric ID order.
        Parse(Required("16 17")).RequireSale(restored,1,2); // Every member of this AND group is required.
        Parse(Required("16")+Required("17"),Required("16")).RequireSale(restored,1,2); // Both OR branches imply the earlier quest.
        // A merge quest restores the NPC after the actually completed job branch.
        Parse(Required("16")+Required("17")).RequireSale(Character(10,11,12,15,16),1,2);
        foreach(var blocked in new[]{Parse(""),Parse(Required("17")),Parse(Required("16")+Required("17")),
            Parse(Required("16"),earlier:Required("15")),Parse(Required("17"),Required("17")),
            Parse("[pre required quest]\n16\n"),Parse(Required("{7=``}16")),Parse(Required("0")),Parse(Required("18"))})
            Check.Throws<InvalidDataException>(()=>blocked.RequireSale(restored,1,2));
        // A clear-show in the same quest follows its accept-hide, but does not
        // override another hide explicitly declared at the same clear boundary.
        var same=Fixture((texts,indices)=>{indices["quest"]=new Dictionary<long,string>{{15,"quest/same.qst"}};
            texts["quest/same.qst"]=Visible("accept","hide")+Visible("clear","show");});
        same.RequireSale(restored,1,2);
        var ambiguous=Fixture((texts,indices)=>{indices["quest"]=new Dictionary<long,string>{{15,"quest/same.qst"}};
            texts["quest/same.qst"]=Visible("clear","hide")+Visible("clear","show");});
        Check.Throws<InvalidDataException>(()=>ambiguous.RequireSale(restored,1,2));
    }
    private static void Visibility()
    {
        void Resources(Dictionary<string,string> texts,Dictionary<string,IReadOnlyDictionary<long,string>> indices)
        {
            texts["etc/hiddenNpc.etc"]="[hidden npc]\n1\n[/hidden npc]\n[npc visibility quest sequence]\n[/npc visibility quest sequence]\n";
            indices["quest"]=new Dictionary<long,string>{{15,"quest/show.qst"},{16,"quest/hide.qst"}};
            texts["quest/show.qst"]=Visible("clear","show");texts["quest/hide.qst"]=Visible("accept","hide");
        }
        var c=Character(10,11,12);var catalog=Fixture(Resources);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,1,2));
        var shown=Character(10,11,12,15);catalog.RequireSale(shown,1,2);
        var active=shown with {Gameplay=shown.Gameplay with {Quests=shown.Gameplay.Quests with {Active=shown.Gameplay.Quests.Active.Add(16,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(active,1,2));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Character(10,11,12,15,16),1,2));
        var hiddenShared=Fixture((t,i)=>{Resources(t,i);t["itemshop/local.shp"]=t["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2");});
        Check.Throws<InvalidDataException>(()=>hiddenShared.RequireSale(c,2,2));hiddenShared.RequireSale(shown,2,2);
        Check.Throws<InvalidDataException>(()=>Fixture((t,i)=>{Resources(t,i);t["quest/show.qst"]=Visible("clearable","show");}).RequireSale(shown,1,2));
        Check.Throws<InvalidDataException>(()=>Fixture((t,i)=>{Resources(t,i);t["quest/show.qst"]=Visible("clear","show").Replace("[npc]\n1","[npc]\n{7=``}1");}).RequireSale(shown,1,2));
        var ambiguous=Fixture((t,_)=>t["npc/local.npc"]+="[role]\n`[item shop]` 2\n[/role]\n");
        Check.Throws<InvalidDataException>(()=>ambiguous.RequireSale(c,1,2));Check.True(ambiguous.MerchantGaps.Any(g=>g.Npc==1));
        var missing=Fixture((t,_)=>t.Remove("itemshop/local.shp"));Check.Throws<InvalidDataException>(()=>missing.RequireSale(c,1,2));
        missing.RequireSale(Character(10,11,12,200),2,3);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var templates=new LocalPvfItemTemplates(provider);templates.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        templates.Prepare(catalog.TemplateIds);Check.True(templates.Get(2500000) is not null);
        var counts=LocalTownResourceTests.ReviewedTownCounts(config.PvfPath, out var pvfSha256);
        Check.Equal(counts.Towns,catalog.TownCount);Check.Equal(counts.Declared,catalog.AreaCount);Check.True(catalog.MerchantCount>80&&catalog.ShopCount>80);
        var c=TownRouteCatalogTests.Character(100,3156,3159,3161,3194) with {Town=40,Area=1};
        catalog.RequireSale(c,11,4);catalog.RequireSale(c with {Area=4},317,95);catalog.RequireSale(c with {Area=7},317,95);
        catalog.RequireSale(c with {Area=3},30,33);Check.Equal(10000u,catalog.ResolveNpc(c with {Area=3},30,33,2500000).UnitPrice);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,317,95));Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,11,95));
        var storm=c with {Area=7,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6352,1)}}};
        catalog.RequireSale(storm,100000425,400000106);Check.Throws<InvalidDataException>(()=>catalog.RequireSale(storm,317,95));
        byte jelva=checked((byte)provider.ReadIndex("town",1048576).Entries.Single(row=>row.Value.Equals("Town/Jelva.twn",StringComparison.OrdinalIgnoreCase)).Key);
        var shared=TownRouteCatalogTests.Character(100,3779) with {Town=jelva,Area=2};
        catalog.RequireNpc(shared,354);catalog.RequireSale(shared,317,95);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(shared,354,95));Check.True(catalog.SharedShopPlacementCount>0);
        var ozma=TownRouteCatalogTests.Character(100,12412) with {Town=97,Area=0};
        catalog.RequireSale(ozma,317,95);catalog.RequireDisassembly(ozma,100000829);
        var resources=new CommerceResourceTexts(provider);
        var machineVisibility=TownCommerceVisibility.Read(resources,new Dictionary<uint,string>
            {{100000829,resources.Text(resources.Resolve("npc",100000829))}},[]);
        Check.True(machineVisibility.Allows(ozma,100000829));
        Check.True(!machineVisibility.Allows(ozma with {Town=96},100000829));
        Check.True(!machineVisibility.Allows(TownRouteCatalogTests.Character(100,12412,12422) with {Town=97,Area=0},100000829));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(ozma,100000829,95));
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(ozma,100000815));
        foreach(var invalid in new[]{ozma with {Level=99},TownRouteCatalogTests.Character(100) with {Town=97,Area=0},
            TownRouteCatalogTests.Character(100,12412,12422) with {Town=97,Area=0}})
        {
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(invalid,317,95));
            Check.Throws<InvalidDataException>(()=>catalog.RequireDisassembly(invalid,100000829));
        }
        var abelro=c with {Area=0};
        foreach(byte job in new byte[]{0,7,15})
        {
            var buyer=abelro with {Job=job};catalog.RequireSale(buyer,144,94);
            foreach(uint item in new uint[]{1106,1107,3658,1026})
            {
                Check.Equal(item,catalog.ResolveNpc(buyer,144,94,item).TemplateId);
                Check.True(templates.Get(item) is not null);
            }
        }
        var secondaryIds=LocalPvfNpcShopCatalog.ParseProducts(resources.Text(resources.Resolve("itemshop",94)),0);
        Check.Equal(23,secondaryIds.Count);
        foreach(uint item in secondaryIds.Select(id=>(uint)id))
        {
            Check.Equal(item,catalog.ResolveNpc(abelro,144,94,item).TemplateId);
            Check.True(templates.Get(item) is not null,$"Secondary shop product {item} lacks a complete acquisition template");
        }
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(abelro with {Area=1},144,94));
        var yunke=TownRouteCatalogTests.Character(100,8718,8720) with {Town=125,Area=1};
        catalog.RequireNpc(yunke,400001140);catalog.RequireSale(yunke,400001122,400000109);
        foreach(uint item in new uint[]{490015913,490016662,490015917,490017023,490015922,490016957,490706388,490706392,490706393,490706389,490017338,490017339,490017340,490017341})
            Check.Equal(item,catalog.ResolveNpc(yunke,400001122,400000109,item).TemplateId);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(TownRouteCatalogTests.Character(100,8718) with {Town=125,Area=1},400001122,400000109));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(yunke with {Level=99},400001122,400000109));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(yunke with {Area=0},400001122,400000109));
        Check.True(!catalog.MerchantGaps.Any(gap=>gap.Npc==400001140));
        // 119/0 ((r)Gate_dnfaos.map) resolves cleanly in CommerceScenes with zero scene gaps (its NPC 32 is the Seria storehouse chest, not a shop).
        Check.True(!catalog.SceneGaps.Any(gap=>gap.Town==119&&gap.Area==0));
        // 75/0 (Death Valley episode) resolves cleanly in CommerceScenes with zero scene gaps.
        Check.True(!catalog.SceneGaps.Any(gap=>gap.Town==75&&gap.Area==0));
        // Inactive zombie dungeon event NPC 20181 (activity 2359) is summarized rather than warned, and closed at runtime.
        Check.True(catalog.InactiveActivityNpcs.Any(n=>n.Npc==20181&&n.ActivityId==2359));
        Check.True(!catalog.MerchantGaps.Any(gap=>gap.Npc==20181||gap.Shop==1291));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(TownRouteCatalogTests.Character(100) with {Town=39,Area=7},20181,1291));
        // Arena `pvp job` shops (Chobung 157/73 + shared 465/73, Sizki 323/103) load without merchant gaps while blocking [medal] items.
        Check.True(!catalog.MerchantGaps.Any(gap=>gap.Npc is 157 or 465 or 323));
        var arenaProbe=TownRouteCatalogTests.Character(100,3156,3159,3161,3194,3223,3248,3280,3332,3616);
        LocalCharacter? FindShopScene(uint wireNpc,uint shopId)
        {
            for(ushort t=1;t<=135;t++)for(ushort a=0;a<16;a++)
            {
                var candidate=arenaProbe with {Town=t,Area=a};
                try{catalog.RequireSale(candidate,wireNpc,shopId);return candidate;}
                catch(InvalidDataException){}
            }
            return null;
        }
        var sizkiVisitor=FindShopScene(323,103)??throw new InvalidDataException("Sizki shop 323/103 has no reachable town placement");
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(sizkiVisitor,323,103,10315599));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(arenaProbe with {Town=38,Area=1},323,103));
        var chobungVisitor=FindShopScene(157,73)??throw new InvalidDataException("Chobung shop 157/73 has no reachable town placement");
        Check.Equal(490005954u,catalog.ResolveNpc(chobungVisitor,157,73,490005954).TemplateId);
        Check.True(templates.Get(490005954) is not null);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(chobungVisitor,465,73));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(chobungVisitor,157,73,10315599));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(arenaProbe with {Town=38,Area=1},157,73));
        // The cloud archive includes NPC 24's shop 18. The other two reviewed archives lack its index entry.
        var sourceShopIds=provider.ReadIndex("itemshop",1048576).Entries;
        bool hasShop18=pvfSha256=="5480B0C2985738A3923169B24B946D98F738D881C62F254B9D9124068A209542";
        Check.Equal(hasShop18,sourceShopIds.ContainsKey(18));
        Check.True(!sourceShopIds.ContainsKey(1209));
        Check.Equal(26,catalog.MerchantGaps.Count(g=>g.Stage=="NpcIndex"));
        Check.True(!sourceShopIds.ContainsKey(101298));
        (uint Npc,uint Shop)[] expectedShopGaps=hasShop18?[(20016,1209),(20315,101298)]:[(24,18),(20016,1209),(20315,101298)];
        Check.True(catalog.MerchantGaps.Where(g=>g.Stage=="ShopIndex").Select(g=>(g.Npc,g.Shop))
            .OrderBy(g=>g.Npc).SequenceEqual(expectedShopGaps));
        Check.True(catalog.MerchantGaps.All(g=>!string.IsNullOrWhiteSpace(g.Stage)&&!string.IsNullOrWhiteSpace(g.References)));
        File.WriteAllText(Path.Combine(Program.Work,"town-commerce-coverage.json"),JsonSerializer.Serialize(new{catalog.TownCount,catalog.AreaCount,catalog.MerchantCount,catalog.ShopCount,catalog.SharedShopPlacementCount,InactiveActivityNpcCount=catalog.InactiveActivityNpcs.Length,catalog.SceneGaps,catalog.MerchantGaps},new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }
}
