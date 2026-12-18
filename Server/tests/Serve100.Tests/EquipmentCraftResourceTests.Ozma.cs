using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentCraftResourceTests
{
    private static Task ActualOzmaFilms()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        LocalEquipmentCraftCatalog catalog;
        using(var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json")))
        {catalog=new(provider);catalog.Prepare([]);}
        // The reviewed25 logical parts have five textures for each armor part:
        // 17 registrations per set, five sets. These are actual PVF IDs.
        uint[] firstSet=[400150171,400160181,400170163,400180176,400190153,400200171,400210182,400220163,
            400230174,400240153,400250177,400260188,400270167,400280181,400290159,400300504,400350506];
        var sources=Enumerable.Range(0,5).SelectMany(offset=>firstSet.Select(id=>id+(uint)offset)).ToArray();
        Check.Equal(85,sources.Distinct().Count());
        var options=(ILocalAmalgamationCatalog)catalog;
        foreach(uint id in sources)
        {
            Check.True(options.OzmaFilmOptions(id).SequenceEqual(new byte[]{1,2,3}),"Actual Ozma variant bytes missing: "+id);
            Check.True(catalog.TemplateIds.Contains(id),"A registered Ozma donor must remain available for separation: "+id);
        }
        foreach(uint id in new uint[]{0,uint.MaxValue,10316033,100110791,100322827,400150170})
            Check.True(options.OzmaFilmOptions(id).IsEmpty,"An unrelated item cannot acquire Ozma film options: "+id);
        return Task.CompletedTask;
    }

    private static void OzmaFilmResources()
    {
        const uint direct=400150172,imported=400170164,ordinary=200,target=201;
        var original=OzmaTexts();
        LocalEquipmentCraftCatalog Catalog(Dictionary<string,string> texts)
        {
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {
                ["equipment"]=new Dictionary<long,string>{{direct,"equipment/film.equ"},{imported,"equipment/texture.equ"},
                    {ordinary,"equipment/ordinary.equ"},{target,"equipment/target.equ"},{202,"equipment/ordinary-texture.equ"}},
                ["stackable"]=new Dictionary<long,string>()
            });
            catalog.Prepare([]);return catalog;
        }
        var valid=Catalog(new(original));var options=(ILocalAmalgamationCatalog)valid;
        Check.True(options.OzmaFilmOptions(direct).SequenceEqual(new byte[]{1,2,3}));
        Check.True(options.OzmaFilmOptions(imported).SequenceEqual(new byte[]{1,2,3}));
        Check.True(options.OzmaFilmOptions(ordinary).IsEmpty&&options.OzmaFilmOptions(target).IsEmpty);
        // Publication is frozen: changes to the synthetic source after prepare
        // cannot change a gameplay read or trigger a second resource read.
        var frozenTexts=new Dictionary<string,string>(original);var frozen=Catalog(frozenTexts);frozenTexts.Clear();
        Check.True(((ILocalAmalgamationCatalog)frozen).OzmaFilmOptions(imported).SequenceEqual(new byte[]{1,2,3}));
        foreach(string optional in new[]{
            "[parameter]\n[custom grade]\n`A`\n[/parameter]\n",
            "[parameter]\n[stat by condition]\n`add increase damage` `%` 3\n[/parameter]\n",
            original["etc/customability/randomoptions/fear/a.etc"].Replace("`D`","`A`")})
        {
            var changed=new Dictionary<string,string>(original){["etc/customability/randomoptions/fear/a.etc"]=optional};
            Check.True(((ILocalAmalgamationCatalog)Catalog(changed)).OzmaFilmOptions(imported).SequenceEqual(new byte[]{1,2,3}));
        }
        var defects=new (string Path,string Text)[]
        {
            ("equipment/texture.equ",original["equipment/texture.equ"].Replace("400150172 `film.equ`","400150172 `target.equ`")),
            ("equipment/texture.equ",original["equipment/texture.equ"].Replace("400150172 `film.equ`","400170164 `texture.equ`")),
            ("equipment/texture.equ",original["equipment/texture.equ"].Replace("`film.equ`","`../film.equ`")),
            ("equipment/texture.equ",original["equipment/texture.equ"]+"[fix custom ability]\n0 11\n"),
            ("equipment/film.equ",original["equipment/film.equ"].Replace("count]\n1","count]\n2")),
            ("equipment/film.equ",original["equipment/film.equ"].Replace("0 11","1 11")),
            ("equipment/film.equ",original["equipment/film.equ"]+"[fix custom ability]\n0 11\n"),
            ("equipment/film.equ",original["equipment/film.equ"].Replace("random enchant","mythology enchant")),
            ("etc/customability/randomoptions/fear.lst","0 `fear/a.etc` 1 `fear/b.etc`"),
            ("etc/customability/randomoptions/fear.lst","256 `fear/a.etc`"),
            ("etc/customability/randomoptions/fear.lst","1 `fear/a.etc` 1 `fear/b.etc`"),
            ("etc/customability/randomoptions/fear.lst","1 `../a.etc`"),
            ("etc/customability/randomoptions/fear.lst","1 `fear/a.etc`"),
            ("etc/customability/randomoptions/fear.lst","1 `fear/a.etc` 2 `fear/b.etc`"),
            ("etc/customability/randomoptions/fear.lst","1 `fear/a.etc` 2 `fear/b.etc` 3 `fear/c.etc` 4 `fear/c.etc`"),
            ("etc/customability/randomoptions/fear/a.etc","[parameter]\n[custom grade]\n`D`\n"),
            ("etc/customability/randomoptions/fear/a.etc",""),
            ("etc/customability/randomoptions/fear/a.etc","[parameter]\n[/parameter]\n"),
            ("etc/customability/randomoptions/fear/a.etc",original["etc/customability/randomoptions/fear/a.etc"]+"[parameter]\n[/parameter]\n"),
            ("etc/customability/randomoptions.lst","11 `RandomOptions/missing.lst`")
        };
        foreach(var (path,text) in defects)
        {
            var changed=new Dictionary<string,string>(original){[path]=text};var catalog=Catalog(changed);
            Check.True(((ILocalAmalgamationCatalog)catalog).OzmaFilmOptions(imported).IsEmpty,path);
            Check.Equal((byte)2,catalog.QuoteAmalgamation(ordinary,target).Group);
            Check.Throws<InvalidDataException>(()=>catalog.QuoteAmalgamation(ordinary,direct));
            Check.Throws<InvalidDataException>(()=>catalog.QuoteAmalgamation(202,imported));
            if(path=="equipment/texture.equ")
                Check.True(((ILocalAmalgamationCatalog)catalog).OzmaFilmOptions(direct).SequenceEqual(new byte[]{1,2,3}));
        }
    }

    private static Dictionary<string,string> OzmaTexts()
    {
        const string equipment="[equipment type]\n`[shoulder]` 17\n[sub type]\n0\n[minimum level]\n100\n[grade]\n106\n[rarity]\n4\n";
        const string leaf="[parameter]\n[custom grade]\n`D`\n[parameter basic explain]\n`Synthetic effect`\n[parameter detail explain]\n`Synthetic effect detail`\n[/parameter]\n";
        return new()
        {
            ["etc/upgrade.etc"]=UpgradeText(),["etc/amplifyupgrade.etc"]=UpgradeText().Replace("`normal`","`amplify`")
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n",
            ["etc/upgrade_separate.etc"]=ForgeText(),["etc/upgrade_remodel.etc"]=RemodelText(),
            ["etc/disjoint.etc"]=DestructionText(),["equipment/pricetable.tbl"]="[rate]\n500 300 200\n",
            ["etc/epicpieceinfo.etc"]=PiecesText(),
            ["etc/equipmentupgradesystem.etc"]="[amalgamation item list]\n400150172 4 400170164 4 200 2 202 2\n[/amalgamation item list]\n"
                +string.Concat(new[]{2,4}.Select(group=>$"[amalgamation group]\n[index]\n{group}\n[need item]\n10312876 50 10309021 10\n[/need item]\n"
                    +"[designate item rarity]\n4 6\n[/designate item rarity]\n[designate item level]\n1 100\n[/designate item level]\n[ban transport]\n[/amalgamation group]\n")),
            ["etc/customability/amalgamationenchant.lst"]="1 `first.lst` 2 `second.lst`",
            ["etc/customability/first.lst"]="1 `first.etc`",["etc/customability/second.lst"]="1 `second.etc`",
            ["etc/customability/amalgamationenchant/first.etc"]="[rate]\n1\n",["etc/customability/amalgamationenchant/second.etc"]="[rate]\n1\n",
            ["equipment/film.equ"]=equipment+"[custom ability type]\n`random enchant`\n[custom ability count]\n1\n[fix custom ability]\n0 11\n",
            ["equipment/texture.equ"]=equipment.Replace("type]\n0","type]\n2")+"[import ability script]\n400150172 `film.equ`\n",
            ["equipment/ordinary.equ"]=equipment,["equipment/target.equ"]=equipment,
            ["equipment/ordinary-texture.equ"]=equipment.Replace("type]\n0","type]\n2"),
            ["etc/customability/randomoptions.lst"]="11 `RandomOptions/fear.lst`",
            ["etc/customability/randomoptions/fear.lst"]="3 `fear/c.etc` 1 `fear/a.etc` 2 `fear/b.etc`",
            ["etc/customability/randomoptions/fear/a.etc"]=leaf,["etc/customability/randomoptions/fear/b.etc"]=leaf,
            ["etc/customability/randomoptions/fear/c.etc"]=leaf
        };
    }
}
