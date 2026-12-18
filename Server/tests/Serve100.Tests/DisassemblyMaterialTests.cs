using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class DisassemblyMaterialTests
{
    internal const string Definition="[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n[stackable type]\n`[material]` 1\n[item group name]\n`element stuff`\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Disassembly element crystals accept pinned material subtype and reject mismatched permissions",Shapes);}
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Disassembly actual PVF sealed bracelet and katana prepare every reward template",ActualResources);}
    private static Task Shapes()
    {
        foreach(uint id in new uint[]{3166,3167})
        {
            var template=LocalPvfItemTemplates.Parse(id,false,Definition,new string('A',64));
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);
            Check.Equal((ushort)176,template.LastBagSlot);Check.True(!LocalSharedMaterialRules.TrySlot(id,out _));
            foreach(string invalid in new[]{Definition.Replace("[material]` 1","[material]` 0"),
                Definition.Replace("[material]` 1","[waste]` 1"),Definition.Replace("[free]","[account]"),
                Definition.Replace("[all]","[swordman]"),Definition.Replace("element stuff","cube stuff"),
                Definition.Replace("[minimum level]\n1","[minimum level]\n2"),Definition+"[expiry]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new string('A',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,true,Definition,new string('A',64)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(9999,false,Definition,new string('A',64)));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var templates=new LocalPvfItemTemplates(provider);
        templates.Prepare([3166U,3167U]);Check.True(templates.Get(3166) is not null && templates.Get(3167) is not null);
        foreach(uint id in new uint[]{100310582,101010374})
        {
            catalog.PreheatItem(id);templates.Prepare(catalog.TemplateIds);
            var rewards=catalog.DisassemblyRewards(id,new Random(1));
            Check.True(rewards.ContainsKey(3166));Check.True(rewards.ContainsKey(3037));Check.True(rewards.ContainsKey(10099773));
            Check.True(rewards.All(r=>r.Value>0 && templates.Get(r.Key)?.Kind==LocalItemKind.Stackable));
        }
        // Cloud C26 rejection traced through C19 cargo moves to this exact weapon.
        catalog.PreheatItem(104010639);templates.Prepare(catalog.TemplateIds);
        var weaponRewards=catalog.DisassemblyRewards(104010639,new Random(1));
        Check.True(weaponRewards.Count>0&&weaponRewards.All(r=>r.Value>0&&templates.Get(r.Key)?.Kind==LocalItemKind.Stackable));
        catalog.PreheatItem(400310334);templates.Prepare(catalog.TemplateIds);
        Check.Equal(new KeyValuePair<uint,uint>(10313057,60),catalog.NpcDisassemblyRewards(400310334).Single());
        Check.True(templates.Get(10313057) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121});
        Check.Throws<InvalidDataException>(()=>catalog.DisassemblyRewards(400310334));
        return Task.CompletedTask;
    }
}
