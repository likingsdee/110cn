using System.Collections.Immutable;

namespace Serve100.Game;

// Only the twelve registered district missions and Harlem's boss daily own
// these negative selectors. Other native selector grammars remain unsupported.
public static class LocalDailyHuntQuestRules
{
    private static int Region(ushort id)=>id switch
    {
        13031=>6,13033=>7,13036=>21,13037=>22,13040=>24,13041=>12,
        13044=>15,13047=>17,13050=>19,13053=>32,13056=>39,6115=>49,_=>0
    };

    public static bool RegionalData(ushort id,LocalQuestKind kind,int subtype,string grade,ImmutableArray<int> data)
        =>Region(id) is >0 and var region&&kind==LocalQuestKind.HuntMonster&&subtype==-1&&grade=="auto daily mission"
            &&data.Length==10&&data[0]==-4&&data[1]==region&&data[2]==-1&&data[3]==-1&&data[4] is >0 and <=511
            &&data[5]==-4&&data[6]==region&&data[7]==-1&&data[8]==-3&&data[9] is >0 and <=511;

    public static bool HarlemData(ushort id,LocalQuestKind kind,int subtype,string grade,ImmutableArray<int> data)
        =>id==6117&&kind==LocalQuestKind.HuntMonster&&subtype==-1&&grade=="daily mission"
            &&data.SequenceEqual(new[]{7322,-1,-3,1});

    public static bool Regional(LocalQuestDefinition q)=>RegionalData(q.Id,q.Kind,q.Subtype,q.Grade,q.Data)
        &&!q.DestinationDungeons.IsDefaultOrEmpty&&q.DestinationRequirements.Length==q.DestinationDungeons.Length
        &&q.DestinationRequirements.All(row=>row.Dungeon>0&&row.MinimumDifficulty==-1);
    public static bool Supported(LocalQuestDefinition q)=>Regional(q)||HarlemData(q.Id,q.Kind,q.Subtype,q.Grade,q.Data);
    public static int Stride(LocalQuestDefinition q)=>Regional(q)?5:q.Kind==LocalQuestKind.HuntEnemy?5:4;

    public static bool Matches(LocalQuestDefinition q,int index,LocalQuestDungeonEvent evidence)
    {
        if(evidence.Kind!=LocalQuestDungeonEventKind.MonsterKilled||evidence.MonsterKind!=1||evidence.MonsterCode<=0)
            return false;
        if(Regional(q))
            return index is 0 or 1&&q.DestinationDungeons.Contains(evidence.Dungeon)
                &&(index==0||evidence.MonsterType==3);
        return HarlemData(q.Id,q.Kind,q.Subtype,q.Grade,q.Data)&&index==0
            &&evidence.Dungeon==q.Data[0]&&evidence.MonsterType==3;
    }
}
