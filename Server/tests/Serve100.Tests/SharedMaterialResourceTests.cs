using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class SharedMaterialResourceTests
{
    private const string SyntheticHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly (uint Id,int Subtype,string Path,string Hash)[] Pinned=
    [
        (3033,4,"stackable/material/cubepiece_black.stk","C1F8C1E11E1C59E2A049AC1A7100EE87D24124C903C30422CAF23C786576C52D"),
        (3034,4,"stackable/material/cubepiece_white.stk","62D26B06010AA6206B92980873B4B44DF646AAC5FD1F81DF05424EE9136E4698"),
        (3035,4,"stackable/material/cubepiece_red.stk","AF00047C5D0B7F644824DC6A739DECF87E346407DEF5D863F707FBF1EE80A687"),
        (3036,4,"stackable/material/cubepiece_blue.stk","0E6AEB842F027D328AC6A57BBD32DE258C139506F343E111019EAB6777A6893D"),
        (3037,2,"stackable/material/cubepiece_clear.stk","5A55D9FA7BA1D8C8AB6A6B3104FE1FE52E5351E4F761D971FCD5154520CE0675"),
        (3262,8,"stackable/material/cubepiece_gold.stk","D2AB1E24935D12F8FE9D955BD216290A2B2CF3A1ECFF1E62883A50127A93079E"),
        (10100115,0,"stackable/10100001/10100115.stk","7AEE21506DC26FFA53E25E8EE5120EC7085182D86A760D47634153AEEF61CA45"),
        (10100116,0,"stackable/10100001/10100116.stk","557B944EC8C0895C1F8B26FD25B5E1F1237C71BDD28ACEB7827C62E2152CE1AB"),
        (10099773,0,"stackable/10099001/10099773.stk","8CBAD372252BB26722BDE0D48740B7027FF76447BCE71F86AA5DD68D19C19FC4"),
        (10099774,0,"stackable/10099001/10099774.stk","ACCC8DB19C4E9341254EA282535041484F80C931B9FD5B5E52D998971DC7CC69"),
        (10099775,0,"stackable/10099001/10099775.stk","88409CD8FBDF766B541FD02BCDFDD5AC9E5742CA721C7BA3C058B152592D8661"),
        (10158124,0,"stackable/10158001/10158124.stk","E04679A923056F7FAEBBEB247E956975F90BF7C81CF3B0B1F0965908540B19B6")
    ];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared material exact twelve PVF core shapes retain historical ordinary material ranges",OrdinaryCores);
        yield return("Shared material PVF permissions classifiers subtypes and unknown special IDs fail closed",InvalidShapes);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual readonly twelve shared material PVF templates prepare with independently pinned hashes",ActualResources);
    }
    private static string Text(int subtype)=>"[stackable type]\n`[material]` "+subtype+
        "\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n"+
        (subtype==0?"`[account]`\n":"`[free]`\n[item group name]\n`cube stuff`\n");
    private static void Core(LocalItemTemplate template,uint id,string hash)
    {
        Check.Equal(id,template.TemplateId);Check.Equal(LocalItemKind.Stackable,template.Kind);
        Check.Equal((ushort)121,template.FirstBagSlot);Check.Equal((ushort)176,template.LastBagSlot);
        Check.Equal(ushort.MaxValue,template.WornSlot);Check.Equal((ushort)0,template.MaximumDurability);
        Check.Equal((byte)1,template.MinimumLevel);Check.Equal(ushort.MaxValue,template.UsableJobs);
        Check.Equal(uint.MaxValue,template.StackLimit);Check.Equal(hash,template.ResourceHash);Check.True(!template.WornSlotIsNative);
    }
    private static Task OrdinaryCores()
    {
        foreach(var row in Pinned)Core(LocalPvfItemTemplates.Parse(row.Id,false,Text(row.Subtype),SyntheticHash),row.Id,SyntheticHash);
        // The precise exception does not alter an unrelated ordinary material
        // or the existing waste/potion permission rules.
        // 90001 belongs to the guardian-gem owner, not an ordinary material.
        var ordinary=LocalPvfItemTemplates.Parse(990000001,false,Text(0).Replace("`[account]`","`[free]`",StringComparison.Ordinal)+"[stack limit]\n99\n",SyntheticHash);
        Check.Equal(99U,ordinary.StackLimit);Check.Equal((ushort)121,ordinary.FirstBagSlot);
        var potion=LocalPvfItemTemplates.Parse(1107,false,
            "[stackable type]\n`[waste]` 4\n[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n[item group name]\n`potion`\n[hp recovery]\n`+` 180 1000 `myself`\n",SyntheticHash);
        Check.Equal((ushort)65,potion.FirstBagSlot);Check.Equal((ushort)120,potion.LastBagSlot);
        return Task.CompletedTask;
    }
    private static Task InvalidShapes()
    {
        foreach(var row in Pinned)
        {
            string text=Text(row.Subtype);
            foreach(string invalid in new[]{text.Replace("`[material]` "+row.Subtype,"`[waste]` "+row.Subtype,StringComparison.Ordinal),
                text.Replace("`[material]` "+row.Subtype,"`[material]` "+(row.Subtype==0?2:0),StringComparison.Ordinal),
                text.Replace("[minimum level]\n1\n","[minimum level]\n2\n",StringComparison.Ordinal),
                text.Replace("[minimum level]\n1\n","",StringComparison.Ordinal),
                text.Replace("`[all]`","`[swordman]`",StringComparison.Ordinal),
                text.Replace(row.Subtype==0?"`[account]`":"`[free]`",row.Subtype==0?"`[free]`":"`[account]`",StringComparison.Ordinal)})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(row.Id,false,invalid,SyntheticHash));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(row.Id,true,text+"[equipment type]\n`[weapon]`\n",SyntheticHash));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(row.Id,false,text+"[expiry]\n1\n",SyntheticHash));
            if(row.Subtype!=0)
            {
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(row.Id,false,text.Replace("`cube stuff`","`ordinary material`",StringComparison.Ordinal),SyntheticHash));
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(row.Id,false,text.Replace("[item group name]\n`cube stuff`\n","",StringComparison.Ordinal),SyntheticHash));
            }
        }
        foreach(var row in new (uint Id,int Subtype)[]{(3038,4),(3263,8),(90002,2)})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(row.Id,false,Text(row.Subtype),SyntheticHash));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        Check.Equal(12,templates.Prepare(Pinned.Select(row=>row.Id)));
        Check.True(templates.PreparedTemplateIds.Order().SequenceEqual(Pinned.Select(row=>row.Id).Order()));
        foreach(var row in Pinned)
        {
            var probe=provider.Probe(row.Path);Check.Equal(row.Hash,probe.Sha256);
            Core(templates.Get(row.Id)??throw new InvalidDataException("Pinned shared material was not prepared"),row.Id,row.Hash);
        }
        Check.Equal(12,templates.Prepare(Pinned.Select(row=>row.Id)));Check.True(templates.Get(3038) is null);
        return Task.CompletedTask;
    }
}
