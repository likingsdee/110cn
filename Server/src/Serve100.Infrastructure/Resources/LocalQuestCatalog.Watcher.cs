namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private static void ValidateWatcherQuestSource(ushort id,string type,string text)
    {
        var ui=id==12196&&type=="ui click";
        if(!ui&&(id!=12483||type!="clear a dungeon"))
            throw new InvalidDataException("Watcher quest source has no migrated owner");
        int[] Data(string field)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,field)).ToArray();
        int Scalar(string field,int fallback)=>LocalGameplayResourceText.Scalar(text,field,fallback);
        string Tag(string field)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,field));
        if(Tag("grade")!="episode"||Scalar("sub type",-1)!=6||Tag("job")!="all"||Scalar("grow type",-1)!=-1
            ||!Data("int data").SequenceEqual(ui?new[]{2}:new[]{100002576,-1})
            ||!Data("level").SequenceEqual(ui?new[]{96,10000}:new[]{100,10000})
            ||!Data("pre required quest").SequenceEqual(ui?new[]{12122}:new[]{12196})
            ||Scalar("npc index",0)!=(ui?100000198:100000358)
            ||Scalar("complete npc index",0)!=(ui?100000198:-1)
            ||Tag("reward type")!="item"||!Data("reward int data").SequenceEqual(ui?new[]{0,0}:new[]{490022949,1})
            ||Data("clear a dungeon sub int data").Length!=0||Data("main quest").Length!=0
            ||ui&&Data("dungeon info").Length!=0)
            throw new InvalidDataException("Watcher introduction differs from its bound native objective and prerequisite");
    }
}
