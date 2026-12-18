using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    internal sealed record Row(ushort Id,byte Job,ushort Previous,bool Seeking,int[] Data,int[] Rewards);
    internal static readonly Row[] Rows=[
        new(11007,1,2702,false,[144],[2600482,1]),new(11019,1,11007,true,[3227,1],[3227,5,3166,20,3619,1,18400,1]),
        new(11013,2,2708,false,[144],[2600463,1]),new(11014,2,11013,true,[2610024,1],[2610024,1,2610027,1]),
        new(11016,4,2712,false,[144],[2600474,1]),new(11017,4,11016,true,[2610042,1],[2610042,1,2610031,1]),
        new(10020,3,2710,false,[144],[18400,1])];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Seven profession follow-up dialogues and collections retain source hashes and require their own profession",Grammar);
        yield return("Four final profession tutorials accept only their exact native objectives and reject client progress",TeachingGrammar);
        yield return("Successful profession teaching ignores failure learning extraction and unrelated craft and revalidates its full plan",TeachingOperations);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual seven profession tutorials preserve native inputs rewards prerequisites and empty EXP",ActualResources);
        yield return("Seven actual profession tutorials commit exact rewards roll back replay cold-read and reset on give-up",SevenMySql);
        yield return("Seven actual profession tutorials use existing TCP31 33 34 active manual and cleared projections",SevenTcp);
        yield return("Actual final profession tutorials retain source rewards and do not invent EXP",ActualTeachingResources);
        yield return("Four actual final tutorials bind real successful operations rollback cold-read old in-flight and reaccept",TeachingMySql);
        yield return("Four actual final tutorials publish native quest progress after TCP crafting enchant and self-disassembly ACKs",TeachingTcp);
        yield return("Actual enchant stall teaching commits its keeper receipt bilaterally rolls back reconnects and claims through C34",TeachingShop);
    }
    internal static string Text(Row row)=>$"""
        [level]
        20 10000
        [type]
        `[{(row.Seeking?"seeking":"meet npc")}]`
        [job]
        `[all]`
        [sub type]
        -1
        [grade]
        `[common unique]`
        [exception filter]
        `character`
        [job change quest]
        20
        [npc index]
        144
        [complete npc index]
        -1
        [grow type]
        -1
        [int data]
        {string.Join(' ',row.Data)}
        [/int data]
        [reward type]
        `[item]`
        [reward int data]
        {string.Join(' ',row.Rewards)}
        [/reward int data]
        [pre required quest]
        {row.Previous}
        [/pre required quest]
        """;
    internal sealed class Catalog:ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All {get;}=[..new ExpertJobQuestTests.Catalog().All,..Rows.Select(r=>LocalQuestCatalog.Parse(r.Id,Text(r)))];
        public LocalQuestDefinition? Get(ushort id)=>All.FirstOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private static Task Grammar()
    {
        var catalog=new Catalog();
        foreach(var row in Rows)
        {
            var q=catalog.Get(row.Id)!;Check.True(q.UnsupportedReason is null);Check.Equal(0,q.AdvancementChain);Check.Equal((byte)0,q.ExpertJobAward);
            Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text(row)))),q.Hash);
            var character=TownRouteCatalogTests.Character(100,row.Previous) with {Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(row.Previous,1)},
                    ExpertJob=new(row.Job,1,0,row.Job is 1 or 3?(ushort)300:(ushort)0,ImmutableHashSet<uint>.Empty)}};
            Check.True(LocalQuestsRules.AcceptanceIssue(character,q,catalog) is null);
            Check.True(LocalQuestsRules.AcceptanceIssue(character with {Gameplay=character.Gameplay with {ExpertJob=null}},q,catalog) is not null);
            Check.True(LocalQuestsRules.AcceptanceIssue(character with {Gameplay=character.Gameplay with {ExpertJob=character.Gameplay.ExpertJob! with {Job=row.Job==1?(byte)2:(byte)1}}},q,catalog) is not null);
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,character.Id,character.Revision,[]);
            var accepted=LocalQuestsRules.Accept(character,assets,q,catalog);
            Check.Equal(q.Hash,accepted.Gameplay.Quests.Active[q.Id].ObjectiveHash);
            Check.Equal(1U,accepted.Gameplay.Quests.Active[q.Id].Remaining.Single());
            LocalQuestsRules.ValidateActive(q,accepted.Gameplay.Quests.Active[q.Id]);
            foreach(string invalid in new[]{Text(row).Replace("144","145"),Text(row).Replace(row.Previous.ToString(),"1"),Text(row)+"\n[job change quest]\n20"})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(row.Id,invalid));
        }
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(11008,Text(Rows[0])));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        string folder=Path.Combine(Program.Root,"Data/Pvf");
        using var provider=new PvfResourceProvider(Path.Combine(folder,"Script.pvf"),Path.Combine(folder,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(Rows.Select(r=>r.Id).Concat(ExpertJobQuestTests.Ids));
        foreach(var row in Rows)
        {
            var q=catalog.Get(row.Id)!;Check.True(q.UnsupportedReason is null,$"{row.Id}: {q.UnsupportedReason}");
            Check.Equal(row.Seeking?LocalQuestKind.Seeking:LocalQuestKind.MeetNpc,q.Kind);
            Check.True(q.Required.Single().SequenceEqual(new[]{row.Previous}));Check.True(q.Data.SequenceEqual(row.Data));
            Check.True(q.Rewards.SequenceEqual(row.Rewards.Chunk(2).Select(pair=>new LocalQuestItemRequirement((uint)pair[0],(uint)pair[1]))));
            Check.Equal(0u,catalog.ExperienceReward(q,20));Check.Equal(0u,catalog.ExperienceReward(q,100));Check.Equal(0u,catalog.GoldReward(q,100));
        }
        return Task.CompletedTask;
    }
}
