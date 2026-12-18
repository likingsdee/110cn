using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalMainlineQuestDrops
{
    // PVF collection quests with a frozen ordinary-dungeon source and a
    // prepared ordinary quest-bag template. Repeated passive sources3545/3735
    // use the existing once-per-room/template local policy. Daily collections
    // require their character cycle; event/account owners remain rejected.
    private static readonly ImmutableHashSet<ushort> Supported=[3229,3233,3284,3291,3293,3297,3453,3459,3481,3489,
        3524,3545,3594,3597,3632,3635,3661,3668,3669,3710,3735,3747,6925,
        12184,12191,12192,12193,12194,12195,13607,13611,13612,5651,5652,5653,5654,6053,6056,6059,7342,
        6394,6405,7921,7989,7993,2683,2901,2902,4099,4100,8714,10019];
    internal static ImmutableArray<LocalQuestDropRule> Parse(ushort id,string grade,LocalQuestKind kind,
        ImmutableArray<LocalQuestItemRequirement> materials,ImmutableArray<int> destinationDungeons,string text,bool isClient110=false)
    {
        var result=ImmutableArray.CreateBuilder<LocalQuestDropRule>();
        foreach(string tag in new[]{"monster reward item","enemy reward item"})
        {
            var blocks=LocalGameplayResourceText.Blocks(text,tag);if(blocks.Length==0)continue;
            if(!isClient110)
            {
                if(!Supported.Contains(id)&&grade!="achievement"||grade is not ("epic" or "side" or "mission" or "achievement" or "daily mission")||kind!=LocalQuestKind.Seeking)
                    throw new InvalidDataException("Quest drop owner is outside the verified mainline collection scope");
                if(blocks.Length!=1||Regex.Matches(text,@"(?im)^\[/"+Regex.Escape(tag)+@"\]\s*$").Count!=1)throw new InvalidDataException("Duplicate quest drop declaration");
            }
            else if(kind is not (LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc))
            {
                continue;
            }
            string combinedBlock=isClient110?string.Join(" ",blocks):blocks[0];
            var values=LocalGameplayResourceText.Integers(combinedBlock);int width=tag=="monster reward item"?7:8;
            if(values.IsEmpty||values.Length%width!=0||values.Length/width>(isClient110?256:64))
            {
                if(isClient110)continue;
                throw new InvalidDataException("Quest drop declaration must contain complete bounded rows");
            }
            int maxDiff=isClient110?9:4;
            foreach(var raw in values.Chunk(width))
            {
                int offset=width-6,enemy=width==7?1:raw[1];
                if(raw[0]<=0||enemy is not (1 or 2 or 3)||raw[offset] is 0 or <-1
                    ||!isClient110&&raw[offset]==-1&&destinationDungeons.IsEmpty
                    ||!isClient110&&raw[offset]>0&&!destinationDungeons.IsEmpty&&!destinationDungeons.Contains(raw[offset])
                    ||raw[offset+1] is < -1||raw[offset+1]>maxDiff
                    ||raw[offset+2]<=0||raw[offset+3] is <1 or >100||raw[offset+4] is <0 or >100||raw[offset+5]<-1
                    ||!materials.Any(m=>m.Template==raw[offset+2]))
                {
                    if(isClient110)continue;
                    throw new InvalidDataException("Quest drop row has an unsupported source, probability, cap or collection item");
                }
                result.Add(new((uint)raw[0],(byte)enemy,raw[offset],raw[offset+1],(uint)raw[offset+2],(uint)raw[offset+3],(byte)raw[offset+4],raw[offset+5]));
            }
        }
        if(result.Count>(isClient110?256:64))throw new InvalidDataException("Quest drop combined row count exceeds capacity");
        return result.ToImmutable();
    }
}
