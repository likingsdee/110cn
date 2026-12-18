using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private static byte ParseExpertTutorial(ushort id,string text)
    {
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name,int fallback)=>LocalGameplayResourceText.Scalar(text,name,fallback);
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        var expected=id switch
        {
            11007=>(2702,"meet npc",-1,new[]{144},new[]{2600482,1}),
            11019=>(11007,"seeking",-1,new[]{3227,1},new[]{3227,5,3166,20,3619,1,18400,1}),
            11013=>(2708,"meet npc",-1,new[]{144},new[]{2600463,1}),
            11014=>(11013,"seeking",-1,new[]{2610024,1},new[]{2610024,1,2610027,1}),
            11016=>(2712,"meet npc",-1,new[]{144},new[]{2600474,1}),
            11017=>(11016,"seeking",-1,new[]{2610042,1},new[]{2610042,1,2610031,1}),
            10020=>(2710,"meet npc",-1,new[]{144},new[]{18400,1}),
            11009=>(11019,"custom quest",1,new[]{1,0,1},new[]{0,0}),
            11015=>(11014,"custom quest",1,new[]{1,0,1},new[]{0,0}),
            11018=>(11017,"custom quest",1,new[]{1,0,1},new[]{0,0}),
            10021=>(10020,"self disjoint item",0,new[]{-2,-1,-1},new[]{0,0}),
            _=>throw new InvalidDataException("Unknown profession follow-up")
        };
        if(Tag("type")!=expected.Item2||Tag("grade")!="common unique"||Tag("job")!="all"
            ||Tag("exception filter")!="character"||Tag("reward type")!="item"||Scalar("job change quest",0)!=20
            ||Scalar("sub type",-2)!=expected.Item3||Scalar("npc index",0)!=144||Scalar("complete npc index",0)!=-1
            ||Scalar("grow type",0)!=-1||Scalar("grow number",-1)!=-1||!Data("level").SequenceEqual(new[]{20,10000})
            ||!Data("pre required quest").SequenceEqual(new[]{expected.Item1})||!Data("int data").SequenceEqual(expected.Item4)
            ||!Data("reward int data").SequenceEqual(expected.Item5))
            throw new InvalidDataException("Unsupported profession follow-up identity or objective");
        foreach(string name in new[]{"main quest","casecade clear","cascade clear","depend give item","reward selection int data","check skill on clear","target character","non target character"})
            if(!Data(name).IsEmpty)throw new InvalidDataException("Profession follow-up has an unsupported extra qualification or award");
        foreach(string name in new[]{"type","grade","job","exception filter","reward type","job change quest","sub type","npc index","complete npc index","grow type","level","pre required quest","int data","reward int data"})
            if(LocalGameplayResourceText.Blocks(text,name).Length!=1)throw new InvalidDataException("Duplicate or missing profession follow-up declaration: "+name);
        return LocalExpertJobTutorialRules.Job(id);
    }
}
