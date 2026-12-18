using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalQuestChildRangeResources
{
    internal static bool IsKnown(ushort id)=>id is 3759 or 3832;
    internal static bool Supports(ushort id,string grade,int subtype,ImmutableArray<int> data,string text)=>grade=="sub"&&subtype==0
        &&(id==3759&&data.SequenceEqual(new[]{78,50,50})&&LocalGameplayResourceText.Scalar(text,"main quest",0)==3698
            ||id==3832&&data.SequenceEqual(new[]{344,200,200})&&LocalGameplayResourceText.Scalar(text,"main quest",0)==3830);
    internal static LocalQuestDefinition Prepare(PvfResourceProvider resources,LocalQuestDefinition q)
    {
        if(!IsKnown(q.Id))throw new InvalidDataException("Unknown mainline NPC range child");
        bool slough=q.Id==3759;ushort parentId=slough?(ushort)3698:(ushort)3830,previous=slough?(ushort)3758:(ushort)3831;
        uint npcId=slough?78U:344U;ushort townId=slough?(ushort)14:(ushort)22;
        string expectedNpcHash=slough?"D4D3C08C919823F7B1293974F59C04FE0D34C9B43E1E2229A8B03D6910212A79":"9BE9300B3013AAFED4A87D2B1D5321D35F7EB3DE5515E8B20A0AA77154A8F209";
        var quests=resources.ReadIndex("quest",1024*1024);
        string QuestText(ushort id)=>quests.Entries.TryGetValue(id,out string? path)?resources.ReadText(path,1024*1024)
            :throw new InvalidDataException("NPC range child dependency is missing");
        var parent=LocalQuestCatalog.Parse(parentId,QuestText(parentId));var before=LocalQuestCatalog.Parse(previous,QuestText(previous));
        if(parent is not {Kind:LocalQuestKind.QuestClear,Grade:"epic",Subtype:2,UnsupportedReason:null}
            ||!parent.Children.SequenceEqual(new[]{previous,q.Id})||before.Parent!=parentId||before.Kind!=LocalQuestKind.MeetNpc
            ||q.Parent!=parentId||q.Grade!="sub"||q.Kind!=LocalQuestKind.ReachRange||q.Subtype!=0)
            throw new InvalidDataException("NPC range child parent or preceding objective changed");
        var town=resources.ReadIndex("town",1024*1024);var npc=resources.ReadIndex("npc",1024*1024);
        if(!town.Entries.TryGetValue(townId,out string? townPath)||!npc.Entries.TryGetValue(npcId,out string? npcPath))
            throw new InvalidDataException("NPC range child town or NPC is missing");
        townPath=LocalGameplayResourceText.Path(townPath,"town");npcPath=LocalGameplayResourceText.Path(npcPath,"npc");
        string hiddenHash=resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256,npcHash=resources.Probe(npcPath).Sha256;
        TownNpcPlacements.ValidateVisibility(resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024),resources.ReadText(npcPath,1024*1024),npcHash,npcId,expectedNpcHash);
        var evidence=new List<string>{parent.Hash,before.Hash,hiddenHash,npcHash};
        foreach(ushort id in slough?new ushort[]{12121,12122}:new ushort[]{6359,12119})
        {
            string text=QuestText(id);string visibility=id==12119?"delete":"hide";
            var declarations=Regex.Matches(text,@"(?ms)^\[npc visibility\]\s*\[npc\]\s*(?<ids>[0-9\s]+)\s*\[/npc\]\s*\[condition\]\s*`\[clear\]`\s*\[visibility\]\s*`\["+visibility+@"\]`\s*\[/npc visibility\]");
            if(!declarations.Any(m=>LocalGameplayResourceText.Integers(m.Groups["ids"].Value).Contains((int)npcId)))
                throw new InvalidDataException("NPC range child later visibility policy changed");
            evidence.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
        }
        (string Text,string Hash) ReadMap(string path)=>(resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var target=TownNpcPlacements.FreezeTarget(resources.ReadText(townPath,1024*1024),resources.Probe(townPath).Sha256,ReadMap,npcId,townId,1);
        evidence.Insert(0,target.ResourceHash);string proof=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",evidence))));
        var prepared=q with {NpcRangeTarget=target with {ResourceHash=proof},ChildRangeBinding=new(parentId,parent.Hash,previous),
            Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(q.Hash+"\n"+proof)))};
        if(!LocalQuestChildNpcRanges.Supported(prepared))throw new InvalidDataException("NPC range child placement or frozen declaration changed");
        return prepared;
    }
}
