using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    public ImmutableArray<LocalPastQuestDefinition> PastQuests {get;private set;}=[];
    public static LocalPastQuestDefinition? ParsePast(ushort id,string text)=>ParsePast(id,text,isClient110:false);
    public static LocalPastQuestDefinition? ParsePast(ushort id,string text,bool isClient110)
    {
        string SectionValue(string name)=>isClient110?LastSection(text,name):LocalGameplayResourceText.Section(text,name);
        string Tag(string name)=>FirstTag(SectionValue(name),isClient110);
        int Scalar(string name,int fallback)=>isClient110
            ?(LocalGameplayResourceText.Integers(SectionValue(name)) is {Length:1} one?one[0]:fallback)
            :LocalGameplayResourceText.Scalar(text,name,fallback);
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(SectionValue(name));
        string grade=Tag("grade");if(grade is not ("epic" or "sub"))return null;
        string rewardType=Tag("reward type");
        // Progress skipping must not impersonate an account/event, class change,
        // skill award. Ordinary completion's cascade targets are deliberately
        // not imported: this operation clears only qualified mainline trees.
        if(new[]{"account quest","is account quest","account collision quest","event quest","check skill on clear"}
            .Any(tag=>LocalGameplayResourceText.Blocks(text,tag).Length>0)
            ||Scalar("event",0)!=0||Scalar("is event",0)!=0||Scalar("is account",0)!=0
            ||Scalar("creature kind",-1)>=0||Scalar("expert job type",-1)>=0||Scalar("exposed by npc",1)==0
            ||Scalar("job change quest",0)!=0||rewardType is not ("" or "item"))return null;
        int maxId=isClient110?40000:30000;
        ushort Id(int value)=>value>0&&value<maxId?(ushort)value:throw new InvalidDataException("Past quest dependency is outside native bounds");
        var levels=Data("level");if(levels.IsEmpty||levels.Length>2||levels[0] is <1 or >255||levels.Length==2&&levels[1]<levels[0])
            throw new InvalidDataException("Past quest level is invalid");
        var jobs=LocalGameplayResourceText.Blocks(text,"job").Select(block=>Job(block,isClient110)).Distinct().ToArray();
        if(jobs.Length>1)throw new InvalidDataException("Conflicting past quest job");
        var parents=LocalGameplayResourceText.Blocks(text,"main quest").Select(LocalGameplayResourceText.Integers).ToArray();
        if(parents.Any(row=>row.Length!=1)||parents.Select(row=>row[0]).Distinct().Count()>1)throw new InvalidDataException("Conflicting past quest parent");
        ushort parent=parents.Length==0? (ushort)0:Id(parents[0][0]);
        if(grade=="sub"&&parent==0)return null;
        int grow=Scalar("grow type",-1),awakening=Scalar("grow number",-1);
        if(grow is <-1 or >5||awakening is <-1 or >3)throw new InvalidDataException("Past quest character branch is invalid");
        var required=LocalGameplayResourceText.Blocks(text,"pre required quest")
            .Select(block=>LocalGameplayResourceText.Integers(block).Select(Id).ToImmutableArray())
            .Where(group=>!isClient110||!group.IsEmpty).ToImmutableArray();
        if(required.Any(group=>group.IsEmpty))throw new InvalidDataException("Empty past quest prerequisite group");
        var answers=ImmutableArray.CreateBuilder<(ushort,byte)>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"pre required quest answer"))
        {
            var row=LocalGameplayResourceText.Integers(block);
            if(row.IsEmpty||row.Length%2!=0)throw new InvalidDataException("Invalid past quest answer branch");
            for(int i=0;i<row.Length;i+=2)
            {if(row[i+1] is <0 or >=255)throw new InvalidDataException("Invalid past quest answer");answers.Add((Id(row[i]),(byte)row[i+1]));}
        }
        var children=ImmutableArray<ushort>.Empty;
        if(Tag("type")=="quest clear")
        {
            var data=Data("int data");
            if(Scalar("sub type",-1)!=2||data.IsEmpty||data.Length>511)throw new InvalidDataException("Unsupported past quest child tree");
            children=data.Select(Id).ToImmutableArray();
            if(children.Distinct().Count()!=children.Length)throw new InvalidDataException("Duplicate past quest child");
        }
        var collisions=LocalGameplayResourceText.Blocks(text,"collision quest").SelectMany(block=>LocalGameplayResourceText.Integers(block)).Select(Id)
            .Where(cid=>!isClient110||cid!=id).ToImmutableArray();
        byte choices=Tag("type")=="question"?LocalQuestQuestionResources.Parse(id,grade,Scalar("sub type",-1),Data("int data"),text,isClient110):(byte)0;
        return new(Id(id),(byte)levels[0],jobs.Length==0?-1:jobs[0],grow,awakening,grade=="epic",parent,children,required,
            answers.ToImmutable(),collisions,StoryContinuationTargets(id,text,isClient110),Targets(text,"non target character",isClient110),Hash(text)){QuestionChoices=choices};
    }
}
