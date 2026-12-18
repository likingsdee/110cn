using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class QuestAdvancementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest advancement native grow-number index and ordered stages preserve branch and reject skips",Stages);
        yield return("Quest advancement resource alternatives preserve exact targets and unsupported reward effects",Resources);
        yield return("Fiend War introduction8672 appears at95 and preserves native dialogue and channel completion gates",FiendWarIntroduction);
    }

    private static string Resource(int chain,int stage,string target="")=>$"""
        [grade]
        `[achievement]`
        [level]
        75 10000
        [type]
        `[clear map]`
        [sub type]
        -1
        [int data]
        95264
        [/int data]
        [job]
        `[swordman]`
        [grow type]
        1
        [grow number]
        0
        [job change quest]
        {chain}
        [reward type]
        `[awakening type]`
        [reward int data]
        {stage}
        [/reward int data]
        {target}
        """;

    private static LocalCharacter Character(byte packed,byte job=0)=>new(1,0,"ADVANCEMENT",job,100,1,0,
        new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([],new(0,100,0,packed,156,156,0,100,100),LocalQuestState.Empty,true)};

    private static Task Stages()
    {
        Check.Bytes(Convert.FromHexString("011719000403020100020302085B000166EF000102085B000166EF0001"),
            LocalQuestsPackets.AwakeningCompleted(6423,0x01020304,3,[new(102,239,1),new(8,91,1)]));
        Check.Throws<ProtocolException>(()=>LocalQuestsPackets.AwakeningCompleted(6423,0,4,[]));
        for(byte stage=1;stage<=3;stage++)
        {
            var quest=LocalQuestCatalog.Parse((ushort)(4900+stage),Resource(stage+1,stage));
            var character=Character((byte)(1|((stage-1)<<4)));
            Check.True(LocalQuestAdvancement.AcceptanceIssue(character,quest) is null);
            Check.Equal((byte)(1|(stage<<4)),LocalQuestAdvancement.RewardGrowType(character,quest));
            foreach(byte other in new byte[]{0,1,2,3}.Where(value=>value!=stage-1))
                Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(Character((byte)(1|(other<<4))),quest));
            Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(Character((byte)(2|((stage-1)<<4))),quest));
            Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(character with {Job=1},quest));
        }
        var second=LocalQuestCatalog.Parse(4929,Resource(3,2));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(second);
        Check.True(LocalQuestsRules.AcceptanceIssue(Character(0x11),second,catalog) is null,
            "Native grow number zero must not require awakening stage zero");
        Check.True(LocalQuestsRules.AcceptanceIssue(Character(0x01),second,catalog) is not null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(4929,Resource(3,1)));
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        string shared=Resource(2,1,"[target character]\n`[demonic swordman]` 0 0 `[creator mage]` 0 0\n[/target character]")
            .Replace("[job]\n`[swordman]`","[job]\n`[all]`",StringComparison.Ordinal)
            .Replace("[grow type]\n1","[grow type]\n-1",StringComparison.Ordinal);
        var special=LocalQuestCatalog.Parse(2680,shared);
        foreach(byte job in new byte[]{9,10})Check.Equal((byte)0x10,LocalQuestAdvancement.RewardGrowType(Character(0,job),special));
        Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(Character(1),special));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6423,Resource(4,3)+"\n[check skill on clear]\n1\n[/check skill on clear]\n"));
        var effects=LocalQuestCatalog.Parse(6423,Resource(4,3)+"\n[check skill on clear]\n0 319 `maximum refund` 11 52 `sp discount`\n[/check skill on clear]\n[casecade clear]\n6413\n[/casecade clear]\n");
        Check.True(effects.CascadeClear.SequenceEqual(new ushort[]{6413}));
        Check.True(effects.SkillEffects.SequenceEqual(new[]{new LocalSkillQuestEffect(0,319,false,true),new LocalSkillQuestEffect(11,52,true,false)}));
        // First-awakening material steps remain ordinary inventory-owned tasks.
        string material=Resource(2,1).Replace("[clear map]","[seeking]",StringComparison.Ordinal)
            .Replace("95264","3052 10",StringComparison.Ordinal);
        var collection=LocalQuestCatalog.Parse(977,material);
        Check.True(collection.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(3052,10)}));
        Check.Equal((byte)0x11,LocalQuestAdvancement.RewardGrowType(Character(1),collection));
        string episode=LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[episode]",StringComparison.Ordinal);
        foreach(ushort id in new ushort[]{6061,6229,12173,12408})
            Check.Equal(LocalQuestKind.MeetNpc,LocalQuestCatalog.Parse(id,episode).Kind);
        Check.True(!LocalQuestCatalog.Parse(12173,episode+"[exposed by npc]\n0\n").HasUnsupportedEligibility);
        foreach(string flag in new[]{"[account quest]\n","[event]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12173,episode+flag));
        Check.Equal("daily",LocalQuestCatalog.Parse(6229,episode.Replace("[episode]","[daily]",StringComparison.Ordinal)).Grade);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6229,episode.Replace("[episode]","[unknown grade]",StringComparison.Ordinal)));
        var remote=LocalQuestCatalog.Parse(12173,episode.Replace("[sub type]\n-1","[sub type]\n1",StringComparison.Ordinal));
        Check.Equal(LocalQuestKind.MeetNpc,remote.Kind);Check.Equal(1,remote.Subtype);
        string introduction=episode.Replace("[sub type]\n-1","[sub type]\n1",StringComparison.Ordinal)
            .Replace("100\n[/int data]","100000320\n[/int data]",StringComparison.Ordinal)
            .Replace("1 90","100 10000",StringComparison.Ordinal)
            +"[npc index]\n100000327\n[complete npc index]\n100000320\n[pre required quest]\n12167\n[/pre required quest]\n[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n";
        // The Oculus introduction has its own target and prerequisites.
        Check.Equal(LocalQuestKind.MeetNpc,LocalQuestCatalog.Parse(6225,introduction).Kind);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6226,introduction));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6225,introduction.Replace("100000320","100000321",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task FiendWarIntroduction()
    {
        const string text="""
            [grade]
            `[side]`
            [npc index]
            28
            [complete npc index]
            618
            [job]
            `[all]`
            [grow type]
            -1
            [level]
            95 10000
            [type]
            `[meet npc]`
            [sub type]
            1
            [int data]
            618
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        var quest=LocalQuestCatalog.Parse(8672,text);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        var character=Character(0x33) with {Level=95};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var channel=LocalSpecialChannelRules.Find(45)!;
        Check.Equal(LocalQuestKind.MeetNpc,quest.Kind);
        Check.True(LocalQuestsRules.AcceptanceIssue(character,quest,catalog) is null);
        Check.Bytes(LocalQuestsPackets.Available(95,[8672]),Serve100.Host.LocalQuestsModule.ProjectionPackets(character,assets,catalog).Single(p=>p.Opcode==21).Body);
        Check.True(LocalQuestsRules.AcceptanceIssue(character with {Level=94},quest,catalog) is not null);
        Check.True(!LocalSpecialChannelRules.Eligible(channel,character));
        var accepted=LocalQuestsRules.Accept(character,assets,quest,catalog);
        Check.Equal(1u,LocalQuestsRules.Remaining(accepted,assets,quest,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(accepted,assets,quest,0,1,catalog));
        var met=LocalQuestsRules.Trigger(accepted,assets,quest,0,0,catalog);
        Check.Equal(0u,LocalQuestsRules.Remaining(met,assets,quest,catalog));
        Check.True(!LocalSpecialChannelRules.Eligible(channel,met));
        var completed=LocalQuestsRules.MarkCompleted(met,quest);
        Check.True(LocalSpecialChannelRules.Eligible(channel,completed));
        Check.True(ReferenceEquals(completed,LocalQuestsRules.Accept(completed,assets,quest,catalog)));
        Check.Bytes(LocalQuestsPackets.Available(95,[]),Serve100.Host.LocalQuestsModule.ProjectionPackets(completed,assets,catalog).Single(p=>p.Opcode==21).Body);
        foreach(string invalid in new[]{text.Replace("618","619",StringComparison.Ordinal),
            text.Replace("[side]","[episode]",StringComparison.Ordinal),text.Replace("95 10000","94 10000",StringComparison.Ordinal),
            text.Replace("[meet npc]","[clear map]",StringComparison.Ordinal),text.Replace("[sub type]\n1","[sub type]\n-1",StringComparison.Ordinal),
            text+"\n[event]\n1\n",text+"\n[pre required quest]\n12312\n[/pre required quest]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8672,invalid));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8673,text));
        return Task.CompletedTask;
    }
}
