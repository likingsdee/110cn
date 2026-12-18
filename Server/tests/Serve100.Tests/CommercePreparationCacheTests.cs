using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommercePreparationCacheTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in StartupCases())yield return test;
        foreach(var test in DisassemblyPreparationCases())yield return test;
        foreach(var test in TitleDurabilityCacheCases())yield return test;
        yield return ("PVF preparation cache restores commerce and mail facts without reopening item chunks",Reopen);
        yield return ("PVF ordinary template batches reuse unchanged snapshots and publish additions only on success",TemplateBatches);
    }

    private static Task TemplateBatches()
    {
        const string material="[stackable type]\n`[material]` 0\n[attach type]\n`[free]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n100\n";
        string source=ResourceCacheTests.Write("ordinary-template-batches",
            Entry("list/equipment.lst","20 `equipment/unused.equ`\n"),
            Entry("list/stackable.lst","10 `stackable/first.stk`\n11 `stackable/second.stk`\n12 `stackable/unsupported.stk`\n"),
            Entry("stackable/first.stk",material),Entry("stackable/second.stk",material),Entry("stackable/unsupported.stk","[stackable type]\n`[unknown]` 0\n"));
        using var provider=new PvfResourceProvider(source);
        var items=new LocalPvfItemTemplates(provider);
        Check.Equal(1,items.Prepare([10]));
        var prepared=items.PreparedTemplateIds;
        Check.Equal(1,items.Prepare([10,10,12]));
        Check.True(ReferenceEquals(prepared,items.PreparedTemplateIds));
        Check.Equal(2,items.Prepare([11,999]));
        Check.True(items.Get(11) is not null&&items.Get(999) is null&&prepared.SequenceEqual(new uint[]{10}));
        return Task.CompletedTask;
    }

    private static Task Reopen()
    {
        const string basicEquipment="[value]\n100\n[grade]\n10\n[durability]\n45\n[rarity]\n0\n";
        const string repairable=basicEquipment+"[repair price]\n30\n";
        const string equipped=repairable+"[weight]\n5\n[weight]\n9\n[attach type]\n`[free]`\n[trade limit max]\n2\n[usable period]\n7\n";
        string unitRates="[repair cost rate by upgrade level]\n"+string.Join(' ',Enumerable.Repeat("1",108))+"\n[/repair cost rate by upgrade level]\n";
        string source=ResourceCacheTests.Write("commerce-preparation",
            Entry("equipment/main.equ",equipped),
            Entry("equipment/no-sale.equ",repairable+"[not for sale]\n1\n"),
            Entry("equipment/no-disassembly.equ",basicEquipment+"[cannot disjoint]\n1\n"),
            Entry("stackable/cube.stk","[weight]\n0\n"),
            Entry("stackable/extra.stk","[weight]\n3\n[attach type]\n`[free]`\n[attach type]\n`[free]`\n"),
            Entry("list/equipment.lst","20 `equipment/main.equ`\n21 `equipment/no-sale.equ`\n22 `equipment/no-disassembly.equ`\n"),
            Entry("list/stackable.lst","10 `stackable/cube.stk`\n11 `stackable/extra.stk`\n"),
            Entry("list/town.lst","38 `town/local.twn`\n"),
            Entry("town/local.twn","[area]\n0 `local.map`\n[/area]\n"),
            Entry("map/local.map","[NPC]\n1 `[left]` 100 100 0\n[/NPC]\n"),
            Entry("list/npc.lst","1 `npc/local.npc`\n"),
            Entry("npc/local.npc","[role]\n`[disjoint item]` 0\n[/role]\n"),
            Entry("list/itemshop.lst","1 `itemshop/local.shp`\n"),
            Entry("list/quest.lst","1 `quest/local.qst`\n"),
            Entry("quest/local.qst","\n"),
            Entry("etc/(r)cerashop.etc","[recoveryitem]\n99 999 3 0 0 7 `unsupported` 0 0\n[/recoveryitem]\n"),
            Entry("etc/chn_coupon.etc","\n"),
            Entry("etc/chn_cerashop_multibonus.etc","\n"),
            Entry("equipment/pricetable.tbl","[rate]\n200\n[repair cost]\n0.5\n"),
            Entry("etc/upgrade.etc",unitRates),
            Entry("etc/amplifyupgrade.etc",unitRates),
            Entry("etc/disjoint.etc","[cube creation const]\n100 2\n[cube index]\n`[no element]` 10\n[/cube index]\n"
                +"[additional result]\n1 11\n[additional result const]\n1 1 100 0\n"),
            Entry("etc/goldlimitbylevel.etc","[gold limit from level]\n"
                +string.Join('\n',Enumerable.Range(0,101).Select(level=>$"{level} 500"))+"\n[/gold limit from level]\n"));
        string sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        string directory=Path.Combine(Program.Work,"commerce-preparation-cache");
        string itemHash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(equipped)));
        var template=new LocalItemTemplate(20,LocalItemKind.Weapon,0,63,12,1,45,1,ushort.MaxValue,itemHash);
        var expectedRepair=new LocalEquipmentRepairDefinition(20,itemHash,10,30,45,0.5f){SupportsCrafted=true};
        var expectedAttachment=new LocalPlayerMailAttachmentPolicy(20,itemHash,LocalMailAttachmentRule.TradeLimit,true);
        var loaded=new HashSet<int>();
        PvfResourceProvider Open()=>new(source,null,ResourceCacheSettings.Default,
            new ResourceLoadObserver(Chunk:chunk=>{loaded.Add(chunk);}),directory,sha256);
        void PrepareAndCheck(PvfResourceProvider provider)
        {
            var commerce=new LocalCommerceCatalog(provider);
            commerce.Prepare();
            foreach(uint id in new uint[]{20,21,22,10,20})commerce.PreheatItem(id);
            Check.Equal(18u,commerce.SalePrice(20));
            Check.Equal(0u,commerce.SalePrice(10));
            Check.Throws<InvalidDataException>(()=>commerce.SalePrice(21));
            Check.Equal(18u,commerce.SalePrice(22));
            var rewards=commerce.DisassemblyRewards(20,new Random(1));
            Check.Equal(2,rewards.Count);
            Check.Equal(2u,rewards[10]);
            Check.Equal(1u,rewards[11]);
            Check.Throws<InvalidDataException>(()=>commerce.DisassemblyRewards(21));
            Check.Throws<InvalidDataException>(()=>commerce.DisassemblyRewards(22));
            Check.Equal(expectedRepair,commerce.FindRepair(20));
            Check.True(commerce.FindRepair(21) is not null && commerce.FindRepair(22) is null);
            var mail=new LocalPlayerMailPolicy(provider,new Items(template));
            Check.Equal(2,mail.Prepare([20,11]));
            Check.Equal(9L,mail.ItemWeight(20));
            Check.Equal(3L,mail.ItemWeight(11));
            Check.Equal(expectedAttachment,mail.Attachment(20));
            Check.True(mail.Attachment(11) is null);
        }
        using(var cold=Open())
        {
            PrepareAndCheck(cold);
            Check.True(Enumerable.Range(0,5).All(loaded.Contains));
            cold.FlushPreparationCache();
        }
        loaded.Clear();
        using(var warm=Open())
        {
            PrepareAndCheck(warm);
            var wrongHash=new LocalPlayerMailPolicy(warm,new Items(template with {ResourceHash=new string('0',64)}));
            Check.Throws<InvalidDataException>(()=>wrongHash.Prepare([20]));
            Check.True(wrongHash.Attachment(20) is null);
            Check.True(!Enumerable.Range(0,5).Any(loaded.Contains));
            Check.True(warm.PreparationCacheInfo.Hits>=7);
        }
        return Task.CompletedTask;
    }

    private static (string Path,byte[] Body,int Type) Entry(string path,string value)=>(path,Encoding.ASCII.GetBytes(value),0);
    private sealed class Items(LocalItemTemplate template):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
    }
}
