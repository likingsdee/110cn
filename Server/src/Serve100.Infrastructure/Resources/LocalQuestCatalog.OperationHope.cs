using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private static void ValidateHopeIntroduction(string text)
    {
        int[] Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name)).ToArray();
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        var alternatives=LocalGameplayResourceText.Blocks(text,"alternative npc index")
            .Select(row=>Regex.Replace(row,@"\s+"," ")).ToArray();
        if(Tag("grade")!="side"||Tag("type")!="meet npc"||Tag("job")!="all"
            ||!Data("grow type").SequenceEqual([-1])||!Data("sub type").SequenceEqual([1])
            ||!Data("npc index").SequenceEqual([607])||!Data("complete npc index").SequenceEqual([611])
            ||!Data("int data").SequenceEqual([611])||!Data("level").SequenceEqual([95,10000])
            ||!Data("pre required quest").SequenceEqual([6045])||Tag("reward type")!="item"
            ||!Data("reward int data").SequenceEqual([0,0])
            ||!alternatives.SequenceEqual(["607 611 `[cleared quest]` 6352","607 100000175 `[cleared quest]` 6356",
                "611 100000175 `[cleared quest]` 6356"]))
            throw new InvalidDataException("Operation Hope introduction differs from its native NPCs, story phases or prerequisite");
    }

    private LocalQuestDefinition PrepareHopeIntroduction(LocalQuestDefinition quest)
    {
        const int budget=1024*1024;
        var index=resources.ReadIndex("town",budget);
        if(!index.Entries.TryGetValue(54,out var path))throw new InvalidDataException("Black Market town is absent");
        string town=resources.ReadText(path,budget),townHash=resources.Probe(path).Sha256;
        LocalQuestNpcRangeTarget Target(uint npc)=>TownNpcPlacements.FreezeTarget(town,townHash,
            map=>(resources.ReadText(map,budget),resources.Probe(map).Sha256),npc,54,1);
        var seberren=Target(611);
        var zasura=Target(100000175);
        return quest with {NpcRangeTarget=seberren,HopeZasura=zasura,Hash=Hash(quest.Hash+"\n"+seberren.ResourceHash+"\n"+zasura.ResourceHash)};
    }
}
