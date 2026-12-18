namespace Serve100.Game;

// These native quest33 callbacks carry the quest, not an NPC identity. As with
// town MeetNpc, dialogue is delegated to the local client; fence it to the
// matching ranked-lobby scene rather than the character's saved town position.
public static class LocalQuestDuelDialogue
{
    public static bool IsKnown(ushort id)=>id is 2670 or 2671 or 2675;
    public static bool Supported(LocalQuestDefinition? quest)=>quest is
        {Kind:LocalQuestKind.MeetNpc,Subtype:-1,UnsupportedReason:null,Data.Length:1}
        &&quest.Data[0]==(quest.Id==2670?157:323)&&IsKnown(quest.Id);
    public static bool Ready(LocalAccountSnapshot account,LocalChannelState? channel,
        LocalDungeonState? dungeon,LocalTownRecovery? recovery,LocalArcadeState? arcade)=>
        account is {Phase:LocalEntryPhase.Selected,Selected:{Level:>=50,Gameplay.Initialized:true}}
        &&channel is {Kind:LocalChannelKind.RankedDuel,Ready:true,Position.Town:10}
        &&dungeon is not {Phase:not LocalDungeonPhase.Idle}
        &&recovery?.Current(account)!=true&&arcade is not {Closed:false};
    public static bool AtNpc(LocalQuestDefinition quest,LocalChannelState channel)=>
        Supported(quest)&&channel.Position is {Town:10} point&&point.Area==(quest.Id==2670?0:4);
}
