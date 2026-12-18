using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;

namespace Serve100.Tests;

internal static class CargoTransportResourceTests
{
    private static readonly string Hash=new('A',64);
    private const string SourceText="""
        [name]
        `Synthetic cargo stone`
        [stackable type]
        `[etc]` 0
        [minimum level]
        1
        [usable job]
        `[all]`
        [/usable job]
        [stack limit]
        1000
        [attach type]
        `[account]`
        [action type]
        `[cargo transport stone]` 7
        [/action type]
        [action usable place]
        `[seria room]`
        [/action usable place]
        [Rarity possible explain]
        0 0 0 1 1 0 0 1
        [/Rarity possible explain]
        [cool time]
        1000
        [cooltime group]
        27
        [total usable count]
        2
        """;
    private const string DefinitionText="""
        [stone type]
        7
        [cargo transport stone grade]
        1 10 1 81 86 4 87 90 5 96 100 7
        [/cargo transport stone grade]
        [cargo transport stone rarity weight]
        2 1 3 2 4 6 7 6
        [/cargo transport stone rarity weight]
        [cargo transport stone enable equip type]
        `[weapon]` `[coat]` `[title name]`
        [/cargo transport stone enable equip type]
        [cargo transport stone include index]
        1001 1002
        [/cargo transport stone include index]
        [cargo transport stone except index]
        1002
        [/cargo transport stone except index]
        [force cargo transport stone include index]
        1003
        [/force cargo transport stone include index]
        [cargo transport stone except etc]
        `growthType` `periodEquipment`
        [/cargo transport stone except etc]
        [cargo transport stone soul index]
        4 10158124
        [/cargo transport stone soul index]
        [cargo transport stone soul weight]
        4 3 4 4 4 5 -1 -1 -1 -1
        [/cargo transport stone soul weight]
        [cargo transport stone chronicle cost]
        250
        [cargo transport stone epic piece cost weight]
        3 4 4 4
        [ui index]
        192
        [/ui index]
        [/stone type]
        [stone type]
        4056
        [cargo transport stone grade]
        100 100 1
        [/cargo transport stone grade]
        [cargo transport stone rarity weight]
        7 1
        [/cargo transport stone rarity weight]
        [cargo transport stone enable equip type]
        `[coat]` `[wrist]` `[earring]`
        [/cargo transport stone enable equip type]
        [/stone type]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cargo transport resources preserve exact grade triples rarity weights forced lists and NPC cost separation",Definitions);
        yield return("Cargo transport source keeps native action rarity allowlist scene cooldown daily and expiry facts",Sources);
        yield return("Cargo transport metadata freezes equipment identity and refuses unknown eligibility",Equipment);
        yield return("Cargo transport preparation discovers newly owned sources without preexisting template cache and freezes reads",Preparation);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 cargo transport configuration and owned source metadata",Actual);}
    private static Task Definitions()
    {
        var definitions=LocalCargoTransportCatalog.ReadDefinitions(DefinitionText,Hash);
        var seven=definitions[7];Check.Equal(Hash,seven.ResourceHash);
        Check.Equal(new LocalCargoTransportGrade(81,86,4),seven.Grades[1]);
        Check.Equal(new LocalCargoTransportGrade(87,90,5),seven.Grades[2]);
        Check.Equal(6u,seven.RarityWeights[4]);Check.True(seven.EquipmentTypes.Contains("title name"));
        Check.True(seven.Included.Contains(1001));Check.True(seven.Excluded.Contains(1002));Check.True(seven.Forced.Contains(1003));
        Check.True(seven.ExcludeGrowth&&seven.ExcludePeriod);
        Check.Equal(new LocalCargoTransportGrade(100,100,1),definitions[4056].Grades.Single());
        foreach(string bad in new[]{DefinitionText.Replace("81 86 4","81 4",StringComparison.Ordinal),
            DefinitionText.Replace("81 86 4","87 86 4",StringComparison.Ordinal),
            DefinitionText.Replace("[ui index]","[unknown eligibility]",StringComparison.Ordinal),
            DefinitionText.Replace("`growthType`","`unhandledType`",StringComparison.Ordinal)})
        {var rejected=LocalCargoTransportCatalog.ReadDefinitions(bad,Hash);Check.True(!rejected.ContainsKey(7));Check.True(rejected.ContainsKey(4056));}
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadDefinitions(DefinitionText,"bad"));
        return Task.CompletedTask;
    }
    private static Task Sources()
    {
        var source=LocalCargoTransportCatalog.ReadSource(600001,SourceText,Hash)!;
        Check.Equal(7,source.StoneType);Check.True(source.AllowedRarities.SequenceEqual(new byte[]{0,0,0,1,1,0,0,1}));
        Check.True(!source.Village&&source.Seria);Check.Equal(1000u,source.CooldownMilliseconds);
        Check.Equal((uint?)27,source.CooldownGroup);Check.Equal(2,source.DailyLimit);Check.Equal(Hash,source.Template.ResourceHash);
        // These fields price acquisition or draw the item; they do not charge a later use.
        var bought=LocalCargoTransportCatalog.ReadSource(600006,SourceText+"\n[need material]\n490709629 200\n[/need material]\n"
            +"[daily purchase limit]\n`account` 3\n[explain alpha]\n`display only`\n"
            +"[additional effect ani]\n`Item/Effect/stone.ani`\n",Hash)!;
        Check.Equal(source.StoneType,bought.StoneType);Check.Equal(source.DailyLimit,bought.DailyLimit);
        Check.Equal(source.CooldownMilliseconds,bought.CooldownMilliseconds);
        Check.True(source.AllowedRarities.SequenceEqual(bought.AllowedRarities));
        var periodPurchase=LocalCargoTransportCatalog.ReadSource(600007,SourceText+
            "\n[purchase limit]\n`account` `accumulate` 1\n[/purchase limit]\n",Hash)!;
        Check.Equal(source.DailyLimit,periodPurchase.DailyLimit);
        var period=LocalCargoTransportCatalog.ReadSource(600002,SourceText+"\n[usable period]\n30\n",Hash)!;
        Check.Equal(30u*86400,period.Template.RelativeLifetimeSeconds);
        Check.True(LocalCargoTransportCatalog.ReadSource(600003,SourceText.Replace("[cargo transport stone]","[unrelated action]",StringComparison.Ordinal),Hash) is null);
        var village=LocalCargoTransportCatalog.ReadSource(600004,SourceText.Replace("`[seria room]`","`[village]`",StringComparison.Ordinal),Hash)!;
        Check.True(village.Village&&!village.Seria);
        foreach(string bad in new[]{SourceText.Replace("`[seria room]`","`[dungeon]`",StringComparison.Ordinal),
            SourceText.Replace("0 0 0 1 1 0 0 1","0 0 -1 1",StringComparison.Ordinal),
            SourceText+"\n[total weekly usable count]\n2\n",SourceText+"\n[use material]\n1 2\n[/use material]\n",
            SourceText+"\n[action target]\n`[all]`\n",SourceText+"\n[cool time]\n9\n"})
            Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadSource(600005,bad,Hash));
        return Task.CompletedTask;
    }
    private static Task Equipment()
    {
        const string text="[equipment type]\n`[coat]`\n[rarity]\n7\n[minimum level]\n100\n";
        var equipment=LocalCargoTransportCatalog.ReadEquipment(1001,text,Hash);
        Check.Equal("coat",equipment.EquipmentType);Check.Equal((byte)7,equipment.Rarity);Check.Equal((byte)100,equipment.MinimumLevel);
        Check.True(!equipment.Growth&&!equipment.Period&&!equipment.Disabled);Check.Equal(Hash,equipment.ResourceHash);
        Check.True(LocalCargoTransportCatalog.ReadEquipment(1001,text+"[usable period]\n10\n",Hash).Period);
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadEquipment(1001,text+"[cargo transport restriction]\n1\n",Hash));
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportCatalog.ReadEquipment(1001,text.Replace("[coat]","[unknown]",StringComparison.Ordinal),Hash));
        return Task.CompletedTask;
    }
    private sealed class Templates:ILocalItemTemplates
    {public LocalItemTemplate? Value;public LocalItemTemplate? Get(uint id)=>Value?.TemplateId==id?Value:null;}
    private static Task Preparation()
    {
        var texts=new Dictionary<string,string>{{"etc/cargotransportstone.etc",DefinitionText},{"stackable/source.stk",SourceText}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"equipment",new Dictionary<long,string>()},{"stackable",new Dictionary<long,string>{{600001,"stackable/source.stk"}}}};
        var templates=new Templates();var catalog=LocalCargoTransportCatalog.Parse(texts,indices,templates);
        Check.True(catalog.Source(600001) is null);Check.Equal(1,catalog.Prepare([600001]));
        Check.Equal(7,catalog.Source(600001)!.StoneType);Check.True(catalog.Definition(4056) is not null);
        var normalizedSource=SourceText.Replace("\r","");
        Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedSource))),catalog.Source(600001)!.Template.ResourceHash);
        texts["stackable/source.stk"]=SourceText.Replace("[cargo transport stone]","[unrelated]",StringComparison.Ordinal);
        Check.Equal(7,catalog.Source(600001)!.StoneType);Check.Equal(1,catalog.Prepare([600001]));
        templates.Value=catalog.Source(600001)!.Template with {ResourceHash=Hash};
        var changed=LocalCargoTransportCatalog.Parse(texts,indices,templates);changed.Prepare([600001]);
        Check.True(changed.Source(600001) is null);Check.True(changed.Rejections.ContainsKey(600001));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var definitions=LocalCargoTransportCatalog.ReadDefinitions(pvf.ReadText("etc/cargotransportstone.etc",1024*1024),pvf.Probe("etc/cargotransportstone.etc").Sha256);
        Check.Equal(new LocalCargoTransportGrade(81,86,4),definitions[7].Grades.Single(g=>g.Minimum==81));
        Check.Equal(new LocalCargoTransportGrade(87,90,5),definitions[7].Grades.Single(g=>g.Minimum==87));
        Check.True(definitions.ContainsKey(4020));
        Check.Equal((byte)100,definitions[4056].Grades.Single().Minimum);Check.Equal(1u,definitions[4056].RarityWeights[7]);
        const string sample="stackable/cash/chn_20140325_strong_stone/strong_stone_2683479.stk";
        // The archive retains this historical path even when stackable.lst no longer indexes its nominal ID.
        // This verifies parsing of resource metadata, not an acquisition or gameplay identity.
        var source=LocalCargoTransportCatalog.ReadSource(2683479,pvf.ReadText(sample,1024*1024),pvf.Probe(sample).Sha256)!;
        Check.Equal(4020,source.StoneType);Check.True(source.Seria&&!source.Village);
        foreach(var (id,type) in new (uint,int)[]{(490709665,4047),(490709688,4056),(490708658,4047),(490708031,4050),(490707964,4041)})
        {
            string path=pvf.ReadCommerceIndex("stackable").Entries[id];
            var owned=LocalCargoTransportCatalog.ReadSource(id,pvf.ReadText(path,1024*1024),pvf.Probe(path).Sha256)!;
            Check.Equal(type,owned.StoneType);Check.Equal(-1,owned.DailyLimit);
            Check.True(owned.Seria&&!owned.Village);
        }
        return Task.CompletedTask;
    }
}
