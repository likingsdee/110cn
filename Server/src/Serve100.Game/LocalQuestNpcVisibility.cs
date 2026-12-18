namespace Serve100.Game;

// Frozen resource identity of a narrow, confirmed visibility window. The
// character's existing quest state owns visibility; no separate mutable flag.
public sealed record LocalQuestNpcVisibilityPolicy(ushort Quest, string ResourceHash);

public static class LocalQuestNpcVisibility
{
    public static bool Supported(LocalQuestDefinition? q) => q is {Kind:LocalQuestKind.ReachRange,Subtype:0,UnsupportedReason:null}
        && q.NpcRangeTarget is {Visibility:{ } policy} target && policy.Quest==q.Id
        && policy.ResourceHash is {Length:64} visibilityHash && visibilityHash.All(Uri.IsHexDigit)
        && (q.Id==6301 && q.Data.SequenceEqual(new[]{100000091,100,100})
            && target is {NpcId:100000091,Town:54,Area:3,X:573,Y:88}
            || q.Id is 12302 or 12312 or 12314 && q.Data.SequenceEqual(new[]{100000374,2000,2000})
            && target is {NpcId:100000374,Town:40,Area:3,X:515,Y:102});

    public static bool Allows(LocalCharacter character,LocalQuestDefinition quest)
    {
        if(quest.NpcRangeTarget?.Visibility is null)
            return quest.NpcRangeTarget?.Client110Dynamic==true||quest.Id is not (6301 or 12302 or 12312 or 12314);
        if(!Supported(quest))return false;
        var state=character.Gameplay.Quests;
        bool Clear(ushort id)=>state.Cleared.GetValueOrDefault(id)!=0;
        bool Started(ushort id)=>Clear(id)||state.Active.ContainsKey(id);
        // 6300's actual clear statement shows Ron; 6302's accept statement
        // hides him. A ready-but-unclaimed6300 never substitutes for clear.
        if(quest.Id==6301)return Clear(6300)&&!Started(6302);
        // Town40 phase2 is selected by completed12301. Its NPC placement is
        // independently checked by HasNpc. Later story hides stay closed.
        if(!Clear(12301)||Started(12384)||Started(12401)||Clear(12312))return false;
        if(quest.Id is 12302 or 12314)
            return Clear(12166)&&!Started(12303)&&!Started(12315);
        // Both assault branches hide Grandis, then show her after the actual
        // terminal clear. No blanket 'any earlier show' rule is used.
        return (Clear(12311)||Clear(12323))&&!state.Active.ContainsKey(12303)&&!state.Active.ContainsKey(12315);
    }
}
