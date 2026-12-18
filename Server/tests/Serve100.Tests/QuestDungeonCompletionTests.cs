using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic combat reports and isolated MySQL schemas.
internal static partial class QuestDungeonCompletionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield break;}
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Ordered terminal town hand-in retains its dungeon source before the parent claim",()=>SeparateTownTerminal(false));
        yield return("Ordered terminal legacy town claim recovers only from earlier verified room facts",()=>SeparateTownTerminal(true));
        yield return("Quest3145 and3198 weapon acquisition preserves pinned skill permissions and rejects malformed templates",RewardWeaponPermissions);
        foreach(var test in MixedCases())yield return test;
        yield return("Dungeon mainline acceptance preserves prerequisites scene fences and initial objectives across reconnect",MainlineAcceptance);
        yield return("Real TCP dungeon mainline accept31 projects once and rejects completion in the previous maze",MainlineAcceptanceTcp);
        yield return("Quest dungeon completion enforces loaded living current owner and saved objective evidence",Eligibility);
        yield return("Dungeon NPC material hand-in admits only a connected parentless epic seek-and-meet goal and debits materials once",DungeonNpcHandIn);
        yield return("Quest completed dungeon callback is read-only and settlement permits exact permanent claim replay",ClaimAndReplay);
        yield return("Quest dungeon claim disposal SQL rollback capacity and reconnect preserve one complete reward",TransactionFailures);
        yield return("Real TCP quest reward capacity returns native visible error in town and dungeon without mutation",CapacityFeedbackTcp);
        yield return("Quest3212 spice acquisition validates resource and commits one reward with rollback and replay",SpiceReward);
        yield return("Real TCP unsupported quest reward returns explicit local feedback without mutation",UnsupportedRewardTcp);
        yield return("Quest dungeon committed claim with lost COMMIT result retires owner and restores receipt once",UnknownCommit);
        yield return("Ordered dungeon children confirm permanent passive death and accept late clear objectives across runs",OrderedChildren);
        yield return("Dungeon ending cinematic boss death advances its hunt objective and confirms only the committed death",EndingCinematicHunt);
        yield return("Native last-child parent claim commits both flags receipts reward and growth atomically",ParentTransaction);
        yield return("Real TCP ordered child31 passive39 native33 and parent34 preserve receipt-backed completion and replay suppression",OrderedTcp);
        yield return("Quest companion death remains a valid town terminal source after reconnect and rejects attribution tampering",()=>TownClaim(true));
        yield return("Real TCP cross-room companion C39 commits NOTI38 and leaves the cleared room navigable",()=>OrderedTcp(true));
    }
    private static LocalItemTemplate Reward=>new(123,LocalItemKind.Stackable,65,65,ushort.MaxValue,1,0,1,1,new('A',64));
    private static LocalQuestDefinition Objective=>LocalQuestCatalog.Parse(3145,LocalGameplayRulesTests.MeetNpc
        .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)
        +"[dungeon info]\n3 -1\n[/dungeon info]\n[reward type]\n`[item]`\n[reward int data]\n123 1\n[/reward int data]\n");
    private static LocalQuestDefinition Parent=>Objective with {Id=3146,Kind=LocalQuestKind.QuestClear,Subtype=2,
        Data=[3157,3054],Children=[3157,3054],Hash=new('B',64),DestinationDungeons=[3]};
    private static LocalQuestDefinition Passive=>Objective with {Id=3157,Kind=LocalQuestKind.HuntEnemy,Subtype=-1,
        Data=[3,-1,13099,3,1],Parent=3146,Hash=new('C',64),Children=[],Rewards=[],RewardRows=[],DestinationDungeons=[3]};
    private static LocalQuestDefinition Terminal=>Objective with {Id=3054,Data=[76136],Parent=3146,Hash=new('D',64),Children=[],Rewards=[],RewardRows=[]};
    private sealed class ChainCatalog : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All=>[Parent,Passive,Terminal];
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>quest.Id==Parent.Id?250U:0U;
    }
    private static LocalGameplayOutcome Outcome(CommandEffect effect)=>(LocalGameplayOutcome)effect.Outcome!;
    private static LocalGameplayOutcome Commit(CommandEffect effect)
    {
        using var prepared=effect.Prepared;
        var publication=prepared?.Success??effect;
        Check.True(prepared?.Commit() is null);
        return Outcome(publication);
    }
    private static void Rejected(CommandEffect effect,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
    {Check.True(effect.Prepared is null);Check.Equal(status,Outcome(effect).Result);Check.True(!Outcome(effect).Apply);}
    private static async Task Sql(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync();
    }
    private static async Task Eligibility()
    {
        await using var f=await Fixture.Create("eligibility");
        Rejected(await f.Execute(new LocalQuestTriggerCommand(3145,0,0)));
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3145].Remaining[0]);
        await f.Kill();long revision=f.Account.Selected!.Revision;
        var account=f.Account;var run=f.Run;var character=account.Selected!;
        foreach(var invalid in new[]
        {
            run with {Phase=LocalDungeonPhase.Loading},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
            run with {RunId=Guid.Empty},run with {Definition=null},run with {Room=null},
            run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1},run with {CharacterId=2},
            run with {Death=new(0,0,0,Stopwatch.GetTimestamp(),"synthetic-player-death")}
        })
        {
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(run:invalid),default));
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(run:invalid),default));
        }
        foreach(var invalid in new[]
        {
            account with {Phase=LocalEntryPhase.TownLoading},
            account with {Selected=character with {Gameplay=character.Gameplay with {Initialized=false}}},
            account with {Selected=character with {Gameplay=character.Gameplay with
                {Progression=character.Gameplay.Progression with {Hp=0}}}}
        })
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(account:invalid),default));
        var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,character.Id,run.RunId);
        foreach(var command in new SessionCommand[] {new LocalQuestTriggerCommand(3145,0,0),new LocalQuestCompleteCommand(3145)})
        {
            Rejected(await f.Executor().ExecuteAsync(command,f.Context(recovery:recovery),default));
            Rejected(await f.Executor().ExecuteAsync(command,f.Context(run:LocalDungeonState.Empty,recovery:recovery),default));
        }
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(session:Guid.NewGuid()),default),LocalGameplayStatus.LeaseLost);
        foreach(var command in new SessionCommand[]
        {
            new LocalQuestAcceptCommand(3145),new LocalQuestAbandonCommand(3145),
            new LocalQuestTriggerCommand(3145,0,1),new LocalQuestTriggerCommand(3145,0x20,0),
            new LocalQuestTriggerCommand(3150,0,0),new LocalQuestCompleteCommand(3150)
        })Rejected(await f.Execute(command));
        foreach(var invalid in new[]
        {
            Objective with {Materials=[new(123,1)]},Objective with {AwakeningAward=new(0,1)},
            Objective with {Data=[76127]},Objective with {DestinationDungeons=[4]},
            Objective with {Kind=LocalQuestKind.HuntMonster,Data=[4,-1,1,1]},
            Objective with {Kind=LocalQuestKind.HuntEnemy,Data=[4,-1,1,1,1]},
            Objective with {Kind=LocalQuestKind.ClearCondition,Subtype=6,Data=[4,-1]}
        })
        {
            Rejected(await f.Executor(invalid).ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(),default));
            Rejected(await f.Executor(invalid).ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(),default));
        }
        var active=character.Gameplay.Quests.Active[3145];
        foreach(var invalid in new[]
        {
            active with {ObjectiveHash="changed"},active with {Remaining=[1]},active with {Remaining=[]},
            active with {Receipts=ImmutableHashSet<string>.Empty},active with {Receipts=ImmutableHashSet.Create(" ")},
            active with {Receipts=ImmutableHashSet.Create(new string('x',257))},
            active with {Receipts=ImmutableHashSet.Create("arbitrary-client-progress")},
            active with {Receipts=ImmutableHashSet.Create($"dungeon-room-clear:{Guid.NewGuid():N}:1:0:0:76126")},
            active with {Receipts=ImmutableHashSet.Create($"dungeon-death:{run.RunId:N}:")}
        })
        {
            var selected=character with {Gameplay=character.Gameplay with
                {Quests=character.Gameplay.Quests with {Active=character.Gameplay.Quests.Active.SetItem(3145,invalid)}}};
            var context=f.Context(account:account with {Selected=selected});
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),context,default));
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),context,default));
        }
        var durable=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var assets=await f.Store.ReadAssetsAsync(durable,default);
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal(25UL,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3145].Remaining[0]);
        Check.True(assets.Items.IsEmpty);Check.True(!assets.Receipts.ContainsKey("quest:3145"));
    }
    // 3634「民兵队长贺加斯」: a map-scripted dungeon NPC hands in materials for a
    // parentless epic seek-and-meet quest. The maze definition must declare that
    // quest in QuestConnections; the completion transaction debits the materials.
    private static async Task DungeonNpcHandIn()
    {
        await using var f=await Fixture.Create("npchand");
        var quest=LocalQuestCatalog.Parse(3634,LocalGameplayRulesTests.MeetNpc
            .Replace("`[normal]`","`[epic]`",StringComparison.Ordinal)
            .Replace("`[meet npc]`","`[seek n meet npc]`",StringComparison.Ordinal)
            .Replace("[int data]\n100\n[/int data]","[int data]\n123 1 100\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n3 -1\n[/dungeon info]\n");
        Check.True(quest is {Kind:LocalQuestKind.SeekAndMeetNpc,Parent:0,Grade:"epic"});
        Check.Equal(123U,quest.Materials.Single().Template);
        f.Run=f.Run with {Definition=f.Run.Definition! with {QuestConnections=ImmutableHashSet.Create((ushort)3634)}};
        // The scripted NPC is outside the spawn list: only the maze that connects
        // the quest owns its hand-in, and the destination dungeon must still match.
        LocalQuestsRules.RequireDungeonObjective(quest,f.Run);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest,
            f.Run with {Definition=f.Run.Definition! with {QuestConnections=[]}}));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest,
            f.Run with {Definition=f.Run.Definition! with {Id=4}}));
        foreach(var narrowed in new[]{quest with {Parent=3150},quest with {Grade="normal"},
            quest with {Kind=LocalQuestKind.Seeking}})
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(narrowed,f.Run));
        // Accept in the current ready run, then require both the held material and
        // the confirmed NPC callback before the completion transaction may debit it.
        var clean=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,clean,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(3634))));
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3634)));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3634,0x20,0),
            f.Context(run:f.Run with {Definition=f.Run.Definition! with {QuestConnections=[]}}),default));
        var material=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[new(Reward,1,new(0,0))],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,material,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,
            f.Assets,quest,f.Catalog,f.Run,f.Account));
        f.Adopt(Commit(await f.Execute(new LocalQuestTriggerCommand(3634,0x20,0))));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3634),
            f.Context(run:f.Run with {Definition=f.Run.Definition! with {QuestConnections=[]}}),default));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3634))));
        Check.True(f.Assets.Items.IsEmpty);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3634]);
        Check.Equal(f.Run.RunId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(
            f.Assets.Receipts["quest:3634"].Result)!.DungeonRunId);
        var replay=await f.Execute(new LocalQuestCompleteCommand(3634));
        Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,Outcome(replay).Result);
    }
    private static async Task ClaimAndReplay()
    {
        await using var f=await Fixture.Create("claim");await f.Kill();
        var account=f.Account;long beforeRevision=account.Selected!.Revision;
        var callback=await f.Execute(new LocalQuestTriggerCommand(3145,0,0));
        Check.True(callback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(callback).Result);
        Check.Equal(0U,Outcome(callback).Remaining);Check.True(ReferenceEquals(account,Outcome(callback).Account));
        Check.Equal(beforeRevision,Outcome(callback).Account.Selected!.Revision);
        // Completion is a durable objective fact, so moving to another loaded
        // room does not reinterpret its already-cleared map or require a maze hint.
        var nextRoom=new LocalDungeonRoom(1,0,76127,[]);
        var definition=f.Run.Definition!;
        var later=f.Run with {Room=nextRoom,InitializedRooms=f.Run.InitializedRooms.Add((nextRoom.X,nextRoom.Y)),
            Definition=definition with {Rooms=definition.Rooms.Add(nextRoom),QuestConnections=ImmutableHashSet<ushort>.Empty}};
        var laterCallback=await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(run:later),default);
        Check.True(laterCallback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(laterCallback).Result);
        foreach(var supported in new[]
        {
            Objective with {Data=[76126,-1]},
            Objective with {Kind=LocalQuestKind.HuntMonster,Data=[3,-1,1,1]},
            Objective with {Kind=LocalQuestKind.HuntEnemy,Data=[-1,-1,1,1,1]},
            Objective with {Kind=LocalQuestKind.ClearCondition,Subtype=6,Data=[3,-1]}
        })
        {
            var response=await f.Executor(supported).ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(),default);
            Check.True(response.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(response).Result);
        }
        var completed=Commit(await f.Execute(new LocalQuestCompleteCommand(3145)));f.Adopt(completed);
        Check.Equal(LocalGameplayStatus.Completed,completed.Result);Check.Equal(250U,completed.ExperienceAward);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3145]);Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3145));
        Check.Equal((byte)3,f.Account.Selected.Level);Check.Equal((ushort)23,f.Account.Selected.Gameplay.Progression.Sp);
        Check.Equal(275UL,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal(beforeRevision+1,f.Account.Selected.Revision);
        var granted=f.Assets.Items.Single();Check.Equal(123U,granted.Template.TemplateId);Check.Equal(1U,granted.Count);Check.True(granted.InstanceId!=Guid.Empty);
        var receipt=f.Assets.Receipts["quest:3145"];Check.Equal(granted.InstanceId,receipt.Grants.Single().InstanceId);
        Check.Equal(f.Account.Selected.Revision,receipt.Revision);
        var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!;
        Check.Equal((ushort)3145,frozen.QuestId);Check.Equal(Objective.Hash,frozen.ObjectiveHash);Check.Equal(250U,frozen.ExperienceAward);
        foreach(var command in new[] {new LocalQuestCompleteCommand(3145),new LocalQuestCompleteCommand(3145)})
        {
            var replay=await f.Execute(command);Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,Outcome(replay).Result);
            Check.Equal(250U,Outcome(replay).ExperienceAward);Check.Equal(f.Account.Selected.Revision,Outcome(replay).Account.Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(f.Assets,Outcome(replay).Assets!));
        }
        foreach(var command in new[] {new LocalQuestCompleteCommand(3145,0),new LocalQuestCompleteCommand(3145,Multiplier:2),new LocalQuestCompleteCommand(3145,Tail:0)})
            Rejected(await f.Execute(command));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(run:f.Run with {Phase=LocalDungeonPhase.Loading}),default));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(recovery:
            new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,f.Run.RunId)),default));
        Rejected(await f.Executor(Objective with {Hash="different"}).ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(),default));
        var fresh=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,fresh));Check.Equal(1,fresh.Items.Length);
        await f.Reconnect();
        var replayAfterReconnect=await f.Execute(new LocalQuestCompleteCommand(3145));
        Check.True(replayAfterReconnect.Prepared is null);Check.Equal(250U,Outcome(replayAfterReconnect).ExperienceAward);
        Check.Equal(granted.InstanceId,Outcome(replayAfterReconnect).Assets!.Items.Single().InstanceId);
        Check.Equal(receipt.Revision,Outcome(replayAfterReconnect).Account.Selected!.Revision);
        Check.Equal(receipt.Input,Outcome(replayAfterReconnect).Assets!.Receipts["quest:3145"].Input);
    }
    private static async Task TransactionFailures()
    {
        await using var f=await Fixture.Create("rollback");await f.Kill();
        var before=f.Account;var assets=f.Assets;
        var abandoned=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(abandoned.Prepared is not null);
        using(abandoned.Prepared!){Check.True(Outcome(abandoned.Prepared!.Success).Assets!.Items.Single().InstanceId!=Guid.Empty);}
        Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(before,default)));
        await Sql(f.Database,"""
            CREATE TRIGGER quest_claim_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%quest:3145%' THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic quest claim rollback';
            END IF; END
            """);
        try {Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)),LocalGameplayStatus.PersistenceFailure);}
        finally {await Sql(f.Database,"DROP TRIGGER quest_claim_failure");}
        var durable=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        Check.Equal(before.Selected!.Revision,durable.Selected!.Revision);Check.Equal(25UL,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3145].Remaining[0]);Check.True(durable.Selected.Gameplay.Quests.Cleared.IsEmpty);
        Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(durable,default)));
        // The newly permitted scene uses the ordinary asset planner's capacity.
        var full=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Reward,1,new(0,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,full,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var capacity=await f.Execute(new LocalQuestCompleteCommand(3145));Rejected(capacity);Check.Equal((ushort)4,Outcome(capacity).Error);
        Check.True(!f.Assets.Receipts.ContainsKey("quest:3145"));
        var occupied=f.Assets.Items.Single();var emptied=LocalAssetsRules.Consume(f.Account,f.Assets,new LocalAssetDebit(occupied.InstanceId,1,occupied));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,emptied,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // Commit without publishing its preview models an ACK/publication loss.
        var effect=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(effect.Prepared is not null);
        LocalGameplayOutcome committed;
        using(effect.Prepared!){committed=Outcome(effect.Prepared!.Success);Check.True(effect.Prepared.Commit() is null);}
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3145));Check.True(f.Assets.Items.IsEmpty);
        var stale=f.Context();await f.Reconnect();
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),stale,default),LocalGameplayStatus.LeaseLost);
        var replay=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(replay.Prepared is null);
        var replayed=Outcome(replay);var selected=replayed.Account.Selected!;
        Check.Equal(committed.Account.Selected!.Revision,selected.Revision);
        Check.Equal(275UL,selected.Gameplay.Progression.Experience);
        Check.Equal(committed.Assets!.Items.Single().InstanceId,replayed.Assets!.Items.Single().InstanceId);
        Check.Equal(2,replayed.Assets!.Receipts.Count);
    }
    private static Task CapacityFeedbackTcp()=>RewardFeedbackTcp(false);
    private static Task UnsupportedRewardTcp()=>RewardFeedbackTcp(true);
    private static async Task RewardFeedbackTcp(bool unsupported)
    {
        foreach(bool town in new[]{false,true})
        {
            var executor=new TcpExecutor();await using var owner=new GameSession(8,executor);
            await using var f=await Fixture.Create(town?"capacity-town":"capacity-dungeon",owner.Id);executor.Fixture=f;await f.Kill();
            if(town)f.Run=LocalDungeonState.Empty;
            var full=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Reward,1,new(0,0)));
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,full,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            if(unsupported)f.Items=_=>null;
            var before=f.Account;var assets=f.Assets;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticOrderedDungeonBootstrap"));
            using var entry=new LocalEntryModule(f.Store,[],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
                new RouteRegistry(new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())),
                new MemorySink(),NullLogger.Instance,()=>owner);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));await server.StartAsync(deadline.Token);
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            foreach(ushort sequence in new ushort[]{91,92})
            {
                await LocalEntryTests.Send(client,34,Convert.FromHexString("2200490CFFFF0100FFFF"),sequence);
                Check.Bytes(unsupported?[0,1,127]:[0,4,0],(await LocalEntryTests.ReadExpected(client,1,34,sequence)).Body);
            }
            // A different refusal must not be reported as inventory capacity; any stray success projection also fails this read.
            await LocalEntryTests.Send(client,34,Convert.FromHexString("22000F27FFFF0100FFFF"),93);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,34,93)).Body);
            Check.Equal(before.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await server.StopAsync();await f.Reload();
            Check.Equal(before.Selected.Revision,f.Account.Selected!.Revision);
            Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[3145].Remaining[0]);
            Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(3145));
            Check.True(LocalItemRules.SameAssets(assets,f.Assets));Check.True(!f.Assets.Receipts.ContainsKey("quest:3145"));
        }
    }
    private static async Task UnknownCommit()
    {
        var cause=new IOException("Synthetic quest claim result lost after real MySQL COMMIT");var bootstrap=new Bootstrap();
        await using var owner=new GameSession(4,bootstrap);
        await using var f=await Fixture.Create("unknown",owner.Id);await f.Kill();bootstrap.Attach(f,cause);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticQuestDungeonBootstrap"));
        var before=owner.Snapshot;Exception? observed=null;
        try {await owner.SubmitAsync(new LocalQuestCompleteCommand(3145));}catch(Exception error){observed=error;}
        Check.True(ReferenceEquals(cause,observed));Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(cause,owner.UncertainCommit!.Cause));
        Check.True(ReferenceEquals(before.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.IsEmpty);
        var reopened=await f.ColdStoreAsync();
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var saved=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(275UL,durable.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)1,durable.Selected.Gameplay.Quests.Cleared[3145]);
        Check.Equal(saved.Items.Single().InstanceId,saved.Receipts["quest:3145"].Grants.Single().InstanceId);
        await f.Reconnect();var replay=await f.Execute(new LocalQuestCompleteCommand(3145));
        Check.True(replay.Prepared is null);Check.Equal(250U,Outcome(replay).ExperienceAward);
        Check.Equal(saved.Revision,Outcome(replay).Assets!.Revision);Check.Equal(saved.Items.Single().InstanceId,Outcome(replay).Assets!.Items.Single().InstanceId);
    }
    private static byte[] DeathBody(uint actor,ushort owner,ushort companionActor=0)
    {
        byte[] body=new byte[companionActor==0?74:102];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
        if(companionActor!=0)
        {
            body[30]=2;Convert.FromHexString("110101001B00000000000000030011F1920101000000000000000100").CopyTo(body,31);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(47),companionActor);
        }
        return body;
    }
    private static async Task<Fixture> CompletedFirst(string name,bool companion=false)
    {
        var f=await Fixture.Chain(name,companion:companion);
        try
        {
            f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(3157))));
            await f.Death(13099,ushort.MaxValue);f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3157))));return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task OrderedChildren()
    {
        await using var f=await Fixture.Chain("ordered");
        Rejected(await f.Execute(new LocalQuestAcceptCommand(3054)));
        foreach(var invalid in new[] {f.Run with {Phase=LocalDungeonPhase.Loading},f.Run with {Owner=Guid.NewGuid()},
            f.Run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
            f.Run with {Definition=f.Run.Definition! with {QuestConnections=ImmutableHashSet<ushort>.Empty}}})
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(3157),f.Context(run:invalid),default));
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(3157))));
        Rejected(await f.Execute(new LocalQuestTriggerCommand(3157,0x10,0)));
        await f.Death(13099,ushort.MaxValue);
        var account=f.Account;var assets=f.Assets;long revision=account.Selected!.Revision;
        string passiveKey=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,13099);
        Check.True(assets.Receipts.ContainsKey(passiveKey));Check.Equal(0UL,account.Selected.Gameplay.Progression.Experience);
        // Even an UPDATE attempt would fail: native 0x10 only confirms the
        // first kind-3 target and never creates a second progress transaction.
        await Sql(f.Database,"CREATE TRIGGER quest_readonly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='callback must be read only'");
        try
        {
            var callback=await f.Execute(new LocalQuestTriggerCommand(3157,0x10,0));
            Check.True(callback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(callback).Result);
            Check.Equal(0U,Outcome(callback).Remaining);Check.Equal(revision,Outcome(callback).Account.Selected!.Revision);
        }
        finally{await Sql(f.Database,"DROP TRIGGER quest_readonly");}
        Rejected(await f.Execute(new LocalQuestTriggerCommand(3157,0x10,1)));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3157,0x10,0),f.Context(run:f.Run with {RunId=Guid.NewGuid()}),default));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(account.Selected,assets with {Receipts=assets.Receipts.Remove(passiveKey)},
            Passive,0x10,0,f.Catalog,f.Run,account));
        Rejected(await f.Execute(new LocalQuestAcceptCommand(3054)));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3157))));
        var first=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:3157"].Result)!;
        Check.Equal(f.Run.RunId,first.DungeonRunId);Check.Equal(0U,first.ExperienceAward);Check.True(first.Rewards.IsEmpty);
        await f.Reconnect();
        var start=new LocalDungeonRoom(0,0,76131,[]){PassiveObjectCodes=[13099]};
        var end=new LocalDungeonRoom(1,0,76136,[new(1,1,3)]);
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],
            new(3,1,2,1,0,start){Rooms=[start,end],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3146)})
            {RunId=Guid.NewGuid(),Room=end,RewardLevel=1,InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0)),StartedAtTimestamp=Stopwatch.GetTimestamp()};
        Check.True(f.Run.RunId!=first.DungeonRunId);
        await f.Kill();Check.True(f.Run.DungeonCleared);Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3054));
        string death=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,LocalDungeonNavigation.ActorBase(f.Run));
        var candidate=LocalQuestsRules.Accept(f.Account.Selected,f.Assets,Terminal,f.Catalog);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.ApplyClearedRoomToNewChild(f.Account,candidate,
            f.Assets with {Receipts=f.Assets.Receipts.Remove(death)},Terminal,f.Catalog,f.Run));
        var missingFirst=f.Assets with {Receipts=f.Assets.Receipts.Remove("quest:3157")};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonChildAcceptance(f.Account.Selected,missingFirst,Terminal,f.Catalog,f.Run));
        await Sql(f.Database,"""
            CREATE TRIGGER late_accept_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF CONVERT(NEW.gameplay_json USING utf8mb4) LIKE '%3054%' THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='late child rollback';
            END IF; END
            """);
        try{Rejected(await f.Execute(new LocalQuestAcceptCommand(3054)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER late_accept_failure");}
        await f.Reload();Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3054));
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(3054))));
        Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[3054].Remaining[0]);
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected,f.Assets,Parent,f.Catalog));
        var parentConfirm=await f.Execute(new LocalQuestTriggerCommand(3146,0,0));Check.True(parentConfirm.Prepared is null);
        Check.Equal(LocalGameplayStatus.Progressed,Outcome(parentConfirm).Result);
        // An empty room uses its own production load transaction, never a
        // generated monster death or a caller-supplied clear flag alone.
        await using var empty=await CompletedFirst("empty");empty.LastRoom();
        var room=empty.Run.Room! with {Monsters=[]};
        empty.Run=empty.Run with {Phase=LocalDungeonPhase.Loading,Room=room,
            Definition=empty.Run.Definition! with {Rooms=[empty.Run.Definition!.Start,room]}};
        var dungeon=new LocalDungeonExecutor(empty.Store,new ChainTowns(),new ChainDungeons(empty.Run.Definition!),new FoundationExecutor(),empty.Store,empty.Catalog,true);
        var loadContext=empty.Context();loadContext=loadContext with {Snapshot=loadContext.Snapshot with
            {Modules=loadContext.Snapshot.Modules!.Remove(typeof(LocalDungeonSettlementState))}};
        var effect=await dungeon.ExecuteAsync(new LocalDungeonLoadedCommand(),loadContext,default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {var result=(LocalDungeonOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);empty.Account=result.Account;empty.Assets=result.Assets!;empty.Run=result.Run;}
        empty.Adopt(Commit(await empty.Execute(new LocalQuestAcceptCommand(3054))));
        Check.Equal(0U,empty.Account.Selected!.Gameplay.Quests.Active[3054].Remaining[0]);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(empty.Account.Selected,
            empty.Assets with {Receipts=empty.Assets.Receipts.Remove(LocalDungeonCombatRules.RoomKey(empty.Run,room))},Terminal,empty.Catalog,empty.Run,empty.Account));
        await empty.Reconnect();empty.Adopt(Commit(await empty.Execute(new LocalQuestCompleteCommand(3146))));
        Check.True(empty.Account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.Equal(250UL,empty.Account.Selected.Gameplay.Progression.Experience);
        await using var delayed=await Fixture.Chain("latefirst");delayed.Adopt(Commit(await delayed.Execute(new LocalQuestAcceptCommand(3157))));
        await delayed.Death(13099,ushort.MaxValue);var origin=delayed.Run;
        string passiveSource=LocalDungeonCombatRules.PassiveKey(origin,origin.Room!,13099);
        await delayed.Reconnect();
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownPassive(delayed.Account.Selected!,
            delayed.Assets with {Receipts=delayed.Assets.Receipts.Remove(passiveSource)},Passive,delayed.Catalog,delayed.Account));
        var passiveReceipt=delayed.Assets.Receipts[passiveSource];
        var passiveInput=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(passiveReceipt.Input)!;
        foreach(var malformed in new[] {passiveInput with {Source="ClientCallback"},passiveInput with {Character=2},
            passiveInput with {RunId=Guid.NewGuid()},passiveInput with {ResourceHash="missing"},passiveInput with {Body=Convert.ToBase64String(new byte[74])}})
        {
            var receipts=delayed.Assets.Receipts.SetItem(passiveSource,passiveReceipt with {Input=JsonSerializer.Serialize(malformed)});
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownPassive(delayed.Account.Selected!,
                delayed.Assets with {Receipts=receipts},Passive,delayed.Catalog,delayed.Account));
        }
        var multiple=Passive with {Data=[3,-1,13099,3,1,3,-1,13100,3,1]};
        var multipleCatalog=new LocalGameplayRulesTests.QuestCatalog(Parent,multiple,Terminal);
        var secondInput=passiveInput with {RunId=Guid.NewGuid(),Code=13100,Body=Convert.ToBase64String(DeathBody(13100,ushort.MaxValue))};
        string secondKey=$"dungeon-passive-death:{secondInput.RunId:N}:{secondInput.MazeIndex}:{secondInput.RoomX}:{secondInput.RoomY}:13100";
        var secondResult=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(passiveReceipt.Result)! with {Actor=13100};
        var secondReceipt=passiveReceipt with {Key=secondKey,Input=JsonSerializer.Serialize(secondInput),Result=JsonSerializer.Serialize(secondResult)};
        var originalCharacter=delayed.Account.Selected!;var originalObjective=originalCharacter.Gameplay.Quests.Active[3157];
        var multipleCharacter=originalCharacter with {Gameplay=originalCharacter.Gameplay with {Quests=originalCharacter.Gameplay.Quests with
            {Active=originalCharacter.Gameplay.Quests.Active.SetItem(3157,originalObjective with {Remaining=[0,0],Receipts=originalObjective.Receipts.Add(secondKey)})}}};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownPassive(multipleCharacter,
            delayed.Assets with {Receipts=delayed.Assets.Receipts.Add(secondKey,secondReceipt)},multiple,multipleCatalog,delayed.Account with {Selected=multipleCharacter}));
        var counted=Passive with {Data=[3,-1,13099,3,2]};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownPassive(originalCharacter,delayed.Assets,counted,
            new LocalGameplayRulesTests.QuestCatalog(Parent,counted,Terminal),delayed.Account));
        long delayedRevision=delayed.Account.Selected!.Revision;
        await Sql(delayed.Database,"CREATE TRIGGER town_passive_readonly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='town callback must be read only'");
        try
        {
            var confirmed=await delayed.Execute(new LocalQuestTriggerCommand(3157,0x10,0));Check.True(confirmed.Prepared is null);
            Check.Equal(LocalGameplayStatus.Progressed,Outcome(confirmed).Result);Check.Equal(delayedRevision,Outcome(confirmed).Account.Selected!.Revision);
        }
        finally{await Sql(delayed.Database,"DROP TRIGGER town_passive_readonly");}
        delayed.Adopt(Commit(await delayed.Execute(new LocalQuestCompleteCommand(3157))));
        Check.Equal(origin.RunId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(delayed.Assets.Receipts["quest:3157"].Result)!.DungeonRunId);
        var finalRoom=origin.Definition!.Rooms[^1];
        delayed.Run=origin with {Owner=delayed.Account.OwnerGuid,Epoch=delayed.Account.Epoch,RunId=Guid.NewGuid(),ActorFirst=502,Room=finalRoom,
            InitializedRooms=ImmutableHashSet.Create((finalRoom.X,finalRoom.Y)),DeadPassiveObjects=ImmutableHashSet<(byte,byte,uint)>.Empty};
        delayed.Adopt(Commit(await delayed.Execute(new LocalQuestAcceptCommand(3054))));
        Check.Equal(1U,delayed.Account.Selected!.Gameplay.Quests.Active[3054].Remaining[0]);
        await delayed.Kill();delayed.Adopt(Commit(await delayed.Execute(new LocalQuestCompleteCommand(3146))));
        Check.True(delayed.Account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.Equal(275UL,delayed.Account.Selected.Gameplay.Progression.Experience);
    }
    private static async Task ParentTransaction()
    {
        await using var f=await CompletedFirst("parent");f.LastRoom();
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(3054))));
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3146)));await f.Kill();
        var account=f.Account;var assets=f.Assets;
        foreach(var invalid in new[] {Parent with {Subtype=1},Parent with {Data=[3054,3157]},Parent with {Children=[3054,3157],Data=[3054,3157]}})
            Rejected(await new LocalQuestsExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(invalid,Passive,Terminal),
                new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==123?Reward:null,new FoundationExecutor())
                .ExecuteAsync(new LocalQuestCompleteCommand(3146),f.Context(),default));
        var lost=f.Run with {RunId=Guid.NewGuid()};
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3146),f.Context(run:lost),default));
        var abandoned=await f.Execute(new LocalQuestCompleteCommand(3146));Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();
        await Sql(f.Database,"""
            CREATE TRIGGER parent_claim_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%quest:3146%' THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='joint claim rollback';
            END IF; END
            """);
        try{Rejected(await f.Execute(new LocalQuestCompleteCommand(3146)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER parent_claim_failure");}
        await f.Reload();Check.Equal(account.Selected!.Revision,f.Account.Selected!.Revision);
        Check.Equal(25UL,f.Account.Selected.Gameplay.Progression.Experience);Check.True(f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3054));
        Check.True(f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3146));Check.True(f.Assets.Items.IsEmpty);
        Check.True(LocalItemRules.SameAssets(assets,f.Assets));
        var completed=Commit(await f.Execute(new LocalQuestCompleteCommand(3146)));f.Adopt(completed);
        Check.Equal(250U,completed.ExperienceAward);Check.Equal(275UL,f.Account.Selected.Gameplay.Progression.Experience);
        Check.True(f.Account.Selected.Gameplay.Quests.Active.IsEmpty);
        foreach(ushort id in new ushort[]{3157,3054,3146})Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[id]);
        var parent=f.Assets.Receipts["quest:3146"];var terminal=f.Assets.Receipts["quest:3054"];
        Check.Equal(parent.Revision,terminal.Revision);Check.Equal(f.Assets.Items.Single().InstanceId,parent.Grants.Single().InstanceId);
        var parentResult=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(parent.Result)!;
        var terminalResult=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(terminal.Result)!;
        Check.Equal((ushort)3054,parentResult.TerminalQuestId);Check.Equal((ushort)3146,terminalResult.ParentQuestId);
        Check.Equal(f.Run.RunId,terminalResult.DungeonRunId);Check.Equal(0U,terminalResult.ExperienceAward);Check.True(terminalResult.Rewards.IsEmpty);
        long revision=f.Assets.Revision;Guid uid=f.Assets.Items.Single().InstanceId;
        var replay=await f.Execute(new LocalQuestCompleteCommand(3146));Check.True(replay.Prepared is null);
        Check.Equal(250U,Outcome(replay).ExperienceAward);Check.Equal(revision,Outcome(replay).Assets!.Revision);
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3146),f.Context(run:lost),default));
        await f.Reconnect();replay=await f.Execute(new LocalQuestCompleteCommand(3146));Check.True(replay.Prepared is null);
        Check.Equal(uid,Outcome(replay).Assets!.Items.Single().InstanceId);Check.Equal(revision,Outcome(replay).Assets!.Revision);
        // Losing the result of the one joint COMMIT restores both objectives,
        // their receipt pair and the same allocated reward after reconnect.
        await using var uncertain=await CompletedFirst("jointlost");uncertain.LastRoom();
        uncertain.Adopt(Commit(await uncertain.Execute(new LocalQuestAcceptCommand(3054))));await uncertain.Kill();
        var cause=new IOException("Synthetic joint claim result lost after MySQL COMMIT");
        var executor=new LocalQuestsExecutor(new CommitLostStore(uncertain.Store,cause),uncertain.Catalog,
            new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==123?Reward:null,new FoundationExecutor());
        var prepared=await executor.ExecuteAsync(new LocalQuestCompleteCommand(3146),uncertain.Context(),default);
        using(prepared.Prepared!)
        {Exception? observed=null;try{prepared.Prepared!.Commit();}catch(Exception error){observed=error;}Check.True(ReferenceEquals(cause,observed));}
        await uncertain.Reconnect();var restored=Outcome(await uncertain.Execute(new LocalQuestCompleteCommand(3146)));
        Check.True(restored.Account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.Equal(275UL,restored.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(restored.Assets!.Receipts["quest:3146"].Revision,restored.Assets.Receipts["quest:3054"].Revision);
        await TownClaim();
    }
    private static async Task TownClaim(bool companion=false)
    {
        await using var town=await CompletedFirst(companion?"towncompanion":"townclaim",companion);
        town.LastRoom();town.Adopt(Commit(await town.Execute(new LocalQuestAcceptCommand(3054))));
        if(companion)await town.Death(LocalDungeonNavigation.ActorBase(town.Run),ushort.MaxValue,402);
        else await town.Kill();
        string deathKey=LocalDungeonCombatRules.DeathKey(town.Run,town.Run.Room!,LocalDungeonNavigation.ActorBase(town.Run));
        Guid completedRun=town.Run.RunId;
        await town.Reconnect();Check.Equal(LocalDungeonPhase.Idle,town.Run.Phase);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownTerminal(town.Account.Selected!,
            town.Assets with {Receipts=town.Assets.Receipts.Remove(deathKey)},Parent,town.Catalog,town.Account));
        var deathReceipt=town.Assets.Receipts[deathKey];
        var deathInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(deathReceipt.Input)!;
        Check.Equal(companion?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version,deathInput.Version);
        Check.Equal(companion?(ushort)402:(ushort)0,deathInput.CompanionActor);
        foreach(var malformed in new[] {deathInput with {Source="ClientCallback"},deathInput with {Character=2},
            deathInput with {RunId=Guid.NewGuid()},deathInput with {MazeIndex=0},deathInput with {ResourceHash="missing"},
            deathInput with {Body=Convert.ToBase64String(new byte[74])}})
        {
            var receipts=town.Assets.Receipts.SetItem(deathKey,deathReceipt with {Input=JsonSerializer.Serialize(malformed)});
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownTerminal(town.Account.Selected!,town.Assets with {Receipts=receipts},
                Parent,town.Catalog,town.Account));
        }
        if(companion)
        {
            var zeroCounter=Convert.FromBase64String(deathInput.Body);BinaryPrimitives.WriteUInt64LittleEndian(zeroCounter.AsSpan(49),0);
            var zeroCount=Convert.FromBase64String(deathInput.Body);BinaryPrimitives.WriteUInt16LittleEndian(zeroCount.AsSpan(57),0);
            var wrongClass=Convert.FromBase64String(deathInput.Body);BinaryPrimitives.WriteUInt16LittleEndian(wrongClass.AsSpan(45),0x0111);
            foreach(var malformed in new[] {deathInput with {Version=LocalDungeonCombatRules.Version},
                deathInput with {CompanionActor=0},deathInput with {CompanionActor=403},
                deathInput with {Body=Convert.ToBase64String(zeroCounter)},deathInput with {Body=Convert.ToBase64String(zeroCount)},
                deathInput with {Body=Convert.ToBase64String(wrongClass)}})
            {
                var receipts=town.Assets.Receipts.SetItem(deathKey,deathReceipt with {Input=JsonSerializer.Serialize(malformed)});
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownTerminal(town.Account.Selected!,town.Assets with {Receipts=receipts},
                    Parent,town.Catalog,town.Account));
            }
        }
        var terminal=LocalQuestsRules.RequireCompletedTownTerminal(town.Account.Selected!,town.Assets,Parent,town.Catalog,town.Account);
        Check.Equal(completedRun,terminal.RunId);Check.Equal((ushort)3054,terminal.Terminal!.Id);
        var confirmation=await town.Execute(new LocalQuestTriggerCommand(3146,0,0));Check.True(confirmation.Prepared is null);
        Check.Equal(LocalGameplayStatus.Progressed,Outcome(confirmation).Result);
        town.Adopt(Commit(await town.Execute(new LocalQuestCompleteCommand(3146))));
        Check.True(town.Account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.Equal(275UL,town.Account.Selected.Gameplay.Progression.Experience);
        var townResult=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(town.Assets.Receipts["quest:3146"].Result)!;
        Check.Equal(completedRun,townResult.DungeonRunId);Check.Equal((ushort)3054,townResult.TerminalQuestId);
        Check.Equal(town.Assets.Receipts["quest:3146"].Revision,town.Assets.Receipts["quest:3054"].Revision);
    }
    private sealed class TcpExecutor : ICommandExecutor
    {
        public Fixture Fixture {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is ObserveFrameCommand {Name:"SyntheticOrderedDungeonBootstrap"})
                return ValueTask.FromResult(new CommandEffect("SyntheticOrderedDungeonBootstrap",new SeedOutcome(Fixture)));
            var combat=new LocalDungeonCombatExecutor(Fixture.Store,Fixture.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
                new Experience(),new FoundationExecutor(),true);
            return new LocalQuestsExecutor(Fixture.Store,Fixture.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
                Fixture.Items,combat).ExecuteAsync(command,context,token);
        }
    }
    private static Task OrderedTcp()=>OrderedTcp(false);
    private static async Task OrderedTcp(bool companion)
    {
        var executor=new TcpExecutor();await using var owner=new GameSession(8,executor);
        await using var f=await Fixture.Chain(companion?"tcpcompanion":"tcp",owner.Id,companion);executor.Fixture=f;
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticOrderedDungeonBootstrap"));
        using var entry=new LocalEntryModule(f.Store,[],()=>0);var sink=new MemorySink();
        var routes=LocalRevivalModule.Routes(LocalDungeonCombatModule.Routes(
            new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes()),f.Catalog),f.Catalog);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(routes),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));await server.StartAsync(deadline.Token);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(client,31,[0x4A,0x0C],91);
        Check.Bytes([1,0x4A,0x0C,2,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,91)).Body);
        await LocalEntryTests.Send(client,31,[0x4A,0x0C],92);
        await LocalEntryTests.Send(client,33,Convert.FromHexString("21004A0C0000"),93);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,33,93)).Body);
        await LocalEntryTests.Send(client,31,[0x55,0x0C],101);
        Check.Bytes([1,0x55,0x0C,1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,101)).Body);
        await TcpProjection(client,101,[(3146,2),(3157,1)],[]);
        await LocalEntryTests.Send(client,31,[0x55,0x0C],102);
        Check.Bytes([1,0x55,0x0C,1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,102)).Body);
        await LocalEntryTests.Send(client,31,[0x55,0x0C],103);
        // This failure ACK is an ordered barrier. Neither active replay may
        // leave another projection or suppressed ACK ahead of it.
        await LocalEntryTests.Send(client,33,Convert.FromHexString("2100550C100000"),104);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,33,104)).Body);
        await LocalEntryTests.Send(client,39,DeathBody(13099,ushort.MaxValue),105);
        Check.Bytes([0x2B,0x33,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,105)).Body);
        await TcpProjection(client,105,[(3146,2),(3157,0)],[]);
        long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await LocalEntryTests.Send(client,33,Convert.FromHexString("2100550C100000"),106);
        Check.Bytes([1,0x55,0x0C,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,33,106)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        await LocalEntryTests.Send(client,34,Convert.FromHexString("2200550CFFFF0100FFFF"),107);
        await TcpClaim(client,107,3157,0,0,[(3146,1)],[3157]);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        f.Run=owner.Snapshot.Get<LocalDungeonState>()!;f.LastRoom();
        // Synthetic fixture changes only the loaded scene. Deaths, quest
        // progress, claims and reward identities use the actual TCP handlers.
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticOrderedDungeonBootstrap"));
        await LocalEntryTests.Send(client,39,DeathBody(LocalDungeonNavigation.ActorBase(f.Run),companion?ushort.MaxValue:f.Account.Selected!.Id,companion?(ushort)402:(ushort)0),108);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,108)).Body);
        var experience=await LocalEntryTests.ReadExpected(client,0,37,108);Check.Equal(91,experience.Body.Length);
        Check.Equal(25UL,BinaryPrimitives.ReadUInt64LittleEndian(experience.Body.AsSpan(1)));
        if(companion)
        {
            var cleared=owner.Snapshot.Get<LocalDungeonState>()!;Check.True(cleared.Room!.Companions.IsEmpty);
            Check.True(cleared.ClearedRooms.Contains((1,0)));Check.Equal(cleared.Definition!.Start,LocalDungeonNavigation.Destination(cleared,0,0));
            var receipt=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts[
                LocalDungeonCombatRules.DeathKey(cleared,cleared.Room,actor)].Input)!;
            Check.Equal(LocalDungeonCombatRules.CompanionVersion,receipt.Version);Check.Equal((ushort)402,receipt.CompanionActor);
        }
        // The client can accept the final clear-map child after its room event.
        // An SQL failure must leave it absent, with no provisional projection.
        await Sql(f.Database,"""
            CREATE TRIGGER tcp_late_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF CONVERT(NEW.gameplay_json USING utf8mb4) LIKE '%3054%' THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='TCP late accept rollback';
            END IF; END
            """);
        try
        {
            await LocalEntryTests.Send(client,31,[0xEE,0x0B],109);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,31,109)).Body);
        }
        finally{await Sql(f.Database,"DROP TRIGGER tcp_late_failure");}
        await LocalEntryTests.Send(client,31,[0xEE,0x0B],110);
        Check.Bytes([1,0xEE,0x0B,0,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,110)).Body);
        await TcpProjection(client,110,[(3054,0),(3146,0)],[3157]);
        await LocalEntryTests.Send(client,33,Convert.FromHexString("21004A0C0000"),111);
        Check.Bytes([1,0x4A,0x0C,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,33,111)).Body);
        // Native RVA0302B2E0 redirects the last child's completion to its
        // subtype-2 parent: no independent 3054 completion request is sent.
        await LocalEntryTests.Send(client,34,Convert.FromHexString("22004A0CFFFF0100FFFF"),112);
        await TcpClaim(client,112,3146,250,275,[],[3054,3146,3157]);
        var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Guid uid=saved.Items.Single().InstanceId;
        Check.Equal(saved.Receipts["quest:3146"].Revision,saved.Receipts["quest:3054"].Revision);
        await LocalEntryTests.Send(client,34,Convert.FromHexString("22004A0CFFFF0100FFFF"),113);
        await TcpClaim(client,113,3146,250,275,[],[3054,3146,3157]);
        Check.Equal(uid,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().InstanceId);
        Check.Equal(saved.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        await LocalEntryTests.Send(client,33,Convert.FromHexString("2100550C100000"),114);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,33,114)).Body);
        await server.StopAsync();
        await f.Reload();Check.True(f.Account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
    }
    private static async Task TcpProjection(Socket client,ushort sequence,(ushort Id,uint Remaining)[] active,ushort[] cleared)
    {
        byte[] expected=new byte[4+active.Length*6];BinaryPrimitives.WriteUInt32LittleEndian(expected,(uint)active.Length);
        for(int i=0;i<active.Length;i++)
        {BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4+6*i),active[i].Id);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6+6*i),active[i].Remaining);}
        Check.Bytes(expected,(await LocalEntryTests.ReadExpected(client,0,561,sequence)).Body);
        await LocalEntryTests.ReadExpected(client,0,21,sequence);
        var flags=await LocalEntryTests.ReadExpected(client,0,356,0);Check.True(flags.Compressed);
        using var compressed=new MemoryStream(flags.Body);using var zlib=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionMode.Decompress);
        using var output=new MemoryStream();zlib.CopyTo(output);byte[] body=output.ToArray();Check.Equal(30004,body.Length);
        Check.Equal(30000U,BinaryPrimitives.ReadUInt32LittleEndian(body));
        for(int id=0;id<30000;id++)Check.Equal(cleared.Contains((ushort)id)?(byte)1:(byte)0,body[id+4]);
    }
    private static async Task TcpClaim(Socket client,ushort sequence,ushort id,uint award,ulong total,(ushort Id,uint Remaining)[] active,ushort[] cleared)
    {
        byte[] ack=new byte[11];ack[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(1),id);BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4),award);
        Check.Bytes(ack,(await LocalEntryTests.ReadExpected(client,1,34,sequence)).Body);await TcpProjection(client,sequence,active,cleared);
        var growth=await LocalEntryTests.ReadExpected(client,0,37,sequence);Check.Equal(91,growth.Body.Length);
        Check.Equal(total,BinaryPrimitives.ReadUInt64LittleEndian(growth.Body.AsSpan(1)));
        foreach(ushort opcode in new ushort[]{13,14,53,413,13})
        {var packet=await LocalEntryTests.ReadExpected(client,0,opcode,sequence);if(opcode==413)Check.Bytes(new byte[13],packet.Body);}
        // Full gameplay sync clears both special inventories even when empty.
        // Consume and assert these packets before the next combat command.
        Check.Bytes([47,0,0],(await LocalEntryTests.ReadExpected(client,0,13,sequence)).Body);
        Check.Bytes([48,0,0],(await LocalEntryTests.ReadExpected(client,0,13,sequence)).Body);
    }
    private sealed class ChainDungeons(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {public ImmutableArray<uint> Available(int gate,byte level)=>[3];public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==3?definition:null;}
    private sealed class ChainTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>2;
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;}
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}
        public required MySqlTestDatabase Database {get;init;}
        public required MySqlWriteLease Lease {get;init;}
        public required LocalAccountSnapshot Account {get;set;}
        public required LocalAssetsSnapshot Assets {get;set;}
        public required LocalDungeonState Run {get;set;}
        public Func<uint,LocalItemTemplate?> Items {get;set;}=id=>id==123?Reward:null;
        public ILocalQuestCatalog Catalog {get;set;}=new LocalGameplayRulesTests.QuestCatalog(Objective,LocalQuestCatalog.Parse(3150,LocalGameplayRulesTests.MeetNpc));
        public LocalQuestsExecutor Executor(LocalQuestDefinition? objective=null)=>new(Store,
            objective is null?Catalog:new LocalGameplayRulesTests.QuestCatalog(objective),new LocalGameplayRulesTests.ProgressionCatalog(),
            Items,new FoundationExecutor());
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalDungeonState? run=null,LocalTownRecovery? recovery=null,Guid? session=null)
        {
            account??=Account;run??=Run;
            return new(session??account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),run)
                .Add(typeof(LocalTownRecovery),recovery??LocalTownRecovery.Empty)
                .Add(typeof(LocalDungeonSettlementState),new LocalDungeonSettlementState(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,402))));
        }
        public ValueTask<CommandEffect> Execute(SessionCommand command)=>Executor().ExecuteAsync(command,Context(),default);
        public void Adopt(LocalGameplayOutcome outcome){Account=outcome.Account;Assets=outcome.Assets!;}
        public async Task Kill()
            =>await Death(checked((uint)LocalDungeonNavigation.ActorBase(Run)),Account.Selected!.Id);
        public async Task Death(uint actor,ushort reportedOwner,ushort companionActor=0)
        {
            byte[] body=DeathBody(actor,reportedOwner,companionActor);
            var combat=new LocalDungeonCombatExecutor(Store,Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
            // Settlement starts after the boss death, never while minting it.
            var context=Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.Remove(typeof(LocalDungeonSettlementState))}};
            var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,reportedOwner,body.ToImmutableArray()),context,default);
            Check.True(effect.Prepared is not null);
            using(effect.Prepared!)
            {
                var outcome=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);
                Account=outcome.Account;Assets=outcome.Assets!;Run=outcome.Run;
            }
        }
        public void LastRoom(bool freshRun=false)
        {
            var room=Run.Definition!.Rooms[^1];Run=Run with {Room=room,InitializedRooms=Run.InitializedRooms.Add((room.X,room.Y))};
            if(freshRun)Run=Run with {RunId=Guid.NewGuid(),DeadActors=ImmutableHashSet<ushort>.Empty,
                DeadPassiveObjects=ImmutableHashSet<(byte,byte,uint)>.Empty,ClearedRooms=ImmutableHashSet<(byte,byte)>.Empty,DungeonCleared=false};
        }
        public async Task Reload()
        {
            var reopened=await ColdStoreAsync();
            Account=await reopened.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,default);Assets=await reopened.ReadAssetsAsync(Account,default);
        }
        public static async Task<Fixture> Chain(string name,Guid? owner=null,bool companion=false)
        {
            var f=await Create(name,owner);
            try
            {
                f.Catalog=new ChainCatalog();
                var character=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
                character=LocalQuestsRules.Accept(character,f.Assets,Parent,f.Catalog);
                using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                var start=new LocalDungeonRoom(0,0,76131,[]){PassiveObjectCodes=[13099],Companions=companion?[new(65006,20,5,0)]:[]};
                var end=new LocalDungeonRoom(1,0,76136,[new(1,1,3)]);
                f.Run=f.Run with {Room=start,Definition=new(3,1,2,1,0,start){Rooms=[start,end],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3146)}};
                return f;
            }
            catch{await f.DisposeAsync();throw;}
        }
        public async Task Reconnect()
        {
            var reopened=await ColdStoreAsync();
            using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            using(var select=await reopened.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=Account.Characters.Single()},false,default))
            {select.Commit();Account=select.Proposed;}
            Assets=await reopened.ReadAssetsAsync(Account,default);Run=LocalDungeonState.Empty;
        }
        public async Task<MySqlStateStore> ColdStoreAsync()
        {
            await Database.Factory.ClearPoolAsync();
            return new MySqlStateStore(Lease);
        }
        public async ValueTask DisposeAsync()
        {
            try{await Lease.DisposeAsync();}
            finally{await Database.DisposeAsync();}
        }
        public static async Task<Fixture> Create(string name,Guid? owner=null,byte job=0)
        {
            var database=await MySqlTestDatabase.CreateAsync();MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                return await Seed(database,lease,name,owner,job);
            }
            catch
            {
                try{if(lease is not null)await lease.DisposeAsync();}
                finally{await database.DisposeAsync();}
                throw;
            }
        }
        private static async Task<Fixture> Seed(MySqlTestDatabase database,MySqlWriteLease lease,string name,Guid? owner,byte job)
        {
            var store=new MySqlStateStore(lease);LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Job=job,Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
            using(var create=await store.PrepareCreateAsync(account,"Quest"+name,template,1,default)){create.Commit();account=create.Proposed;}
            using(var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {selected.Commit();account=selected.Proposed;}
            var assets=await store.ReadAssetsAsync(account,default);var room=new LocalDungeonRoom(0,0,76126,[new(1,1,3)]);
            var definition=new LocalDungeonDefinition(3,1,1,0,0,room){Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3145)};
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3U],definition)
                {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var f=new Fixture {Store=store,Database=database,Lease=lease,Account=account,Assets=assets,Run=run};
            var character=LocalQuestsRules.Accept(account.Selected!,assets,Objective,f.Catalog);
            var npc=f.Catalog.Get(3150)!;character=LocalQuestsRules.Accept(character,assets,npc,f.Catalog);
            character=LocalQuestsRules.Trigger(character,assets,npc,0,0,f.Catalog);
            using(var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return f;
        }
    }
    private sealed record SeedOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run];}
    private sealed class Bootstrap : ICommandExecutor
    {
        private Fixture _fixture=null!;
        private LocalQuestsExecutor _quests=null!;
        public void Attach(Fixture fixture,Exception cause)
        {
            _fixture=fixture;
            _quests=new LocalQuestsExecutor(new CommitLostStore(fixture.Store,cause),new LocalGameplayRulesTests.QuestCatalog(Objective),
                new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==123?Reward:null,new FoundationExecutor());
        }
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand
                ?ValueTask.FromResult(new CommandEffect("SyntheticQuestDungeonBootstrap",new SeedOutcome(_fixture)))
                :_quests.ExecuteAsync(command,context,token);
    }
    private sealed class CommitLostStore(MySqlStateStore actual,Exception cause) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new CommitLostWrite(await actual.PrepareGameplayChangeAsync(expected,before,character,next,token),cause);
        private sealed class CommitLostWrite(IPreparedLocalAssetsWrite actual,Exception cause) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){actual.Commit();throw cause;}
            public void Dispose()=>actual.Dispose();
        }
    }
}
