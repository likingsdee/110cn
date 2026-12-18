using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SeriaCommerceImportTests
{
    // Synthetic grammar fixtures inject the frozen native resource identity;
    // they are not raw-PVF hash/compatibility evidence.
    private const string Main="[import script]\n`Common/Gate_Seria.map`\n";
    private const string Imported="[NPC]\n2 `[right]` 455 125 0 400001002 `[right]` 550 -55 0\n[/NPC]\n";
    private static readonly string RootHash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in SceneCases())yield return test;
        yield return("Seria commerce frozen import uses literal then resource fallback and admits only NPC2",Resolved);
        yield return("Seria commerce main NPC replaces imported set and dependency identity participates in hash",Overrides);
        yield return("Seria commerce conditional unknown cyclic changed and oversized imports stay closed",Rejected);
    }
    private static TownNpcPlacements.CommercePlacement Read(string main=Main,string imported=Imported,string? hash=null)
        =>TownNpcPlacements.ReadSeriaCommerce(TownNpcPlacements.SeriaRoomMap,main,hash??RootHash,
            path=>path.Contains("(r)",StringComparison.Ordinal)?(imported,TownNpcPlacements.SeriaResourceHash):null);
    private static Task Resolved()
    {
        var paths=new List<string>();
        var result=TownNpcPlacements.ReadSeriaCommerce(TownNpcPlacements.SeriaRoomMap,Main,RootHash,path=>
        {
            paths.Add(path);return path.Contains("(r)",StringComparison.Ordinal)?(Imported,TownNpcPlacements.SeriaResourceHash):null;
        });
        Check.Equal(2,paths.Count);Check.Equal("map/common/gate_seria.map",paths[0]);Check.Equal("map/common/(r)gate_seria.map",paths[1]);
        Check.Equal(1,result.Npcs.Length);Check.Equal(new TownNpcPlacements.Placement(2,455,125),result.Npcs[0]);
        paths.Clear();
        var literal=TownNpcPlacements.ReadSeriaCommerce(TownNpcPlacements.SeriaRoomMap,Main,RootHash,path=>
        {paths.Add(path);return (Imported,TownNpcPlacements.SeriaResourceHash);});
        Check.Equal(1,paths.Count);Check.Equal(result.Npcs[0],literal.Npcs[0]);
        // The resolved dependency path is part of the frozen scene identity.
        Check.True(result.ResourceHash!=literal.ResourceHash);
        return Task.CompletedTask;
    }
    private static Task Overrides()
    {
        var original=Read();
        var replacement=Read(Main+"[NPC]\n7 `[left]` 100 101 0\n[/NPC]\n");
        Check.Equal(1,replacement.Npcs.Length);Check.Equal(7u,replacement.Npcs[0].Id);
        Check.Equal(0,Read(Main+"[NPC]\n[/NPC]\n").Npcs.Length);
        Check.True(original.ResourceHash!=Read(hash:new('B',64)).ResourceHash);
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        Check.Throws<InvalidDataException>(()=>TownNpcPlacements.ReadSeriaCommerce("map/other.map",Main,RootHash,_=>(Imported,TownNpcPlacements.SeriaResourceHash)));
        Check.Throws<InvalidDataException>(()=>TownNpcPlacements.ReadSeriaCommerce(TownNpcPlacements.SeriaRoomMap,Main,RootHash,_=>(Imported,new string('B',64))));
        Check.Throws<FileNotFoundException>(()=>TownNpcPlacements.ReadSeriaCommerce(TownNpcPlacements.SeriaRoomMap,Main,RootHash,_=>null));
        foreach(string main in new[]{"[condition]\n1\n"+Main+"[/condition]\n","[unknown scope]\n"+Main+"[/unknown scope]\n",Main+Main,"[condition]\n1\n"+Main})
            Check.Throws<InvalidDataException>(()=>Read(main));
        foreach(string imported in new[]{Main+Imported,"[condition]\n1\n"+Imported+"[/condition]\n","[unknown scope]\n"+Imported+"[/unknown scope]\n",Imported.Replace("455 125","456 125",StringComparison.Ordinal),Imported+new string(' ',1024*1024)})
            Check.Throws<InvalidDataException>(()=>Read(imported:imported));
        return Task.CompletedTask;
    }
}
