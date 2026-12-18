using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class NpcCargoTransportResourceTests
{
    private static readonly string Hash=new('A',64),EquipmentHash=new('B',64),ListHash=new('C',64);
    private const string Config="""
        [stone type]
        7
        [cargo transport stone grade]
        1 10 1 61 70 3 71 80 4 81 86 4 87 90 5 91 95 6 96 100 7
        [/cargo transport stone grade]
        [cargo transport stone enable equip type]
        `[weapon]` `[coat]` `[wrist]` `[earring]`
        [/cargo transport stone enable equip type]
        [cargo transport stone rarity weight]
        2 1 3 2 4 6 5 8 6 5 7 6
        [/cargo transport stone rarity weight]
        [cargo transport stone soul index]
        2 10099773 3 10099774 4 10158124 5 3311 6 10099775 7 10158124
        [/cargo transport stone soul index]
        [cargo transport stone soul weight]
        2 10 10 10 10 3 10 10 10 10 4 3 4 4 4 5 -1 -1 -1 -1 6 2 2 2 2 7 3 4 4 4
        [/cargo transport stone soul weight]
        [cargo transport stone chronicle cost]
        250
        [cargo transport stone element crystals cost weight]
        3167 2 1 1 1 1 3 2 2 2 2 4 8 10 10 15 5 8 8 8 8 6 4 4 4 4 7 8 10 10 15
        [/cargo transport stone element crystals cost weight]
        [cargo transport stone epic piece cost weight]
        3 4 4 4
        [cargo transport stone particular cost]
        4 95 10306130 30 4 100 10312876 150 7 100 10312876 150
        [/cargo transport stone particular cost]
        [/stone type]
        """;
    private const string Extra="""
        [epic item list 100lv]
        [require item]
        10313059 125
        [item list]
        5000 5001 5002 5003
        [/item list]
        [/epic item list 100lv]
        [mythology item list 100lv]
        [require item]
        4 10313059 125 5 490023249 6
        [/require item]
        [item list]
        6000
        [/item list]
        [/mythology item list 100lv]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("NPC cargo quote mirrors native four families and fixed additional material slots",Families);
        yield return("NPC cargo quote prices own epic pieces independently of particular material and honors item-list suppression",Pieces);
        yield return("NPC cargo quote refuses unknown supplementary costs and freezes resource identities",Restrictions);
        yield return("NPC cargo preparation publishes immutable quotes only for prepared equipment",Preparation);
        yield return("NPC cargo signed level adjustment changes only grade pricing and preserves original particular level",AdjustedLevel);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 NPC cargo quotes epic and mythology supplemental IDs from the matching resources",Actual);}
    private static LocalCargoTransportEquipment Equipment(uint id,string family="coat",byte rarity=4,byte level=100)
        =>new(id,EquipmentHash,family,rarity,level,false,false,false);
    private static LocalNpcCargoTransportQuote Quote(LocalCargoTransportEquipment item)
        =>LocalCargoTransportCatalog.ReadNpcQuote(item,Config,Hash,Extra,ListHash)!;
    private static void Cost(LocalNpcCargoTransportQuote quote,uint id,uint count,bool piece=false)
        =>Check.Equal(count,quote.Costs.Single(row=>row.Template==id&&row.EpicPiece==piece).Count);
    private static Task Families()
    {
        foreach(var (id,family,soul,crystals) in new (uint,string,uint,uint)[]{(5000,"weapon",126,336),(5001,"coat",168,420),
            (5002,"wrist",168,420),(5003,"earring",168,630)})
        {
            var quote=Quote(Equipment(id,family));Cost(quote,10158124,soul);Cost(quote,3167,crystals);
            Cost(quote,10312876,150);Cost(quote,10313059,125);Check.Equal(4,quote.Costs.Length);
            Check.Equal(EquipmentHash,quote.EquipmentHash);Check.Equal(id,quote.TemplateId);
        }
        var mythic=Quote(Equipment(6000,"coat",7));Cost(mythic,10158124,168);Cost(mythic,3167,420);
        Cost(mythic,10312876,150);Cost(mythic,10313059,125);Cost(mythic,490023249,6);Check.Equal(5,mythic.Costs.Length);
        var chronicle=Quote(Equipment(8000,"weapon",5,85));Cost(chronicle,3311,250);Check.True(chronicle.Costs.All(row=>!row.EpicPiece));
        return Task.CompletedTask;
    }
    private static Task Pieces()
    {
        var quote=Quote(Equipment(9000,"weapon",4,95));Cost(quote,9000,108,true);Cost(quote,10306130,30);
        // A particular material does not suppress the equipment's own epic-piece wallet cost.
        var hundred=Quote(Equipment(9000,"coat"));Cost(hundred,9000,168,true);Cost(hundred,10312876,150);
        Check.True(Quote(Equipment(5000)).Costs.All(row=>!row.EpicPiece));
        Check.True(Quote(Equipment(9000,"weapon",4,65)).Costs.All(row=>!row.EpicPiece));
        var eightySix=Quote(Equipment(9000,"weapon",4,86));Cost(eightySix,10158124,72);
        var eightySeven=Quote(Equipment(9000,"weapon",4,87));Cost(eightySeven,10158124,90);
        return Task.CompletedTask;
    }
    private static Task Restrictions()
    {
        Check.True(LocalCargoTransportCatalog.ReadNpcQuote(Equipment(5000,"title name"),Config,Hash,Extra,ListHash) is null);
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadNpcQuote(Equipment(5000),Config,Hash,Extra+"\n[unknown surcharge]\n1 2\n",ListHash));
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadNpcQuote(Equipment(5000),Config,Hash,Extra.Replace("4 10313059 125 5 490023249 6","4 10313059 125 6 490023249 6",StringComparison.Ordinal),ListHash));
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadNpcQuote(Equipment(5000),Config.Replace("3167 2 1 1 1 1","3167 2 1 1",StringComparison.Ordinal),Hash,Extra,ListHash));
        Check.True(Quote(Equipment(5000)).ResourceHash!=LocalCargoTransportCatalog.ReadNpcQuote(Equipment(5000),Config,new('D',64),Extra,ListHash)!.ResourceHash);
        return Task.CompletedTask;
    }
    private sealed class Templates:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>null;}
    private static Task Preparation()
    {
        var texts=new Dictionary<string,string>{{"etc/cargotransportstone.etc",Config},{"etc/cargotransportstone_itemlist.etc",Extra},
            {"equipment/target.equ","[equipment type]\n`[coat]`\n[rarity]\n4\n[minimum level]\n100\n"}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"equipment",new Dictionary<long,string>{{5000,"equipment/target.equ"}}},{"stackable",new Dictionary<long,string>()}};
        var catalog=LocalCargoTransportCatalog.Parse(texts,indices,new Templates());
        Check.True(catalog.QuoteNpc(5000) is null);Check.Equal(1,catalog.Prepare([5000]));
        var quote=catalog.QuoteNpc(5000)!;Cost(quote,10158124,168);Cost(quote,10313059,125);
        texts["etc/cargotransportstone_itemlist.etc"]="[unknown surcharge]\n1 2\n";
        Check.True(ReferenceEquals(quote,catalog.QuoteNpc(5000)));Check.Equal(1,catalog.Prepare([5000]));
        var unsupported=LocalCargoTransportCatalog.Parse(texts,indices,new Templates());unsupported.Prepare([5000]);
        Check.True(unsupported.Equipment(5000) is not null);Check.True(unsupported.QuoteNpc(5000) is null);
        Check.True(unsupported.NpcQuoteUnavailableReason is not null);
        return Task.CompletedTask;
    }
    private static Task AdjustedLevel()
    {
        var texts=new Dictionary<string,string>{{"etc/cargotransportstone.etc",Config},{"etc/cargotransportstone_itemlist.etc",Extra},
            {"equipment/target.equ","[equipment type]\n`[coat]`\n[rarity]\n4\n[minimum level]\n100\n"}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"equipment",new Dictionary<long,string>{{5000,"equipment/target.equ"}}},{"stackable",new Dictionary<long,string>()}};
        var catalog=LocalCargoTransportCatalog.Parse(texts,indices,new Templates());catalog.Prepare([5000]);
        Check.True(ReferenceEquals(catalog.QuoteNpc(5000),catalog.QuoteNpc(5000,0)));
        var lowered=catalog.QuoteNpc(5000,-5)!;Cost(lowered,10158124,144);Cost(lowered,3167,360);
        Cost(lowered,10312876,150);Cost(lowered,10313059,125);
        Check.True(lowered.Costs.All(cost=>cost.Template!=10306130));
        Check.True(catalog.QuoteNpc(5000,1) is null);Check.True(catalog.QuoteNpc(5000,-128) is null);
        Check.Equal(168u,catalog.QuoteNpc(5000)!.Costs.Single(cost=>cost.Template==10158124).Count);
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        const string path="etc/cargotransportstone.etc",list="etc/cargotransportstone_itemlist.etc";
        string text=pvf.ReadText(path,1024*1024),extra=pvf.ReadText(list,1024*1024);
        var epic=LocalCargoTransportCatalog.ReadNpcQuote(Equipment(101000860,"weapon"),text,pvf.Probe(path).Sha256,extra,pvf.Probe(list).Sha256)!;
        Cost(epic,10158124,126);Cost(epic,3167,336);Cost(epic,10312876,150);Cost(epic,10313059,125);Check.True(epic.Costs.All(row=>!row.EpicPiece));
        var mythic=LocalCargoTransportCatalog.ReadNpcQuote(Equipment(100050897,"coat",7),text,pvf.Probe(path).Sha256,extra,pvf.Probe(list).Sha256)!;
        Cost(mythic,10313059,125);Cost(mythic,490023249,6);
        return Task.CompletedTask;
    }
}
