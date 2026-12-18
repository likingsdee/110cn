using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ThirdAwakeningFlowTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Third awakening scroll subtype keeps exact prerequisites reward and refusal boundaries",ScrollResource);
        yield return("Third awakening retired upper stage rejects fresh acceptance and preserves matching active objectives",LegacyUpperAcceptance);
        yield return("Third awakening scroll and four steps SQLite projection materials battle rollback replay skills and reconnect",Lifecycle);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Third awakening actual PVF earlier story eligibility scroll prerequisites four steps skills and episode routes",ActualResources);}
    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        ushort[] storyIds=[3357,3362,3367,3372,3377,3382,3387,3392,3398,3403,3408,3413,3418];
        var quests=new LocalQuestCatalog(resources);quests.Prepare(storyIds.Concat(new ushort[]{3356,3368,12301,12313,6413,6420,6421,6422,6423}));
        foreach(ushort id in new ushort[]{12301,12313,6420,6421,6422,6423})
            Check.True(quests.Get(id) is {UnsupportedReason:null},$"Actual quest{id}: {quests.Get(id)?.UnsupportedReason}");
        var scroll=quests.Get(12313)!;Check.Equal(1,scroll.Subtype);Check.Equal((ushort)6413,scroll.CascadeClear.Single());
        Check.Equal(new LocalQuestItemRequirement(10313702,1),scroll.Rewards.Single());
        var items=new LocalPvfItemTemplates(resources);items.Prepare([10313702]);
        Check.True(items.Get(10313702) is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232});
        var c=new LocalCharacter(1,0,"THIRD",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),22,4,657,242,5,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=0x21}}};
        var index=resources.ReadIndex("quest",1024*1024);
        foreach(ushort id in storyIds)
        {
            var story=quests.Get(id)!;Check.True(story.UnsupportedReason is null);Check.True(story.AwakeningAward is null);
            string raw=resources.ReadText(index.Entries[id],1024*1024);
            var changed=LocalQuestCatalog.Parse(id,raw.Replace("53546","53547"));
            var past=LocalQuestCatalog.ParsePast(id,raw)!;var ticket=LocalQuestCatalog.ParseTicket(id,raw);
            foreach(var target in story.Targets.Where(t=>t.Grow>0&&t.Awakening==1))
            foreach(int stage in new[]{1,2,3})
            {
                var actor=c with {Job=(byte)target.Job,Gameplay=c.Gameplay with
                    {Progression=c.Gameplay.Progression with {GrowType=(byte)(target.Grow|(stage<<4))},
                     Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3356,1)}}};
                Check.True(LocalQuestsRules.AcceptanceIssue(actor,story,quests) is null);
                Check.True(ticket.Targets.Any(t=>t.Matches(actor)));
                Check.Equal(actor.Gameplay.Progression.GrowType,LocalQuestsRules.MarkCompleted(actor,story).Gameplay.Progression.GrowType);
                Check.Equal((byte)1,LocalPastQuestsRules.Complete(actor,[past],default).Gameplay.Quests.Cleared[id]);
                if(stage>1)Check.True(LocalQuestsRules.AcceptanceIssue(actor,changed,quests) is not null);
                var missing=actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}};
                Check.True(LocalQuestsRules.AcceptanceIssue(missing,story,quests) is not null);
                var collision=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                    {Cleared=actor.Gameplay.Quests.Cleared.Add(story.Collisions.First(),1)}}};
                Check.True(LocalQuestsRules.AcceptanceIssue(collision,story,quests) is not null);
                var unawakened=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {GrowType=(byte)target.Grow}}};
                Check.True(LocalQuestsRules.AcceptanceIssue(unawakened,story,quests) is not null);
            }
        }
        var olderAward=quests.Get(3368)!;
        Check.True(LocalQuestAdvancement.AcceptanceIssue(c,olderAward) is not null);
        Check.True(LocalQuestsRules.AcceptanceIssue(c,scroll,quests) is not null);
        c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12301,1)}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(c,scroll,quests) is null);
        c=LocalQuestsRules.MarkCompleted(c,scroll);
        var skills=new LocalSkillCatalog(resources);skills.Prepare([0]);
        foreach(ushort id in new ushort[]{6420,6421,6422,6423})
        {
            var quest=quests.Get(id)!;Check.True(LocalQuestsRules.AcceptanceIssue(c,quest,quests) is null);
            if(id==6420)Check.Equal(new LocalQuestItemRequirement(10313702,1),quest.Materials.Single());
            if(id==6422){Check.Equal(100000442,quest.Data.Single());Check.True(quest.DestinationDungeons.Contains(100000194));}
            c=LocalQuestsRules.MarkCompleted(c,quest);
        }
        Check.Equal((byte)0x31,c.Gameplay.Progression.GrowType);
        c=c with {Gameplay=LocalSkillsRules.Advance(0,100,c.Gameplay,0x31,skills)};
        Check.True(c.Gameplay.Skills.Any(s=>s.Id==112&&s.Level>=1));
        foreach(ushort id in new ushort[]{112,113,114})
        {var skill=skills.Get(0,id)!;Check.True(skill.Available(c.Gameplay));Check.True(skill.Cap(100,0x31)>0);Check.Equal(id!=112,skill.Active);}
        var towns=new LocalTownRoutes(resources);towns.Prepare();TownEpisodeTests.Actual(towns);
        return Task.CompletedTask;
    }
    private static string Resource(ushort id,string type,string data,ushort previous,string reward="[item]",string amount="0 0")=>$"""
        [grade]
        `[achievement]`
        [type]
        `[{type}]`
        [sub type]
        {(id==12313?1:-1)}
        [int data]
        {data}
        [/int data]
        [npc index]
        {(id==12313?100000263:100000338)}
        [level]
        100 10000
        [job]
        `[all]`
        [grow type]
        -1
        [job change quest]
        4
        [pre required quest]
        {previous}
        [/pre required quest]
        [target character]
        `[swordman]` 1 2
        [/target character]
        [reward type]
        `{reward}`
        [reward int data]
        {amount}
        [/reward int data]
        """;
    private static string ScrollText=>Resource(12313,"meet npc","100000263",12301,amount:"10313702 1")+"\n[casecade clear]\n6413\n[/casecade clear]\n";
    private static LocalQuestDefinition[] Definitions()=>[
        LocalQuestCatalog.Parse(12301,Resource(12301,"clear map","100001118",12167)),
        LocalQuestCatalog.Parse(12313,ScrollText),
        LocalQuestCatalog.Parse(6420,Resource(6420,"seek n meet npc","10313702 1 100000338",6413)+"\n[pre required quest]\n12313\n[/pre required quest]\n"),
        LocalQuestCatalog.Parse(6421,Resource(6421,"meet npc","100000338",6420)),
        LocalQuestCatalog.Parse(6422,Resource(6422,"clear map","100000442",6421)+"\n[dungeon info]\n100000194 -1\n[/dungeon info]\n"),
        LocalQuestCatalog.Parse(6423,Resource(6423,"meet npc","100000338",6422,"[awakening type]","3")+"\n[check skill on clear]\n0 319 `maximum refund`\n[/check skill on clear]\n")];
    private static Task LegacyUpperAcceptance()
    {
        var q=Definitions()[0] with {Id=6413,LegacyUpperAwakening=true,Required=[[6412]],Collisions=[12313],CanAbandon=false};
        var quests=new LocalGameplayRulesTests.QuestCatalog(q);
        var c=new LocalCharacter(1,0,"LEGACY",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=0x21}}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        Check.True(LocalQuestsRules.AcceptanceIssue(c,q,quests) is not null,"Missing retired predecessors must not open fresh6413 acceptance");
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(c,assets,q,quests));
        var active=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.Add(q.Id,new(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(active,q,quests) is null);
        Check.True(ReferenceEquals(active,LocalQuestsRules.Accept(active,assets,q,quests)));
        Check.True(LocalQuestsRules.IsCurrentDungeonCandidate(active,q,quests));
        Check.Equal(1u,LocalQuestsRules.Remaining(active,assets,q,quests));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Abandon(active,q.Id,quests));
        var wrong=active with {Gameplay=active.Gameplay with {Quests=active.Gameplay.Quests with
            {Active=active.Gameplay.Quests.Active.SetItem(q.Id,active.Gameplay.Quests.Active[q.Id] with {ObjectiveHash=new('F',64)})}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(wrong,q,quests) is not null);
        Check.True(!LocalQuestsRules.IsCurrentDungeonCandidate(wrong,q,quests));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(wrong,assets,q,quests));
        return Task.CompletedTask;
    }
    private static Task ScrollResource()
    {
        var q=LocalQuestCatalog.Parse(12313,ScrollText);
        Check.Equal(1,q.Subtype);Check.Equal(LocalQuestKind.MeetNpc,q.Kind);
        Check.True(q.Required.Single().SequenceEqual(new ushort[]{12301}));Check.Equal((ushort)6413,q.CascadeClear.Single());
        Check.Equal(new LocalQuestItemRequirement(10313702,1),q.Rewards.Single());
        foreach(string changed in new[]{ScrollText.Replace("100000263","100000264"),ScrollText.Replace("10313702 1","10313702 2"),
            ScrollText.Replace("12301","12302"),ScrollText.Replace("6413","6414"),ScrollText.Replace("100 10000","95 10000"),
            ScrollText.Replace("[job change quest]\n4","[job change quest]\n3"),ScrollText.Replace("[sub type]\n1","[sub type]\n2")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12313,changed));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12314,ScrollText));
        return Task.CompletedTask;
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte grow)=>grow==0x31?[new(112,1)]:[];
        public LocalSkillDefinition? Get(byte job,ushort id)
        {
            if(job!=0||id is not (112 or 113 or 114 or 319))return null;
            int[] caps=new int[18];caps[id==319?4:5]=30;
            return new(id,id is 113 or 114,id==114?100:95,0,[30],[0],[],[],caps.ToImmutableArray(),[10],[],0,"SYNTHETIC")
                {ThirdAwakeningRequirements=ImmutableDictionary<int,bool>.Empty.Add(2,id!=319)};
        }
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint a,uint b,uint c,decimal d)=>0;}
    private static async Task Lifecycle()
    {
        var quests=new LocalGameplayRulesTests.QuestCatalog(Definitions()){Award=0};
        var f=await QuestCinematicTests.Fixture.Create("THIRD-FLOW",catalog:quests);var skills=new Skills();
        var c=f.Account.Selected!;
        await f.Save(c with {Level=100,Gameplay=c.Gameplay with {Skills=[new(319,2,1)],DuelSkills=new([new(319,1,13)],200,9),
            Progression=c.Gameplay.Progression with {GrowType=0x21,Sp=100}}});
        var scroll=new LocalItemTemplate(10313702,LocalItemKind.Stackable,177,232,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64));
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==10313702?scroll:null,new FoundationExecutor(),skills:skills);
        LocalDungeonState run=LocalDungeonState.Empty;
        CommandContext Context()=>f.Context() with {Snapshot=f.Context().Snapshot with {Modules=f.Context().Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
        async Task Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await executor.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var actual=prepared?.Success??effect;Check.True(prepared?.Commit() is null);
            var outcome=(LocalGameplayOutcome)actual.Outcome!;Check.True(expected==outcome.Result,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
        }
        void Visible(params ushort[] ids)=>Check.Bytes(LocalQuestsPackets.Available(100,ids),
            LocalQuestsModule.ProjectionPackets(f.Account.Selected!,f.Assets,quests).Single(p=>p.Opcode==21).Body);
        uint Scrolls()=>LocalItemRules.All(f.Assets).Where(r=>r.Template.TemplateId==10313702).Aggregate(0u,(n,r)=>n+r.Count);
        void Failure(bool enabled)=>f.Sql(enabled?"CREATE TRIGGER fail_third BEFORE UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'third rollback'); END":"DROP TRIGGER fail_third");
        Visible();await Apply(new LocalQuestAcceptCommand(6420),LocalGameplayStatus.Rejected);
        await Apply(new LocalQuestAcceptCommand(12313),LocalGameplayStatus.Rejected);
        // Prior mainline story is the fixture boundary, not a production bypass.
        c=f.Account.Selected!;await f.Save(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12301,1)}}});
        Visible(12313);await Apply(new LocalQuestAcceptCommand(12313),LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestCompleteCommand(12313),LocalGameplayStatus.Rejected);
        await Apply(new LocalQuestTriggerCommand(12313,0,0),LocalGameplayStatus.Progressed);
        string before=f.Facts();Failure(true);await Apply(new LocalQuestCompleteCommand(12313),LocalGameplayStatus.PersistenceFailure);Failure(false);
        Check.Equal(before,f.Facts());Check.Equal(0u,Scrolls());
        await Apply(new LocalQuestCompleteCommand(12313),LocalGameplayStatus.Completed);Check.Equal(1u,Scrolls());
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[6413]);Visible(6420);
        before=f.Facts();await Apply(new LocalQuestCompleteCommand(12313),LocalGameplayStatus.Completed);Check.Equal(before,f.Facts());
        await f.Reconnect(Guid.NewGuid());Visible(6420);
        await Apply(new LocalQuestAcceptCommand(6420),LocalGameplayStatus.Accepted);
        await f.Position(82,0,383,240);
        await Apply(new LocalQuestTriggerCommand(6420,0x20,0),LocalGameplayStatus.Progressed);
        before=f.Facts();Failure(true);await Apply(new LocalQuestCompleteCommand(6420),LocalGameplayStatus.PersistenceFailure);Failure(false);Check.Equal(before,f.Facts());
        await Apply(new LocalQuestCompleteCommand(6420),LocalGameplayStatus.Completed);Check.Equal(0u,Scrolls());Visible(6421);
        await Apply(new LocalQuestAcceptCommand(6421),LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestTriggerCommand(6421,0,0),LocalGameplayStatus.Progressed);
        await Apply(new LocalQuestCompleteCommand(6421),LocalGameplayStatus.Completed);Visible(6422);
        await Apply(new LocalQuestAcceptCommand(6422),LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestTriggerCommand(6422,0,0),LocalGameplayStatus.Rejected);
        await Apply(new LocalQuestCompleteCommand(6422),LocalGameplayStatus.Rejected);
        var room=new LocalDungeonRoom(1,0,100000355,[new(107009972,100,3){Dummy=true},new(25437,95,0){AiScriptIndex=0},
            new(5449,95,0){AiScriptIndex=1},new(10456,95,0){AiScriptIndex=2}]){MapAliases=ImmutableHashSet.Create(100000442u)};
        var dungeon=new LocalDungeonDefinition(100000194,95,0,1,0,room){Rooms=[room],ResourceHash=new('D',64),
            QuestConnections=ImmutableHashSet.Create((ushort)6422),DisableDrops=true,UsesOrdinaryRewards=false};
        run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,186,[100000194],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        var combat=new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        async Task Death(ushort actor,bool terminal,bool allowed)
        {
            byte[] body=new byte[terminal?74:88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);body[30]=terminal?(byte)0:(byte)1;
            var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray()),Context(),default);
            using var prepared=effect.Prepared;
            if(!allowed){Check.True(prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)effect.Outcome!).Result);return;}
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var outcome=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;f.Account=outcome.Account;f.Assets=outcome.Assets!;run=outcome.Run;
        }
        for(ushort actor=403;actor<=405;actor++){await Death(402,true,false);await Death(actor,false,true);}
        await Death(402,true,true);Check.True(run.DungeonCleared);
        await f.Reconnect(Guid.NewGuid());run=LocalDungeonState.Empty;
        await Apply(new LocalQuestCompleteCommand(6422),LocalGameplayStatus.Completed);Visible(6423);
        await Apply(new LocalQuestAcceptCommand(6423),LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestTriggerCommand(6423,0,0),LocalGameplayStatus.Progressed);
        before=f.Facts();Failure(true);await Apply(new LocalQuestCompleteCommand(6423),LocalGameplayStatus.PersistenceFailure);Failure(false);Check.Equal(before,f.Facts());
        var stale=Context();await Apply(new LocalQuestCompleteCommand(6423),LocalGameplayStatus.Completed);
        c=f.Account.Selected!;Check.Equal((byte)0x31,c.Gameplay.Progression.GrowType);Check.Equal((ushort)120,c.Gameplay.Progression.Sp);
        Check.Equal((ushort)210,c.Gameplay.DuelSkills!.Sp);Check.True(c.Gameplay.Skills.Any(s=>s.Id==112));Check.True(c.Gameplay.DuelSkills.Skills.Any(s=>s.Id==112));
        Check.True(!c.Gameplay.Skills.Any(s=>s.Id==319));Visible();
        var trained=LocalSkillsRules.Train(0,100,c.Gameplay,new(0,0,[new(113,1,false),new(114,1,false)]),skills);Check.Equal((ushort)100,trained.Sp);
        before=f.Facts();await Apply(new LocalQuestCompleteCommand(6423),LocalGameplayStatus.Completed);Check.Equal(before,f.Facts());
        await f.Reconnect(Guid.NewGuid());Check.Equal((byte)0x31,f.Account.Selected!.Gameplay.Progression.GrowType);Check.Equal(before,f.Facts());
        var expired=await executor.ExecuteAsync(new LocalQuestCompleteCommand(6423),stale,default);Check.True(expired.Prepared is null);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);
    }
}
