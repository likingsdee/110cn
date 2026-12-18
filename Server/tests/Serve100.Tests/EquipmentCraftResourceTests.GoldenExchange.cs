using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentCraftResourceTests
{
    private static void GoldenExchangeResources()
    {
        static string Cost(uint mode,string materials)=>$"[ability group]\n{mode}\n[required item]\n{materials}\n[/required item]\n"
            +"[require default gold]\n0\n[exchanged item feature]\n`ban transport stone` `set disjoint instance type`\n[/exchanged item feature]\n[/ability group]\n";
        static string Group(uint mode,string ids)=>$"[ability group]\n[index]\n{mode}\n[list]\n{ids}\n[/list]\n[/ability group]\n";
        string oldCost=Cost(3,"10313061 70 10158124 1"),goldCost=Cost(5,"490021192 73 10158124 1");
        string oldGroup=Group(3,"701 702"),goldGroup=Group(5,"400230176 400350507 400220163");
        LocalEquipmentCraftCatalog Catalog(string extensionCost,string extensionGroup)
        {
            var texts=new Dictionary<string,string>
            {
                ["etc/upgrade.etc"]=UpgradeText(),["etc/amplifyupgrade.etc"]=UpgradeText().Replace("`normal`","`amplify`")
                    +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n",
                ["etc/upgrade_separate.etc"]=ForgeText(),["etc/upgrade_remodel.etc"]=RemodelText(),
                ["etc/disjoint.etc"]=DestructionText(),["equipment/pricetable.tbl"]="[rate]\n500 300 200\n",
                ["etc/epicpieceinfo.etc"]=PiecesText(),
                ["etc/epicitemexchange.etc"]="[regular exchange]\n"+oldCost+extensionCost+"[/regular exchange]\n",
                ["etc/equipmentgrouping.etc"]=oldGroup+extensionGroup
            };
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
                {["equipment"]=new Dictionary<long,string>(),["stackable"]=new Dictionary<long,string>()});
            catalog.Prepare([]);return catalog;
        }
        var valid=Catalog(goldCost,goldGroup);var access=(ILocalEquipmentCraftCatalog)valid;
        var golden=access.FindEpicExchange(5);
        Check.True(golden is not null,"Golden confession mode5 has no frozen resource definition");
        Check.True(golden!.Equipment.SetEquals(new uint[]{400230176,400350507,400220163}));
        Check.Equal(73u,golden.Materials[490021192]);Check.Equal(1u,golden.Materials[10158124]);Check.Equal(0L,golden.Gold);
        Check.True(ReferenceEquals(access.FindEpicExchange(),access.FindEpicExchange(3)));
        foreach(uint mode in new uint[]{0,1,2,4,6,7,uint.MaxValue})Check.True(access.FindEpicExchange(mode) is null);
        foreach(uint id in new uint[]{400230176,400350507,400220163,490021192,10158124})Check.True(valid.TemplateIds.Contains(id));
        Check.True(!valid.TemplateIds.Contains(490021193u)&&!valid.TemplateIds.Contains(10088692u));
        foreach(var (cost,group) in new[]{(goldCost.Replace(" 73"," 0"),goldGroup),
            (goldCost.Replace("ban transport stone","unknown feature"),goldGroup),
            (goldCost+goldCost,goldGroup),(goldCost,goldGroup+goldGroup),(goldCost,goldGroup.Replace("400220163","400230176")),
            (goldCost,goldGroup.Replace("400220163","0")),(goldCost,goldGroup.Replace("[list]","[unknown]\n1\n[list]")),
            ("",goldGroup),(goldCost,"")})
        {
            var malformed=Catalog(cost,group);var current=(ILocalEquipmentCraftCatalog)malformed;
            Check.True(current.FindEpicExchange(5) is null,"A malformed extension must not publish mode5");
            var legacy=current.FindEpicExchange(3);Check.True(legacy is not null);
            Check.True(legacy!.Equipment.SetEquals(new uint[]{701,702}));
            Check.Equal(70u,legacy.Materials[10313061]);Check.Equal(1u,legacy.Materials[10158124]);Check.Equal(0L,legacy.Gold);
            Check.True(!malformed.TemplateIds.Contains(490021192u));
        }
    }

    private static Task ActualGoldenExchangeResources()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        LocalEquipmentCraftCatalog catalog;
        using(var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json")))
        {
            catalog=new(provider);catalog.Prepare([]);var access=(ILocalEquipmentCraftCatalog)catalog;
            var golden=access.FindEpicExchange(5);Check.True(golden is not null,"Actual golden confession group5 is missing");
            Check.Equal(25,golden!.Equipment.Count);Check.Equal(2,golden.Materials.Count);
            Check.Equal(73u,golden.Materials[490021192]);Check.Equal(1u,golden.Materials[10158124]);Check.Equal(0L,golden.Gold);
            (int Material,uint[] Ids)[] sets=[
                (2,[400170163,400220163,400270167,400300504,400350506]),
                (0,[400150172,400200172,400250178,400300505,400350507]),
                (3,[400180178,400230176,400280183,400300506,400350508]),
                (4,[400190156,400240156,400290162,400300507,400350509]),
                (1,[400160185,400210186,400260192,400300508,400350510])];
            Check.True(golden.Equipment.SetEquals(sets.SelectMany(set=>set.Ids)));
            foreach(var (material,ids) in sets)
                for(int at=0;at<ids.Length;at++)
                {
                    uint id=ids[at];var equipment=catalog.FindEquipment(id);Check.True(equipment is not null);
                    Check.Equal((short)new[]{15,18,17,19,23}[at],equipment!.TargetEquipmentSlot);
                    Check.Equal(100,equipment.MinimumLevel);Check.Equal(4,equipment.Rarity);
                    if(at<3)Check.Equal(material,equipment.ArmorMaterial!.Value);
                    Check.True(((ILocalAmalgamationCatalog)catalog).OzmaFilmOptions(id).SequenceEqual(new byte[]{1,2,3}));
                    Check.True(catalog.TemplateIds.Contains(id));
                }
            foreach(uint id in new uint[]{400150171,400170164,100110791,100050882,10316033})Check.True(!golden.Equipment.Contains(id));
            var materials=provider.ReadCommerceIndex("stackable").Entries;
            Check.Equal("`混沌灵念`",CommerceResourceTexts.Section(provider.ReadCommerceText(materials[490021192]),"name").Trim());
            Check.Equal("`史诗灵魂`",CommerceResourceTexts.Section(provider.ReadCommerceText(materials[10158124]),"name").Trim());
            Check.True(access.FindEpicExchange(3) is {} legacy&&legacy.Materials[10313061]==70);
            Check.True(access.FindEpicExchange(4) is null&&access.FindEpicExchange(7) is null);
        }
        Check.Equal(25,((ILocalEquipmentCraftCatalog)catalog).FindEpicExchange(5)!.Equipment.Count);
        return Task.CompletedTask;
    }
}
