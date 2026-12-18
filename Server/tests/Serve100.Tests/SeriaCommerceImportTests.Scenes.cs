using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SeriaCommerceImportTests
{
    // Independent frozen scene inventory from the matching-PVF import gaps.
    private static readonly string[] ImportedScenePaths=
    [
        "map/Town/SilverCrown/Gate_SilverCrown.map",
        "map/Town/Underfoot/Gate_Underfoot.map",
        "map/Town/Sewer/Gate_Sewer.map",
        "map/Town/Behemoth/Gate_Behemoth.map",
        "map/Town/ShelterOfNorth/Gate_ShelterOfNorth.map",
        "map/Town/Slough/Gate_Slough.map",
        "map/Town/Sainthorn/Gate_Sainthorn.map",
        "map/Town/kor_Dragon_shonan_holyland/Gate_shonan_holy01.map",
        "map/Town/BattleShip/Gate_BattleShip.map",
        "map/Town/BattleShip2/Gate_BattleShip.map",
        "map/Town/MirrorArad/Gate_West.map",
        "map/Town/Jelva/Gate_Jelva.map",
        "map/Town/MetroCenter/Gate_MetroCenter.map",
        "map/Town/CentralPark/Gate_CentralPark.map",
        "map/Town/Jelva_raid/Gate_Jelva.map",
        "map/Fiendwar_KR/Town/Gate_Fiend.map",
        "map/GContents/190307_Preyraid/Town/Gate_Prey.map",
        "map/Town/Ashy_Graveyard/(F)Gate_Ashy_Graveyard.map",
        "map/KContents2/TheEvildomWar/Town/Pharming/Gate_TheEvildomWar.map",
        "map/Town/Sainthorn_Heaven/Gate_Sainthorn_Heaven.map",
        "map/KContents2/TheOculus/Town/Gate_TheOculus.map",
        "map/KContents2/Siroco_raid_hard/Town/Siroco_raid_seria_room.map",
        "map/KContents2/Black_Purgatory/Town/Black_Purgatory_Gate.map",
        "map/Cataclysm/Town/Chantri_Raid/Gate_Chantri.map",
        "map/Cataclysm/Town/Chantri_Revelation/Gate_Chantri.map",
        "CommonMap/Town/210527_OzmaRaid/ChestTown_OzmaRaid_seria.map",
        "map/GContents/190523_teaching_Fiendwar/Town/chn_Gate_xian.map"
    ];
    private static IEnumerable<(string,Func<Task>)> SceneCases()
    {
        yield return("Seria commerce exact twenty-seven regional entry scenes admit only the frozen NPC2",RegionalScenes);
        yield return("Seria commerce regional imports preserve overrides and reject unknown conditional or changed dependencies",RegionalBoundaries);
    }
    private static TownNpcPlacements.CommercePlacement ReadScene(string path,string main=Main,string imported=Imported,string? hash=null)
        =>TownNpcPlacements.ReadSeriaCommerce(path,main,hash??RootHash,dependency=>
            dependency.Contains("(r)",StringComparison.Ordinal)?(imported,TownNpcPlacements.SeriaResourceHash):null);
    private static Task RegionalScenes()
    {
        Check.Equal(27,ImportedScenePaths.Length);
        var identities=new HashSet<string>();
        foreach(string path in ImportedScenePaths)
        {
            var result=ReadScene(path);
            Check.Equal(1,result.Npcs.Length);Check.Equal(new TownNpcPlacements.Placement(2,455,125),result.Npcs[0]);
            Check.True(identities.Add(result.ResourceHash));
            Check.Equal(result.ResourceHash,ReadScene(path.ToUpperInvariant()).ResourceHash);
        }
        return Task.CompletedTask;
    }
    private static Task RegionalBoundaries()
    {
        string path=ImportedScenePaths[0];
        var replacement=ReadScene(path,Main+"[NPC]\n7 `[left]` 100 101 0\n[/NPC]\n");
        Check.Equal(1,replacement.Npcs.Length);Check.Equal(7u,replacement.Npcs[0].Id);
        Check.True(ReadScene(path,Main+"[NPC]\n[/NPC]\n").Npcs.IsEmpty);
        foreach(string unknown in new[]{"map/Town/Unknown/Gate_Unknown.map",path+".bak","map/common/(r)gate_seria.map"})
            Check.Throws<InvalidDataException>(()=>ReadScene(unknown));
        foreach(string bad in new[]{Main.Replace("Common/Gate_Seria.map","Common/Other.map",StringComparison.Ordinal),Main+Main,
            "[condition]\n1\n"+Main+"[/condition]\n","[unknown scope]\n"+Main+"[/unknown scope]\n"})
            Check.Throws<InvalidDataException>(()=>ReadScene(path,bad));
        Check.Throws<InvalidDataException>(()=>TownNpcPlacements.ReadSeriaCommerce(path,Main,RootHash,_=>(Imported,new string('B',64))));
        Check.Throws<FileNotFoundException>(()=>TownNpcPlacements.ReadSeriaCommerce(path,Main,RootHash,_=>null));
        Check.Throws<InvalidDataException>(()=>ReadScene(path,imported:Main+Imported));
        Check.Throws<InvalidDataException>(()=>ReadScene(path,imported:Imported+new string(' ',1024*1024)));
        return Task.CompletedTask;
    }
}
