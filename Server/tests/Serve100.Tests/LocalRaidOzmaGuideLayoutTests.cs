using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalRaidOzmaGuideLayoutTests
{
    internal const string Text="""
        [maze info]
        [size]
        4 1
        [greed]
        `PPPP`
        [map specification]
        `map` 0 0 400004355 `map` 1 0 400004356 `map` 2 0 400004357 `map` 2 0 400004360 `boss` 3 0 400004363
        [/map specification]
        [start map]
        0 0
        [/start map]
        [boss map]
        3 0
        [/boss map]
        """;
    internal static string Map(uint id)=>id switch
    {
        400004360=>"[monster]\n109012560 0 135 100 200 0 1 1 `[fixed]` `[dummy]` `[boss]`\n[/monster]\n",
        400004363=>"[monster]\n109012554 0 135 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n",
        _=>"[monster]\n[/monster]\n"
    };
    private static StageProgram Program()
    {
        var program=LocalRaidSharedPartyTests.OzmaGuideProgram();var first=program.Stages[0];var at=first.Source;
        return program with {Stages=program.Stages.SetItem(0,first with {Dungeons=[first.Dungeons[0] with {Id=new(400001553)}],
            Rules=[new(0,new StageBossKilledEvent(109012560,at),[],[],at)]})};
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ozma Guide declared boss map chooses only the real candidate and binds the original input",()=>
        {
            var program=Program();var text=Text.ReplaceLineEndings("\n");
            var selection=LocalRaidOzmaGuideMapSelection.Prepare(program,400001553,text,Map);
            Check.True(selection is not null,"Guide candidate has no source-bound selection");
            Check.Equal(LocalRaidOzmaGuideMapSelection.Policy,selection!.Policy);
            Check.True(selection.Candidates.SequenceEqual(new uint[]{400004357,400004360}));
            var normal=LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text,Map,_=>true);
            Check.Equal(400004357u,normal.Rooms.Single(room=>room.X==2&&room.Y==0).MapId);
            var guide=LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text,Map,_=>true,mode:LocalRaidMode.Guide,mapSelection:selection);
            var room=guide.Rooms.Single(room=>room.X==2&&room.Y==0);
            Check.Equal(400004360u,room.MapId);Check.True(!room.MapAliases.Contains(400004357));
            Check.True(room.Monsters is [{Code:109012560,Type:3,Dummy:true}]);Check.True(normal.ResourceHash!=guide.ResourceHash);
            Check.Equal("FD4E642EE6039B48A9869D2C097EE32B03EB19964AD1140E64B19D1A8E8F4410",normal.ResourceHash);
            Check.Equal(normal.ResourceHash,LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text,Map,_=>true).ResourceHash);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text,Map,_=>true,mode:LocalRaidMode.Normal,mapSelection:selection));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text,Map,_=>true,mode:LocalRaidMode.Guide,mapSelection:selection with {Selected=400004999}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text,Map,_=>true,mode:LocalRaidMode.Guide,mapSelection:selection with {X=1}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(7,400001553,text+"\n",Map,_=>true,mode:LocalRaidMode.Guide,mapSelection:selection));
            return Task.CompletedTask;
        });
        yield return("Ozma Guide candidate preparation rejects missing source target and other coordinates without changing Normal",()=>
        {
            var program=Program();var text=Text.ReplaceLineEndings("\n");
            Check.True(LocalRaidOzmaGuideMapSelection.Prepare(program with {Mode=LocalRaidMode.Normal},400001553,text,Map) is null);
            Check.True(LocalRaidOzmaGuideMapSelection.Prepare(program,400001552,text,Map) is null);
            Check.Throws<InvalidDataException>(()=>LocalRaidOzmaGuideMapSelection.Prepare(program,400001553,text.Replace("`map` 2 0","`map` 1 0",StringComparison.Ordinal),Map));
            Check.Throws<InvalidDataException>(()=>LocalRaidOzmaGuideMapSelection.Prepare(program with {Stages=program.Stages.SetItem(0,program.Stages[0] with {Rules=[]})},400001553,text,Map));
            Check.Throws<InvalidDataException>(()=>LocalRaidOzmaGuideMapSelection.Prepare(program,400001553,text,id=>Map(id).Replace("109012560","109012561",StringComparison.Ordinal)));
            return Task.CompletedTask;
        });
    }
}
