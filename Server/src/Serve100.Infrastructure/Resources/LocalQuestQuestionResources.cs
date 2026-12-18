using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalQuestQuestionResources
{
    private const string DanaHash="EF82936B2E574D416BEF29DC7E77D0DB9ABC82FA7911F38D5FB40F85D8125301";
    internal static byte Parse(ushort id,string grade,int subtype,ImmutableArray<int> data,string text,bool isClient110=false)
    {
        if(!isClient110)
        {
            int expected=id==3868?3:id==3869?2:0;
            bool known331=id is 3868 or 3869&&data.SequenceEqual(new[]{331})
                &&LocalGameplayResourceText.Scalar(text,"npc index",-1)==331
                &&LocalGameplayResourceText.Scalar(text,"complete npc index",-1)==-1
                &&Regex.IsMatch(LocalGameplayResourceText.Section(text,"go guide"),@"\A22\s+3\s+331\s+-1\s+`\[bottom\]`\z");
            if(expected==0||grade!="epic"||subtype!=-1||!known331)
                throw new InvalidDataException("Question has no confirmed native NPC choice owner");
            var blocks=LocalGameplayResourceText.Blocks(text,"question info");
            if(blocks.Length!=1||Regex.Matches(text,@"(?m)^\[/question info\]\s*$").Count!=1)throw new InvalidDataException("Question requires one complete option declaration");
            string raw=blocks[0];var values=Regex.Matches(raw,@"\G\s*`(?<value>[^`]+)`\s*");
            if(values.Count!=expected+2||values[^1].Index+values[^1].Length!=raw.Length
                ||values.Any(m=>string.IsNullOrWhiteSpace(m.Groups["value"].Value)))
                throw new InvalidDataException("Question title, text or option count differs from the confirmed resource");
            return checked((byte)expected);
        }
        if(subtype!=-1||data.Length!=1||data[0]<=0)
            throw new InvalidDataException("110CN question requires one positive NPC ID");
        var blocks110=LocalGameplayResourceText.Blocks(text,"question info");
        if(blocks110.Length==0)throw new InvalidDataException("Question requires one complete option declaration");
        string raw110=blocks110[^1];var values110=Regex.Matches(raw110,@"`(?<value>[^`]*)`");
        if(values110.Count<3||values110.Count-2>byte.MaxValue)
            throw new InvalidDataException("Question option count is invalid");
        return checked((byte)(values110.Count-2));
    }
    internal static LocalQuestNpcRangeTarget Prepare(PvfResourceProvider resources,LocalQuestDefinition q,
        Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>>? client110TownNpcs=null)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        if(!isClient110&&q.Id is not (3868 or 3869))
            throw new InvalidDataException("Unknown question placement");
        if(isClient110&&q.Id is not (3868 or 3869 or 12884))
        {
            uint dynNpc=checked((uint)q.Data[0]);
            if(client110TownNpcs is not null&&client110TownNpcs.TryGetValue(dynNpc,out var hits)&&hits.Count>0)
            {
                var hit=hits[0];
                return new(dynNpc,hit.Town,hit.Area,hit.X,hit.Y,hit.MapHash){Client110Dynamic=true};
            }
            string fallbackHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"question-110:{q.Id}:{dynNpc}")));
            return new(dynNpc,0,0,0,0,fallbackHash){Client110Dynamic=true};
        }
        ushort townId=q.Id==12884?(ushort)80:(ushort)22;
        ushort areaId=q.Id==12884?(ushort)0:(ushort)3;
        uint npcId=q.Id==12884?100000664U:331U;
        var towns=resources.ReadIndex("town",1024*1024);var npcs=resources.ReadIndex("npc",1024*1024);
        if(!towns.Entries.TryGetValue(townId,out string? townPath)||!npcs.Entries.TryGetValue(npcId,out string? npcPath))
            throw new InvalidDataException("Question town or NPC index is missing");
        townPath=LocalGameplayResourceText.Path(townPath,"town");npcPath=LocalGameplayResourceText.Path(npcPath,"npc");
        string npcHash=resources.Probe(npcPath).Sha256,hiddenHash=resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256;
        if(!isClient110)
            TownNpcPlacements.ValidateVisibility(resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024),
                resources.ReadText(npcPath,1024*1024),npcHash,331,DanaHash);
        (string Text,string Hash) ReadMap(string path)=>(resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        string townText=resources.ReadText(townPath,1024*1024);
        string townHash=resources.Probe(townPath).Sha256;
        LocalQuestNpcRangeTarget target;
        try
        {
            target=TownNpcPlacements.FreezeTarget(townText,townHash,ReadMap,npcId,townId,areaId);
        }
        catch(InvalidDataException) when(isClient110&&q.Id==12884)
        {
            // Town80 area0 contains phase variants that repeat NPC 100000664 in 110CN.
            target=FreezeFirstClient110Placement(townText,townHash,ReadMap,npcId,townId,areaId);
        }
        if(q.Id is 3868 or 3869&&(target.X!=1369||target.Y!=223))throw new InvalidDataException("Question NPC moved outside the confirmed scene");
        return target with
        {
            ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ResourceHash+"\n"+npcHash+"\n"+hiddenHash))),
            Client110Dynamic=isClient110
        };
    }
    private static LocalQuestNpcRangeTarget FreezeFirstClient110Placement(string townText,string townHash,
        Func<string,(string Text,string Hash)> readMap,uint npcId,ushort townId,ushort areaId)
    {
        foreach(Match areaMatch in Regex.Matches(townText,@"(?ims)^[ \t]*\[area\]\s*(\d+)(.*?)^[ \t]*\[/area\]"))
        {
            if(!ushort.TryParse(areaMatch.Groups[1].Value,out ushort parsedArea)||parsedArea!=areaId)continue;
            foreach(Match mapMatch in Regex.Matches(areaMatch.Groups[2].Value,@"`([^`]+\.map)`",RegexOptions.IgnoreCase))
            {
                string path=LocalGameplayResourceText.Path(mapMatch.Groups[1].Value,"map");
                var (mapText,mapHash)=readMap(path);
                foreach(var placement in TownNpcPlacements.Read(mapText))
                    if(placement.Id==npcId)
                        return new(npcId,townId,areaId,placement.X,placement.Y,
                            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(townHash+"\n"+mapHash)))){Client110Dynamic=true};
            }
        }
        throw new InvalidDataException($"NPC range town{townId} area{areaId} lacks NPC{npcId}");
    }
}
