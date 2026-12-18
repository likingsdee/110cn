using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalRandomTitleEnchantResourceTests
{
    private static readonly string Hash=new('A',64);
    internal const string Bead="[name]\n`Synthetic title bead`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[auto enchant]` 0\n[string data]\n`[title name]`\n[/string data]\n[random title enchant]\n10012\n[target item id]\n8001 8002\n[/target item id]\n[bead limited usable item]\n8002 8003\n[/bead limited usable item]\n";
    internal const string Table="[index]\n10011 1 1 0 `[swordman]` 1 1\n[/index]\n[index]\n10012 9 1 2 `[at swordman]` 5 1 3 2 1 `[at swordman]` 9 2 `[swordman]` 7 1\n[/index]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Random title enchant relative weights preserve PVF row order and reject invalid definitions",Weights);
        yield return ("Random title enchant zero-weight options keep identities and are never selected",ZeroWeights);
        yield return ("Random title enchant auto bead resolves table on demand with exact target lists",OnDemand);
        yield return ("Random title enchant resources reject unsupported bead rules and malformed selected tables",Reject);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Random title enchant actual10012 resolves 174 options and prepares all four exact title targets",ActualResources);
        yield return ("Random title enchant actual10004 retains disabled options and prepares all four exact title targets",ActualZeroWeightResources);
    }
    internal static LocalEquipmentCraftCatalog Catalog(string? bead=null,string? table=null)=>LocalEquipmentCraftCatalog.Parse(
        new Dictionary<string,string>{{"stackable/7001.stk",bead??Bead},{"etc/randomtitleenchant.etc",table??Table}},
        new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",new Dictionary<long,string>{{7001,"stackable/7001.stk"}}}});
    private static Task Weights()
    {
        var first=new LocalRandomTitleEnchantOption(9,2,[new("[at swordman]",5,1)]);
        var second=new LocalRandomTitleEnchantOption(3,1,[new("[at swordman]",9,2),new("[swordman]",7,1)]);
        var definition=new LocalRandomTitleEnchantDefinition(10012,Hash,[first,second]);
        Check.Equal(3,definition.TotalWeight);
        Check.Equal(first,definition.Select(0));Check.Equal(first,definition.Select(1));Check.Equal(second,definition.Select(2));
        Check.Throws<InvalidDataException>(()=>definition.Select(-1));Check.Throws<InvalidDataException>(()=>definition.Select(3));
        foreach(var invalid in new[]{definition with {TableId=0},definition with {TableHash="invalid"},definition with {Options=[]},
            definition with {Options=[first with {Id=0}]},definition with {Options=[first,first]},
            definition with {Options=[first with {Weight=0}]},definition with {Options=[first with {Weight=-1}]},
            definition with {Options=[first with {Weight=int.MaxValue},second]},
            definition with {Options=[first with {Effects=[]}]},
            definition with {Options=[first with {Effects=[new("[all]",5,1)]}]},
            definition with {Options=[first with {Effects=[new("[at swordman]",0,1)]}]},
            definition with {Options=[first with {Effects=[new("[at swordman]",5,0)]}]}})
            Check.Throws<InvalidDataException>(()=>invalid.Select(0));
        return Task.CompletedTask;
    }
    private static Task ZeroWeights()
    {
        var first=new LocalRandomTitleEnchantOption(9,2,[new("[mage]",5,1)]);
        var second=new LocalRandomTitleEnchantOption(3,1,[new("[mage]",9,2)]);
        var disabled=new LocalRandomTitleEnchantOption(1,0,[new("[mage]",7,1)]);
        var definition=new LocalRandomTitleEnchantDefinition(10004,Hash,
            [disabled,first,disabled with {Id=2},second,disabled with {Id=4}]);
        Check.Equal(3,definition.TotalWeight);Check.Equal(5,definition.Options.Length);
        Check.Equal(first,definition.Select(0));Check.Equal(first,definition.Select(1));Check.Equal(second,definition.Select(2));
        foreach(var invalid in new[]{definition with {Options=[disabled]},definition with {Options=[disabled,disabled with {Id=2}]},
            definition with {Options=[first,disabled with {Weight=-1}]},definition with {Options=[first,disabled with {Id=9}]},
            definition with {Options=[first,disabled with {Effects=[]}]},
            definition with {Options=[first,disabled with {Effects=[new("[mage]",0,1)]}]}})
            Check.Throws<InvalidDataException>(()=>invalid.Select(0));
        return Task.CompletedTask;
    }
    private static Task OnDemand()
    {
        var definition=Catalog().FindEnchant(7001)??throw new InvalidDataException("Random title bead missing on demand");
        Check.Equal(0U,definition.CardTemplateId);Check.True(definition.UpgradeLevels.SequenceEqual(new byte[]{0}));
        Check.True(definition.EquipmentTypes.SequenceEqual(new[]{"[title name]"}));
        Check.True(definition.TargetTemplateIds.SequenceEqual(new uint[]{8001,8002}));
        Check.True(definition.LimitedTemplateIds.SequenceEqual(new uint[]{8002,8003}));
        var table=definition.RandomTitle??throw new InvalidDataException("Random title table missing");
        Check.Equal((ushort)10012,table.TableId);Check.Equal(3,table.TotalWeight);
        Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Table))),table.TableHash);
        Check.Equal(table.TableHash,definition.CardResourceHash);Check.Equal((ushort)9,table.Select(0).Id);Check.Equal((ushort)3,table.Select(2).Id);
        return Task.CompletedTask;
    }
    private static Task Reject()
    {
        foreach(string bead in new[]{Bead.Replace("`[auto enchant]` 0","`[auto enchant]` 1"),Bead.Replace("10012\n","0\n"),
            Bead.Replace("10012\n","10012 10013\n"),Bead.Replace("`[title name]`","`[shoes]`"),
            Bead+"[monster card id]\n7002\n",Bead+"[action type]\n`[add fatigue]` 10\n",
            Bead.Replace("`[all]`","`[swordman]`"),Bead+"[maximum level]\n100\n",Bead.Replace("8001 8002","8001 8001")})
            Check.True(Catalog(bead).FindEnchant(7001) is null);
        foreach(string table in new[]{Table.Replace("10012 9","10013 9"),Table+Table,Table.Replace("9 1 2","0 1 2"),
            Table.Replace("3 2 1","9 2 1"),Table.Replace("9 1 2","9 1 -2"),Table.Replace("9 1 2","9 3 2"),
            Table.Replace("`[at swordman]` 5 1","`[at swordman]` 0 1"),Table.Replace("7 1\n[/index]","7\n[/index]"),
            Table.Replace("3 2 1","3 2 2147483647"),Table+"junk",Table.Replace("[/index]\n","")})
            Check.True(Catalog(table:table).FindEnchant(7001) is null);
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([490708488U]);
        var bead=catalog.FindEnchant(490708488)??throw new InvalidDataException("Actual title bead missing");
        var table=bead.RandomTitle??throw new InvalidDataException("Actual10012 table missing");
        Check.Equal((ushort)10012,table.TableId);Check.Equal(174,table.Options.Length);Check.Equal(13050,table.TotalWeight);
        Check.Equal("F0143E61FCA2752D9C3D997C3951D6B3CDC4D5AE40CB31D431C3B2B31CEF3EB4",table.TableHash);
        Check.Equal((ushort)1,table.Select(0).Id);Check.Equal((ushort)174,table.Select(13049).Id);
        Check.Equal(new LocalRandomTitleEnchantEffect("[at swordman]",293,2),table.Options[^1].Effects.Single());
        foreach(uint target in new uint[]{400330357,400330358,400330359,400330360})
            Check.True(catalog.FindEquipment(target) is {EquipmentType:"[title name]",TargetEquipmentSlot:13},"Exact title target was not prepared: "+target);
        return Task.CompletedTask;
    }
    private static Task ActualZeroWeightResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([490708494U]);
        var bead=catalog.FindEnchant(490708494)??throw new InvalidDataException("Actual zero-weight title bead missing");
        Check.Equal("AF99AB60E4DD63DE8A0D32E6CE190EEE7F50A748AA6E199192976A7D035509A1",bead.ResourceHash);
        var table=bead.RandomTitle??throw new InvalidDataException("Actual10004 table missing");
        Check.Equal((ushort)10004,table.TableId);Check.Equal(218,table.Options.Length);Check.Equal(36,table.Options.Count(option=>option.Weight==0));
        Check.Equal(13650,table.TotalWeight);Check.Equal("F0143E61FCA2752D9C3D997C3951D6B3CDC4D5AE40CB31D431C3B2B31CEF3EB4",table.TableHash);
        int start=0;
        foreach(var option in table.Options)
        {
            if(option.Weight==0)continue;
            Check.Equal(option.Id,table.Select(start).Id);start+=option.Weight;
            Check.Equal(option.Id,table.Select(start-1).Id);
        }
        Check.Equal(table.TotalWeight,start);Check.Equal((ushort)218,table.Select(start-1).Id);
        foreach(uint target in new uint[]{400330357,400330358,400330359,400330360})
            Check.True(catalog.FindEquipment(target) is {EquipmentType:"[title name]",TargetEquipmentSlot:13},"Exact title target was not prepared: "+target);
        return Task.CompletedTask;
    }
}
