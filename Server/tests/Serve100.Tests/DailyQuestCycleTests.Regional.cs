using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DailyQuestCycleTests
{
    private const string RegionalText="""
        [grade]
        `[auto daily mission]`
        [type]
        `[hunt monster]`
        [sub type]
        -1
        [level]
        40 45
        [int data]
        -4 6 -1 -1 100 -4 6 -1 -3 3
        [/int data]
        [dungeon info]
        40 -1 41 -1 42 -1 43 -1 141 -1 45 -1 46 -1
        [/dungeon info]
        [reward type]
        `[item]`
        [reward int data]
        10163959 15
        [/reward int data]
        """;

    private static Task RegionalGrammar()
    {
        var quest=LocalQuestCatalog.Parse(13031,RegionalText);
        Check.True(LocalDailyQuestRules.Supported(quest));
        Check.True(quest.Data.SequenceEqual(new[]{-4,6,-1,-1,100,-4,6,-1,-3,3}));
        Check.True(quest.DestinationDungeons.SequenceEqual(new[]{40,41,42,43,141,45,46}));
        foreach(string malformed in new[]{RegionalText.Replace("-4 6 -1 -1 100","-2 6 -1 -1 100"),
            RegionalText.Replace("-4 6 -1 -3 3","-4 7 -1 -3 3"),RegionalText.Replace("-4 6 -1 -3 3","-4 6 -1 -2 3")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(13031,malformed));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(13032,RegionalText));
        var harlem=LocalQuestCatalog.Parse(6117,HarlemText);
        Check.True(LocalDailyQuestRules.Supported(harlem));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6116,HarlemText));
        foreach(int kind in new[]{2,3})
            Check.True(!LocalDailyHuntQuestRules.Matches(quest,1,new("apc-or-object",40,LocalQuestDungeonEventKind.MonsterKilled,123,kind){MonsterType=3}));
        Check.True(!LocalDailyHuntQuestRules.Matches(quest,1,new("elite",40,LocalQuestDungeonEventKind.MonsterKilled,123){MonsterType=2}));
        Check.True(!LocalDailyHuntQuestRules.Matches(quest,0,new("other-region",50,LocalQuestDungeonEventKind.MonsterKilled,123){MonsterType=3}));
        return Task.CompletedTask;
    }

    private static Task RegionalActual()
    {
        ushort[] ids=[13031,13033,13036,13037,13040,13041,13044,13047,13050,13053,13056,6115,6117];
        string pvf=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(pvf,"Script.pvf"),Path.Combine(pvf,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare(ids);
        var templates=new LocalPvfItemTemplates(resources);
        templates.Prepare([10163959,10305787]);
        foreach(ushort id in ids)
        {
            var quest=catalog.Get(id)!;
            Check.True(quest.UnsupportedReason is null,$"Actual daily {id}: {quest.UnsupportedReason}");
            Check.True(LocalDailyQuestRules.Supported(quest),$"Actual daily {id} must use dated completion");
            Check.Equal(id==6117?10305787u:10163959u,quest.Rewards.Single().Template);
            Check.True(templates.Get(quest.Rewards.Single().Template) is not null);
        }
        return Task.CompletedTask;
    }

    private const string HarlemText="""
        [grade]
        `[daily mission]`
        [type]
        `[hunt monster]`
        [sub type]
        -1
        [level]
        90 10000
        [pre required quest]
        6030
        [/pre required quest]
        [int data]
        7322 -1 -3 1
        [/int data]
        [reward type]
        `[item]`
        [reward int data]
        10305787 90
        [/reward int data]
        """;

    private sealed class HuntExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;
    }

    private static async Task RegionalMySqlActual()
    {
        string pvf=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(pvf,"Script.pvf"),Path.Combine(pvf,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare([13031,6117,6030]);
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare([10163959,10305787]);
        await RegionalCycle(true,catalog,templates);
    }

    private static async Task RegionalCycle(bool mysql,LocalQuestCatalog? actual=null,LocalPvfItemTemplates? templates=null)
    {
        foreach(ushort id in new ushort[]{13031,6117})
        {
            var quest=actual?.Get(id)??LocalQuestCatalog.Parse(id,id==13031?RegionalText:HarlemText);
            Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"Actual daily must prepare");
            var predecessor=actual?.Get(6030)??LocalQuestCatalog.Parse(6030,LocalGameplayRulesTests.MeetNpc);
            var catalog=new LocalGameplayRulesTests.QuestCatalog(quest,predecessor);
            await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog)
                :await QuestCinematicTests.Fixture.Create("regional-daily-"+id,catalog:catalog);
            var c=f.Account.Selected!;
            await f.Save(c with {Level=quest.MinimumLevel,Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty with
                {Cleared=quest.Required.SelectMany(group=>group).Distinct().ToImmutableDictionary(key=>key,_=>(byte)1)}}});
            var reward=templates?.Get(quest.Rewards.Single().Template)??Item(quest.Rewards.Single().Template) with {StackLimit=999};
            var now=new DateTimeOffset(2026,11,19,5,59,59,TimeSpan.FromHours(8));
            var progression=new LocalGameplayRulesTests.ProgressionCatalog();
            var executor=new LocalQuestsExecutor(f.AssetsStore,catalog,progression,key=>key==reward.TemplateId?reward:null,
                new FoundationExecutor(),clock:()=>now);
            async Task Apply(SessionCommand command,LocalGameplayStatus expected)
            {
                var effect=await executor.ExecuteAsync(command,f.Context(),default);
                using var prepared=effect.Prepared;
                var result=(LocalGameplayOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
                Check.True(result.Result==expected,$"Daily {id} {command}: {result.Result}: {result.Reason}");
                if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;f.Replay=result.QuestReplay??f.Replay;}
            }
            var accept=new LocalQuestAcceptCommand(id);var complete=new LocalQuestCompleteCommand(id);
            await Apply(accept,LocalGameplayStatus.Accepted);
            await Apply(complete,LocalGameplayStatus.Rejected);
            await Apply(new LocalQuestTriggerCommand(id,0,1),LocalGameplayStatus.Rejected);
            void Remaining(params uint[] values)=>Check.True(f.Account.Selected!.Gameplay.Quests.Active[id].Remaining.SequenceEqual(values));
            if(id==13031)Remaining(100,3);else Remaining(1);

            LocalDungeonState Run(uint dungeon,params byte[] types)
            {
                var room=new LocalDungeonRoom(0,0,101,types.Select((type,index)=>new LocalDungeonMonster((uint)(10001+index),1,type)).ToImmutableArray());
                var definition=new LocalDungeonDefinition(dungeon,1,1,1,0,room)
                    {Rooms=[room],ResourceHash=new('D',64),UsesOrdinaryRewards=false};
                return new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,6,[dungeon],definition)
                    {Room=room,RunId=Guid.NewGuid(),RewardLevel=f.Account.Selected.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                        InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            }
            var combat=new LocalDungeonCombatExecutor(f.AssetsStore,catalog,progression,new HuntExperience(),new FoundationExecutor(),true);
            async Task<LocalDungeonState> Kill(LocalDungeonState run,int index,LocalDungeonCombatStatus expected=LocalDungeonCombatStatus.Accepted)
            {
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));
                byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);
                var context=f.Context();context=context with {Snapshot=context.Snapshot with
                    {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
                var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray()),context,default);
                using var prepared=effect.Prepared;
                var result=(LocalDungeonCombatOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
                Check.True(result.Result==expected,$"Daily {id} combat: {result.Result}: {result.Reason}");
                if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}
                return result.Run;
            }
            await Kill(Run(999,3),0);
            if(id==13031)Remaining(100,3);else Remaining(1);
            var run=Run(id==13031?40u:7322u,1,2,3,3,3);
            string before=await f.ReadFactsAsync();
            string trigger=mysql?"CREATE TRIGGER daily_kill_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='daily kill rollback'"
                :"CREATE TRIGGER daily_kill_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'daily kill rollback'); END;";
            if(mysql)await f.ExecuteMySqlAsync(trigger);else f.Sql(trigger);
            try{await Kill(run,0,LocalDungeonCombatStatus.Rejected);}
            finally{if(mysql)await f.ExecuteMySqlAsync("DROP TRIGGER daily_kill_rollback");else f.Sql("DROP TRIGGER daily_kill_rollback;");}
            Check.Equal(before,await f.ReadFactsAsync());
            run=await Kill(run,0);
            if(id==13031)Remaining(99,3);else Remaining(1);
            run=await Kill(run,1);
            if(id==13031)Remaining(98,3);else Remaining(1);
            run=await Kill(run,2);
            if(id==13031)Remaining(97,2);else Remaining(0);
            long revision=f.Assets.Revision;
            run=await Kill(run,2,LocalDungeonCombatStatus.Replay);
            Check.Equal(revision,f.Assets.Revision);
            if(id==13031)
            {
                run=await Kill(run,3);run=await Kill(run,4);Remaining(95,0);
                run=Run(41,Enumerable.Repeat((byte)1,95).ToArray());
                for(int i=0;i<95;i++)run=await Kill(run,i);
                Remaining(0,0);
            }
            await Apply(complete,LocalGameplayStatus.Completed);
            var item=f.Assets.Items.Single(row=>row.Template.TemplateId==reward.TemplateId);Guid uid=item.InstanceId;
            Check.Equal(quest.Rewards.Single().Count,item.Count);
            string receiptKey=$"quest-daily:{id}:20261118";
            var receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts[receiptKey].Result)!;
            Check.Equal(20261118L,receipt.DailyDay);
            before=await f.ReadFactsAsync();await Apply(complete,LocalGameplayStatus.Completed);
            Check.Equal(before,await f.ReadFactsAsync());
            var stale=f.Context();await f.Reconnect(Guid.NewGuid());
            Check.Equal(uid,f.Assets.Items.Single(row=>row.Template.TemplateId==reward.TemplateId).InstanceId);
            await Apply(complete,LocalGameplayStatus.Completed);
            Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)(await executor.ExecuteAsync(complete,stale,default)).Outcome!).Result);
            now=now.AddSeconds(1);
            await Apply(new LocalDailyQuestRefreshCommand(),LocalGameplayStatus.Initialized);
            Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(id));
            await Apply(accept,LocalGameplayStatus.Accepted);
            if(id==13031)Remaining(100,3);else Remaining(1);
            Check.Equal(quest.Rewards.Single().Count,f.Assets.Items.Single(row=>row.Template.TemplateId==reward.TemplateId).Count);
        }
    }
}
