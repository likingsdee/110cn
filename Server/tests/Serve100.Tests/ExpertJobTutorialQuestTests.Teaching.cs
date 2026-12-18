using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    internal static readonly Row[] TeachingRows=[new(11009,1,11019,false,[1,0,1],[0,0]),
        new(11015,2,11014,false,[1,0,1],[0,0]),new(10021,3,10020,false,[-2,-1,-1],[0,0]),new(11018,4,11017,false,[1,0,1],[0,0])];
    internal static string TeachingText(Row row)=>Text(row).Replace("[meet npc]",row.Job==3?"[self disjoint item]":"[custom quest]")
        .Replace("[sub type]\n-1","[sub type]\n"+(row.Job==3?"0":"1"));
    private static Task TeachingGrammar()
    {
        var baseCatalog=new Catalog();
        foreach(var row in TeachingRows)
        {
            string text=TeachingText(row);var q=LocalQuestCatalog.Parse(row.Id,text);
            Check.Equal("ExpertTutorial",q.Kind.ToString());Check.Equal(row.Job,q.ExpertTutorialJob);
            Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),q.Hash);
            Check.True(q.Data.SequenceEqual(row.Data));Check.True(q.Rewards.IsEmpty);
            var character=TownRouteCatalogTests.Character(100,row.Previous) with {Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,ExpertJob=new(row.Job,1,0,300,ImmutableHashSet<uint>.Empty),
                    Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(row.Previous,1)}}};
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,character.Id,character.Revision,[]);
            character=LocalQuestsRules.Accept(character,assets,q,baseCatalog);
            Check.Equal(1U,LocalQuestsRules.Remaining(character,assets,q,baseCatalog));
            foreach(byte trigger in new byte[]{0,1,0x10})
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(character,assets,q,trigger,0,baseCatalog));
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(character,assets,q,0,1,baseCatalog));
            foreach(string invalid in new[]{text.Replace("[int data]\n"+string.Join(' ',row.Data),"[int data]\n1 0 2"),
                text.Replace("[sub type]\n"+(row.Job==3?"0":"1"),"[sub type]\n-1"),text+"\n[job change quest]\n20"})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(row.Id,invalid));
        }
        return Task.CompletedTask;
    }
    private static Task ActualTeachingResources()
    {
        string folder=Path.Combine(Program.Root,"Data/Pvf");
        using var provider=new PvfResourceProvider(Path.Combine(folder,"Script.pvf"),Path.Combine(folder,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(TeachingRows.Select(r=>r.Id).Concat(Rows.Select(r=>r.Id)).Concat(ExpertJobQuestTests.Ids));
        foreach(var row in TeachingRows)
        {
            var q=catalog.Get(row.Id)!;Check.True(q.UnsupportedReason is null,$"{row.Id}: {q.UnsupportedReason}");
            Check.Equal(row.Job,q.ExpertTutorialJob);Check.Equal("ExpertTutorial",q.Kind.ToString());
            Check.True(q.Data.SequenceEqual(row.Data));Check.True(q.Required.Single().SequenceEqual(new[]{row.Previous}));
            Check.True(q.Rewards.IsEmpty);Check.Equal(0u,catalog.ExperienceReward(q,20));Check.Equal(0u,catalog.ExperienceReward(q,100));
            Check.True(catalog.GoldReward(q,20)>0,"Explicit native zero gold source uses the existing level table");
            Check.Equal(922u,catalog.GoldReward(q,20));Check.Equal(922u,catalog.GoldReward(q,100));
        }
        return Task.CompletedTask;
    }
    private sealed class TeachingCatalog(ILocalExpertJobCatalog inner,LocalQuestDefinition quest):ILocalExpertJobCatalog,ILocalExpertJobTutorialCatalog
    {
        internal byte? Chance;
        public LocalQuestDefinition? FindTutorial(ushort id)=>id==quest.Id?quest:null;
        public LocalExpertJobDefinition? FindJob(byte id)
        {
            var definition=inner.FindJob(id);
            return definition is null||Chance is null?definition:definition with {CompoundRates=definition.CompoundRates.Select(row=>row with {SuccessPercent=Chance.Value}).ToImmutableArray()};
        }
        public LocalExpertJobRecipe? FindRecipe(uint id)=>inner.FindRecipe(id);
        public LocalExpertJobRecipe? FindRecipe(byte job,uint id)=>inner.FindRecipe(job,id);
        public LocalExpertJobCard? FindCard(uint id)=>inner.FindCard(id);
    }
    private static Task TeachingOperations()
    {
        var(a,b,catalog)=ExpertJobOperationTests.Fixture();var q=LocalQuestCatalog.Parse(11015,TeachingText(TeachingRows.Single(row=>row.Job==2)));
        var character=a.Selected! with {Gameplay=a.Selected!.Gameplay with {Quests=LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(q.Id,LocalQuestsRules.InitialActive(q))}}};
        a=a with {Selected=character,Characters=[character]};var directory=new TeachingCatalog(catalog,q){Chance=0};
        LocalExpertJobPlan Plan(int seed,ushort count=1)=>LocalExpertJobOperations.Plan(a,b,new(55,LocalExpertJobOperation.Craft,ExpertJobOperationTests.Book,count),directory,
            new ExpertJobOperationTests.Templates(),ExpertJobOperationTests.Equipment,new ExpertJobOperationTests.Commerce(),seed,ExpertJobOperationTests.Now);
        var failed=Plan(1);Check.Equal((ushort)0,failed.Result.Successes);Check.True(failed.Result.Tutorial is null);
        Check.Equal(1u,failed.Character.Gameplay.Quests.Active[q.Id].Remaining[0]);
        Check.Equal(8u,failed.Assets.Items.Single(item=>item.Template.TemplateId==ExpertJobOperationTests.Material).Count);
        directory.Chance=50;var mixed=Enumerable.Range(0,100).Select(seed=>Plan(seed,4)).First(plan=>plan.Result.Successes is >0 and <4);
        Check.True(mixed.Result.Failures>0);Check.Equal(0u,mixed.Character.Gameplay.Quests.Active[q.Id].Remaining[0]);
        Check.True(mixed.Result.Tutorial is not null);LocalExpertJobOperations.ValidatePlan(a,b,mixed);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobOperations.ValidatePlan(a,b,mixed with {Result=mixed.Result with {Tutorial=mixed.Result.Tutorial! with {GiveUpCount=9}}}));
        foreach(var operation in new[]{LocalExpertJobOperation.Learn,LocalExpertJobOperation.Extract,LocalExpertJobOperation.Repair,LocalExpertJobOperation.Upgrade})
            Check.Equal(character,LocalExpertJobTutorialRules.Advance(character,directory,operation,new(1,0,[]),"unrelated").Character);
        var ench=character with {Gameplay=character.Gameplay with {ExpertJob=character.Gameplay.ExpertJob! with {Job=1},Quests=LocalQuestState.Empty}};
        Check.Equal(ench,LocalExpertJobTutorialRules.Advance(ench,directory,LocalExpertJobOperation.Craft,new(1,0,[]),"bead").Character);
        return Task.CompletedTask;
    }
}
