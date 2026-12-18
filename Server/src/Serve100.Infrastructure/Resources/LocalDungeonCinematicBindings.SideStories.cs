namespace Serve100.Infrastructure.Resources;

using Serve100.Game;

internal sealed partial class LocalDungeonCinematicBindings
{
    private sealed record SideStoryScene(uint Map,uint Movie,string MapHash,string ActionHash,string MovieHash);

    private static readonly SideStoryScene LucilleScene=new(100002002,13461,
        "D3AE7AD968720C0B7715444007F61C139596214E82DC6955952134445C09D06A",
        "1BCCC1555AEFDB1B9A38224E47BF51339E6BF9674AC0509A9316A90931E53F82",
        "476C65FF3178431177CA571B5A6AE136A8ED4CAEE1D719546D1F3212DDE002C0");
    private static readonly SideStoryScene TraitorPlainsEntry=new(400004003,15004,
        "F048D98E1E721BD6FF8722A2CAB22CA8AEB303EF32AB47DCC9899DF1E369337C",
        "9A666FA4505ABED7A60F050511275506FFC8CBAB5F6763A02E8523EB17DB14D6",
        "5C3CDE763CFCC791F3933E4277D780B4131BED8373A22DCF14ABA5A32A6CAA58");
    private static readonly SideStoryScene TraitorPlainsEnding=new(400004004,15005,
        "8A32A1AA2527E874B8BB2726E7356AFEAD1DBE0C1FFDC693244F34CBC0660008",
        "C99572DF78C18B789BBFAA269D99D6F00F91B41FC8F40E6BFD9B1B596AA3EAF5",
        "18FC991640AF7559C9C2F138F3B37C44A5A4E5CF061F759B8548BF5C674A795F");
    private static readonly SideStoryScene ImperialPrisonEntry=new(400004006,15007,
        "5786AF5D5CCACE9E8CBBE99F8D6862DD8C748C169F797A8A3C0B9D1AD89C661B",
        "1FD48B8E1C9364C20FDF28BED624F5342B2A9D8689C9F5568799A2CB3F7D957B",
        "FF687B8F16CD936924F604DCDC890B397C62CD4D8CEA4E9D9AEFB0D7ABC72044");
    private static readonly SideStoryScene ImperialPrisonEnding=new(400004007,15008,
        "1D0D69E05FA1607BF727D0EB07EE47BD7C9771F06135F0E03C8FE7655226FF05",
        "B83A6FCAE1E4716A0C1B57D68D03EA38E72DCE25EB90192C35215191B3ABFC88",
        "A74DA262F255756F975B946BAEA77E80D6546A14E1479385EAE840D320921C10");

    private LocalDungeonRoom? BindClient110SideStory(LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        if(!resources.BudgetPolicy.IsClient110||room.X!=definition.BossX||room.Y!=definition.BossY)
            return null;
        var route=LocalDungeonSideStory.Routes.FirstOrDefault(route=>LocalDungeonSideStory.Matches(route,definition));
        if(route is null)return null;
        if(route.Quest==12372)
        {
            if(room.Monsters is not [{Code:109012305,Type:0},{Code:109012179,Type:3,BlocksRoom:true,Dummy:false}]
                ||!MatchesSideStoryScene(LucilleScene,room))
                return null;
            var hash=SideStoryHash(definition,LucilleScene);
            return room with {CinematicDestroys=[new(0,LucilleScene.Movie,null,hash)]};
        }
        var (entry,ending)=route.Quest==12431?(TraitorPlainsEntry,TraitorPlainsEnding):(ImperialPrisonEntry,ImperialPrisonEnding);
        if(room.CinematicLayer is not {} layer||layer.Monsters.Length<=2
            ||layer.Monsters[2] is not {Code:75099,Type:3,Dummy:true}
            ||room.Monsters.Any(monster=>monster.BlocksRoom)
            ||!MatchesSideStoryScene(entry,room)||!MatchesSideStoryScene(ending,layer))
            return null;
        var proof=SideStoryHash(definition,entry,ending);
        return room with
        {
            CinematicEntry=new(layer.MapId,entry.Movie,proof),
            CinematicLayer=layer with
            {
                Monsters=layer.Monsters.SetItem(2,layer.Monsters[2] with {BlocksRoom=true}),
                CinematicDestroys=[new(2,ending.Movie,null,proof)]
            }
        };
    }

    private bool MatchesSideStoryScene(SideStoryScene scene,LocalDungeonRoom room)
    {
        if(scene.Map!=room.MapId||!_index.Entries.TryGetValue(scene.Map,out var mapPath)
            ||!_movies.Entries.TryGetValue(scene.Movie,out var moviePath))
            return false;
        try
        {
            string map=resources.ReadDungeonMapText(mapPath,Budget);
            if(Hash(map)!=scene.MapHash)return false;
            var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
            if(reference.Count!=1)return false;
            string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+reference[0].Groups[1].Value.Replace('\\','/');
            return Hash(resources.ReadText(actionPath,Budget))==scene.ActionHash
                &&Hash(resources.ReadText(moviePath,Budget))==scene.MovieHash;
        }
        catch(FileNotFoundException){return false;}
    }

    private static string SideStoryHash(LocalDungeonDefinition definition,params SideStoryScene[] scenes)
        =>Hash(definition.ResourceHash+"\n"+string.Join('\n',scenes.SelectMany(scene=>new[]{scene.MapHash,scene.ActionHash,scene.MovieHash})));
}
