using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class QuestPreparationCacheTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("PVF preparation cache restores quest answers rewards and eligibility with current experience settings",Reopen);
    }

    private static Task Reopen()
    {
        const ushort rewardQuest=200,questionQuest=3868;
        string epic=LocalGameplayRulesTests.MeetNpc.Replace("`[normal]`","`[epic]`",StringComparison.Ordinal);
        string ordinary=epic+"[pre required quest]\n199\n[/pre required quest]\n[pre required quest answer]\n3868 2\n[/pre required quest answer]\n"
            +"[reward type]\n`[item]`\n[reward int data]\n20 1 21 `[job]` 1 -1 2\n[/reward int data]\n";
        string question=epic.Replace("meet npc","question",StringComparison.Ordinal).Replace("100\n[/int data]","331\n[/int data]",StringComparison.Ordinal)
            +"[npc index]\n331\n[complete npc index]\n-1\n[go guide]\n22 3 331 -1 `[bottom]`\n"
            +"[question info]\n`Title` `Prompt` `First` `Second` `Third`\n[/question info]\n";
        string table="[difficulty]\n`10` 100\n[/difficulty]\n[exp reward table]\n100 -1\n200 -1\n[/exp reward table]\n";
        foreach(string name in new[]{"green","grey","epic green","epic grey"})table+=$"[{name} level penalty]\n10 20 50\n";
        table+="[gold reward table]\n"+string.Join(' ',Enumerable.Repeat(100,200))+"\n";
        string CreateArchive(string label,string equipmentType)=>ResourceCacheTests.Write(label,
            Entry("list/quest.lst","200 `n_quest/reward.qst`\n3868 `n_quest/question.qst`\n"),
            Entry("n_quest/reward.qst",ordinary),Entry("n_quest/question.qst",question),
            Entry("n_quest/questparameter.etc",table),Entry("etc/chn_questclearcoupon.etc","[available quest grade]\n1\n"),
            Entry("list/equipment.lst","20 `equipment/reward.equ`\n"),Entry("equipment/reward.equ",$"[equipment type]\n`[{equipmentType}]`\n"));
        string source=CreateArchive("quest-preparation","title name");
        string directory=Path.Combine(Program.Work,"quest-preparation-cache");
        PvfResourceProvider Open(string path)=>new(path,cacheDirectory:directory,sourceSha256:Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));

        string? CheckCatalog(LocalQuestCatalog catalog,uint experience,bool title)
        {
            Check.Equal(2,catalog.Prepare());
            var quest=catalog.Get(rewardQuest)!;
            var ticket=catalog.TicketQuests.Single(row=>row.Id==rewardQuest);
            Check.Equal(((ushort)3868,(byte)2),quest.Answers.Single());
            Check.Equal(quest.Answers.Single(),ticket.Answers.Single());
            Check.Equal(quest.Answers.Single(),catalog.PastQuests.Single(row=>row.Id==rewardQuest).Answers.Single());
            Check.Equal((ushort)199,quest.Required.Single().Single());
            Check.Equal(new LocalQuestRewardRow(new(21,2),1,-1),quest.RewardRows[1]);
            Check.True(quest.RewardRows.SequenceEqual(ticket.RewardRows));
            Check.True(ticket.TitleRewards.SequenceEqual(title?new uint[]{20}:Array.Empty<uint>()));
            Check.True(catalog.RewardTemplateIds.SequenceEqual(new uint[]{20,21}));
            Check.Equal((byte)3,catalog.PastQuests.Single(row=>row.Id==questionQuest).QuestionChoices);
            Check.Equal((byte)3,catalog.TicketQuests.Single(row=>row.Id==questionQuest).QuestionChoices);
            Check.Equal(1,catalog.TicketPolicy.AvailableQuestGrades.Single());
            Check.Equal(experience,catalog.ExperienceReward(quest,1));
            var unsupported=catalog.Get(questionQuest)!;
            Check.Equal(LocalQuestKind.Unsupported,unsupported.Kind);
            Check.Throws<InvalidDataException>(()=>catalog.ExperienceReward(unsupported,1));
            return unsupported.UnsupportedReason;
        }

        string? rejection;
        using(var cold=Open(source))
        {
            rejection=CheckCatalog(new(cold),220,true);
            cold.FlushPreparationCache();
        }
        using(var warm=Open(source))
        {
            var catalog=new LocalQuestCatalog(warm,3);
            Check.Equal(rejection,CheckCatalog(catalog,660,true));
            Check.True(warm.PreparationCacheInfo is {Hits:2,Misses:0});
            Check.Equal(1,catalog.Prepare([questionQuest,999]));
            Check.True(catalog.Get(rewardQuest) is null&&catalog.RewardTemplateIds.IsEmpty);
            Check.Equal(questionQuest,catalog.TicketQuests.Single().Id);
        }
        using(var replaced=Open(CreateArchive("quest-preparation-title-replaced","coat")))
        {
            CheckCatalog(new(replaced),220,false);
            Check.Equal(0L,replaced.PreparationCacheInfo.Hits);
        }
        return Task.CompletedTask;
    }

    private static (string Path,byte[] Body,int Type) Entry(string path,string text)=>(path,Encoding.ASCII.GetBytes(text),0);
}
