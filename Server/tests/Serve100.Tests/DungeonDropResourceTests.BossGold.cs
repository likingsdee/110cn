using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private const string BossGoldSections="""
        [condition rate]
        95 5 93 7 90 10 85 15
        [gold quantity]
        1 2 4 6
        [gold volume]
        100 110
        """;
    private static Task BossGoldReference()
    {
        // Older reconstructed native call chain, not a captured N9 sample:
        // role3 -> condition stream0 [0,sum] -> pile stream0 [lo,hi].
        // Frozen source + independent SHA oracle distinguish a split total,
        // a per-pile reroll, an exclusive upper bound and a pre-hit extra roll.
        string ground=NativeGoldGround+"\n"+BossGoldSections;
        var definition=Definition(type:3);
        var catalog=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n5 203 1\n",ground,[Candidate()],[definition]);
        var counts=new HashSet<int>();var conditionValues=new HashSet<ulong>();
        for(uint seed=0;seed<4096;seed++)
        {
            var run=Run(definition,seed);var monster=definition.Start.Monsters[0];
            ulong condition=ReferenceDraw(run,catalog.Hash,2,101);conditionValues.Add(condition);
            bool upper=condition<5;
            uint[] baseAmounts=[201U,203U,205U];
            uint amount=baseAmounts[(int)ReferenceDraw(run,catalog.Hash,1,3)];
            int count=(upper?4:1)+(int)ReferenceDraw(run,catalog.Hash,3,upper?3UL:2UL);
            uint expected=upper?amount*110/100:amount;
            var rewards=catalog.Roll(run,402,monster);counts.Add(rewards.Length);
            Check.Equal(count,rewards.Length);
            Check.True(rewards.All(reward=>reward.Template is null&&reward.Gold==expected));
            Check.True(rewards.SequenceEqual(catalog.Roll(run,402,monster)));
            if(seed<32)
            {
                var frozen=LocalDungeonDropRules.Freeze(run,definition.Start,402,1,rewards);
                Check.Equal(count,frozen.Length);
                Check.Equal(count,frozen.Select(row=>row.ObjectKey).Distinct().Count());
                Check.Equal(count,frozen.Select(row=>row.SceneSlot).Distinct().Count());
            }
        }
        Check.True(counts.SetEquals([1,2,4,5,6]));
        Check.True(conditionValues.Contains(4)&&conditionValues.Contains(5)&&conditionValues.Contains(100));

        foreach(byte type in new byte[]{0,1,2})
        {
            var ordinary=Definition(type:type);
            var normal=LocalDungeonDropCatalog.Parse(FixedGoldCommon,ground,[Candidate()],[ordinary]);
            Check.Equal(100U,normal.Roll(Run(ordinary),402,ordinary.Start.Monsters[0]).Single().Gold);
        }
        // Defer multiplayer distribution; no new use of its condition rows.
        var multiplayer=LocalDungeonDropCatalog.Parse(FixedGoldCommon,ground,[Candidate()],[definition]);
        Check.Equal(200U,multiplayer.Roll(Run(definition) with {PartyMemberCount=2},402,definition.Start.Monsters[0]).Single().Gold);

        // Zero first-tier quantity emits no object; gold-volume zero follows
        // the older per-pile max(1,...) rule, not a probability multiplier.
        foreach(var vector in new[]{(Quantity:"0 0 4 6",Volume:"100 110",Count:0,Amount:0U),
            (Quantity:"2 2 4 6",Volume:"0 110",Count:2,Amount:1U)})
        {
            string selected=ground.Replace("95 5 93 7 90 10 85 15","1 0 1 0 1 0 1 0")
                .Replace("1 2 4 6",vector.Quantity).Replace("100 110",vector.Volume);
            var fixedTier=LocalDungeonDropCatalog.Parse(FixedGoldCommon,selected,[Candidate()],[definition]);
            var result=fixedTier.Roll(Run(definition),402,definition.Start.Monsters[0]);
            Check.Equal(vector.Count,result.Length);Check.True(result.All(row=>row.Gold==vector.Amount));
        }
        foreach(uint probability in new uint[]{0,700})
        {
            string selected=ground.Replace("1 5 10000 0 0 0 0",$"1 5 {probability} 0 0 0 0");
            var partial=LocalDungeonDropCatalog.Parse(FixedGoldCommon,selected,[Candidate()],[definition]);
            for(uint seed=0;seed<128;seed++)
            {
                var run=Run(definition,seed);
                bool hit=ReferenceDraw(run,partial.Hash,0,10000)<probability*4;
                Check.Equal(hit,!partial.Roll(run,402,definition.Start.Monsters[0]).IsEmpty);
            }
        }
        return Task.CompletedTask;
    }
    private static Task BossGoldInvalidSources()
    {
        foreach(string invalid in new[]{
            BossGoldSections.Replace("95 5 93 7 90 10 85 15","95 5"),
            BossGoldSections.Replace("1 2 4 6","2 1 4 6"),
            BossGoldSections.Replace("1 2 4 6","1 2 4 17"),
            BossGoldSections.Replace("100 110","100"),
            BossGoldSections.Replace("100 110","100 65536"),
            BossGoldSections.Replace("95 5 93 7 90 10 85 15","-1 5 93 7 90 10 85 15"),
            "[gold quantity]\n1 2 4 6\n"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(FixedGoldCommon,
                NativeGoldGround+"\n"+invalid,[Candidate()],[Definition(type:3)]));
        // A legacy fixture without any auxiliary section keeps its single pile.
        var definition=Definition(type:3);
        var legacy=LocalDungeonDropCatalog.Parse(FixedGoldCommon,NativeGoldGround,[Candidate()],[definition]);
        Check.Equal(100U,legacy.Roll(Run(definition),402,definition.Start.Monsters[0]).Single().Gold);
        return Task.CompletedTask;
    }
}
