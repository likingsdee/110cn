using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // Synthetic objective/reward hashes retain the independently established
    // 3162 target and native tolerances without reading a PVF or player database.
    private static readonly LocalQuestNpcRangeTarget NpcRangeTarget = new(13,40,3,599,124,"SYNTHETIC-NPC-MAP");
    private static readonly LocalQuestDefinition NpcRangeQuest = LocalQuestCatalog.Parse(3162,
        MeetNpc.Replace("normal","epic",StringComparison.Ordinal).Replace("meet npc","reach the range",StringComparison.Ordinal)
            .Replace("[sub type]\n-1","[sub type]\n1",StringComparison.Ordinal)
            .Replace("100\n[/int data]","40 3 209 0 781 415\n[/int data]",StringComparison.Ordinal)) with
    {
        Subtype=0,Data=[13,350,250],Hash="SYNTHETIC-3162-NPC-MAP",NpcRangeTarget=NpcRangeTarget,
        Required=[[3161]],Rewards=[new(123,2)]
    };
    private static readonly LocalQuestDefinition NpcRangePredecessor = LocalQuestCatalog.Parse(3161,MeetNpc);
    private static readonly LocalQuestDefinition NpcRangeSuccessor = LocalQuestCatalog.Parse(3163,MeetNpc) with {Required=[[3162]]};
    private static QuestCatalog NpcRangeCatalog() => new(NpcRangePredecessor,NpcRangeQuest,NpcRangeSuccessor);
    private static LocalGameplayProfile NpcRangeProfile(bool accepted=false) => Profile() with
    {
        Quests=LocalQuestState.Empty with
        {
            Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3161,1),
            Active=accepted?ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3162,
                new(NpcRangeQuest.Hash,[1],ImmutableHashSet<string>.Empty)):ImmutableDictionary<ushort,LocalActiveQuest>.Empty
        }
    };
    private static bool NpcArrived(LocalCharacter c) => c.Gameplay.Quests.Active.TryGetValue(3162,out var active)
        && LocalQuestTownRange.HasArrival(active,NpcRangeQuest);

    private sealed class NpcRangeRoutes(Func<LocalCharacter,bool>? visible=null) : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town<=255&&area<=255&&x<=short.MaxValue&&y<=short.MaxValue;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public bool HasNpc(LocalCharacter c,LocalQuestNpcRangeTarget target)=>target==NpcRangeTarget
            &&c.Town==40&&c.Area==3&&AllowsPosition(c.Town,c.Area,c.Level,c.X,c.Y)&&(visible?.Invoke(c)??true);
    }
    private sealed class NpcRangeDefaultRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }

    private static Task QuestNpcRangeRules()
    {
        var callback=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("21005A0C0000"));
        Check.Equal((ushort)3162,callback.Id);Check.Equal((byte)0,callback.Trigger);Check.Equal((byte)0,callback.Increment);
        Check.True(!callback.HasExplicitTrigger);
        Check.Bytes(Convert.FromHexString("015A0C00000000"),LocalQuestsPackets.Triggered(3162,0));
        var catalog=NpcRangeCatalog();var routes=new NpcRangeRoutes();
        var original=new LocalCharacter(1,0,"NPC-RANGE",0,25,1,0,new(ImmutableDictionary<string,long>.Empty),40,3,1200,124,5,0,"HASH")
            {Gameplay=NpcRangeProfile()};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        foreach(var point in new (ushort Town,ushort Area,ushort X,ushort Y,bool Inside)[]
        {
            (40,3,209,124,true),(40,3,989,124,true),(40,3,599,0,true),(40,3,599,414,true),
            (40,3,209,414,true),(40,3,989,414,true),(40,3,208,124,false),(40,3,990,124,false),
            (40,3,599,415,false),(39,3,599,124,false),(40,1,599,124,false),(40,3,65535,124,false)
        })
        {
            var position=original with {Town=point.Town,Area=point.Area,X=point.X,Y=point.Y};
            Check.Equal(point.Inside,LocalQuestTownRange.InRange(position,NpcRangeQuest));
            var accepted=LocalQuestsRules.Accept(position,assets,NpcRangeQuest,catalog,routes);
            Check.Equal(point.Inside,NpcArrived(accepted));
            Check.Equal(point.Inside?0u:1u,LocalQuestsRules.Remaining(accepted,assets,NpcRangeQuest,catalog));
            Check.Equal(point.Inside?1:0,accepted.Gameplay.Quests.Active[3162].Receipts.Count);
            Check.True(!accepted.Gameplay.Quests.Cleared.ContainsKey(3162));Check.Equal(0u,accepted.Gameplay.Progression.Experience);
        }
        var inside=original with {X=599};
        foreach(ILocalTownRoutes? missing in new ILocalTownRoutes?[]{null,new NpcRangeDefaultRoutes(),new NpcRangeRoutes(_=>false)})
        {
            var accepted=LocalQuestsRules.Accept(inside,assets,NpcRangeQuest,catalog,missing);
            Check.True(!NpcArrived(accepted));Check.Equal(1u,LocalQuestsRules.Remaining(accepted,assets,NpcRangeQuest,catalog));
            var confirmed=LocalQuestsRules.Trigger(accepted,assets,NpcRangeQuest,0,0,catalog,towns:missing);
            Check.True(ReferenceEquals(accepted,confirmed));
        }
        // A current-scene qualification may change; a geometrically valid point
        // alone cannot record the NPC from an unavailable phase.
        var phaseRoutes=new NpcRangeRoutes(c=>c.Gameplay.Quests.Cleared.ContainsKey(777));
        var pending=LocalQuestsRules.Accept(inside,assets,NpcRangeQuest,catalog,phaseRoutes);
        Check.True(!NpcArrived(pending));
        var visible=pending with {Gameplay=pending.Gameplay with {Quests=pending.Gameplay.Quests with
            {Cleared=pending.Gameplay.Quests.Cleared.Add(777,1)}}};
        var arrived=LocalQuestsRules.Trigger(visible,assets,NpcRangeQuest,0,0,catalog,towns:phaseRoutes);
        Check.True(NpcArrived(arrived));
        Check.True(arrived.Gameplay.Quests.Active[3162].Receipts.Contains("town-range:3162:SYNTHETIC-3162-NPC-MAP:40:3:599:124"));
        var left=arrived with {Town=39,Area=0,X=1200};
        Check.Equal(0u,LocalQuestsRules.Remaining(left,assets,NpcRangeQuest,catalog));
        Check.True(ReferenceEquals(left,LocalQuestsRules.Trigger(left,assets,NpcRangeQuest,0,0,catalog,towns:new NpcRangeRoutes(_=>false))));
        foreach(var request in new (byte Trigger,byte Increment)[]{(0,1),(1,0),(0x20,0)})
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(arrived,assets,NpcRangeQuest,request.Trigger,request.Increment,catalog,towns:routes));
        var valid=arrived.Gameplay.Quests.Active[3162];
        foreach(string? receipt in new string?[]{null,"town-range:3162:OLD-HASH:40:3:599:124",
            "town-range:3162:SYNTHETIC-3162-NPC-MAP:40:1:599:124","town-range:3162:SYNTHETIC-3162-NPC-MAP:40:3:990:124",
            "town-range:03162:SYNTHETIC-3162-NPC-MAP:40:3:599:124"})
        {
            var forged=valid with {Receipts=receipt is null?ImmutableHashSet<string>.Empty:ImmutableHashSet.Create(receipt)};
            Check.True(!LocalQuestTownRange.HasArrival(forged,NpcRangeQuest));
            var c=left with {Gameplay=left.Gameplay with {Quests=left.Gameplay.Quests with {Active=left.Gameplay.Quests.Active.SetItem(3162,forged)}}};
            Check.Equal(1u,LocalQuestsRules.Remaining(c,assets,NpcRangeQuest,catalog));
        }
        var old=arrived with {Gameplay=arrived.Gameplay with {Quests=arrived.Gameplay.Quests with
            {Active=arrived.Gameplay.Quests.Active.SetItem(3162,valid with {ObjectiveHash="OLD-HASH"})}}};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Remaining(old,assets,NpcRangeQuest,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(old,assets,NpcRangeQuest,0,0,catalog,towns:routes));
        foreach(var unknown in new[]{NpcRangeQuest with {Id=3164},NpcRangeQuest with {Data=[13,349,250]},
            NpcRangeQuest with {NpcRangeTarget=null},NpcRangeQuest with {NpcRangeTarget=NpcRangeTarget with {NpcId=14}}})
            Check.True(!LocalQuestTownRange.InRange(inside,unknown));
        return Task.CompletedTask;
    }

    private static async Task QuestNpcRangeLifecycle()
    {
        await using var f=await NpcRangeFixture.Create(Profile());
        await f.Reject(new LocalQuestAcceptCommand(3162));await f.Reject(new LocalQuestAcceptCommand(3163));
        await f.Apply(new LocalQuestAcceptCommand(3161),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestTriggerCommand(3161,0,0),LocalGameplayStatus.Progressed);
        await f.Apply(new LocalQuestCompleteCommand(3161),LocalGameplayStatus.Completed);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3161]);
        await f.Apply(new LocalQuestAcceptCommand(3162),LocalGameplayStatus.Accepted);
        Check.True(!NpcArrived(f.Account.Selected!));
        string earlyFacts=NpcRangeFacts(f.Database);
        var early=await f.Quests.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),Context(f.Account,f.Assets),default);
        Check.True(early.Prepared is null);Check.Equal(1u,((LocalGameplayOutcome)early.Outcome!).Remaining);Check.Equal(earlyFacts,NpcRangeFacts(f.Database));
        long before=f.Account.Selected!.Revision;ulong experience=f.Account.Selected.Gameplay.Progression.Experience;
        await f.Move(599,124);
        Check.Equal(before+1,f.Account.Selected!.Revision);Check.True(NpcArrived(f.Account.Selected));
        Check.Equal(1,f.Account.Selected.Gameplay.Quests.Active[3162].Receipts.Count);
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(3162));
        Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);Check.True(!f.Assets.Receipts.ContainsKey("quest:3162"));
        Check.True(f.Assets.Items.IsEmpty);await f.Reject(new LocalQuestAcceptCommand(3163));
        string arrivedFacts=NpcRangeFacts(f.Database);
        var confirmation=await f.Quests.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),Context(f.Account,f.Assets),default);
        Check.True(confirmation.Prepared is null);var acknowledged=(LocalGameplayOutcome)confirmation.Outcome!;
        Check.Equal(LocalGameplayStatus.Progressed,acknowledged.Result);Check.Equal(0u,acknowledged.Remaining);Check.Equal(LocalQuestReply.AckOnly,acknowledged.QuestReply);
        var duplicate=await f.Quests.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),Context(f.Account,f.Assets,acknowledged.QuestReplay),default);
        Check.True(duplicate.Prepared is null);Check.Equal(LocalQuestReply.Suppressed,((LocalGameplayOutcome)duplicate.Outcome!).QuestReply);
        Check.Equal(arrivedFacts,NpcRangeFacts(f.Database));
        await f.Move(1200,124);Check.True(!LocalQuestTownRange.InRange(f.Account.Selected!,NpcRangeQuest));Check.True(NpcArrived(f.Account.Selected!));
        var oldAccount=f.Account;var oldAssets=f.Assets;
        await f.Reconnect();Check.True(NpcArrived(f.Account.Selected!));
        string reconnectedFacts=NpcRangeFacts(f.Database);
        var stale=await f.Quests.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),Context(oldAccount,oldAssets),default);
        Check.True(stale.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);
        Check.Equal(reconnectedFacts,NpcRangeFacts(f.Database));
        before=f.Account.Selected!.Revision;await f.Apply(new LocalQuestCompleteCommand(3162),LocalGameplayStatus.Completed);
        Check.Equal(before+1,f.Account.Selected!.Revision);Check.Equal(experience+250,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[3162]);Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3162));
        Check.Equal(2u,f.Assets.Items.Single().Count);Guid uid=f.Assets.Items.Single().InstanceId;Check.True(uid!=Guid.Empty);
        Check.Equal(1,f.Assets.Receipts["quest:3162"].Grants.Length);
        string claimedFacts=NpcRangeFacts(f.Database);
        var replay=await f.Quests.ExecuteAsync(new LocalQuestCompleteCommand(3162),Context(f.Account,f.Assets),default);
        Check.True(replay.Prepared is null);Check.Equal(250u,((LocalGameplayOutcome)replay.Outcome!).ExperienceAward);
        Check.Equal(claimedFacts,NpcRangeFacts(f.Database));Check.Equal(uid,((LocalGameplayOutcome)replay.Outcome!).Assets!.Items.Single().InstanceId);
        await f.Reconnect();await f.Apply(new LocalQuestCompleteCommand(3162),LocalGameplayStatus.Completed);
        Check.Equal(experience+250,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        await f.Apply(new LocalQuestAcceptCommand(3163),LocalGameplayStatus.Accepted);
    }

    private static async Task QuestNpcRangeTransactions()
    {
        foreach(string channel in new[]{"Accept","33","35"})
        {
            await using var f=await NpcRangeFixture.Create(NpcRangeProfile(channel!="Accept"),channel=="35"?(ushort)1200:(ushort)599);
            SessionCommand command=channel switch {"Accept"=>new LocalQuestAcceptCommand(3162),"33"=>new LocalQuestTriggerCommand(3162,0,0),_=>new LocalPositionCommand(599,124,8)};
            string original=NpcRangeFacts(f.Database);long revision=f.Account.Selected!.Revision;
            var abandoned=await f.Execute(command);Check.True(abandoned.Prepared is not null);
            using(abandoned.Prepared!)
            {
                var preview=NpcRangeProposed(abandoned.Prepared!.Success);Check.True(NpcArrived(preview.Selected!));
                Check.Equal(revision+1,preview.Selected!.Revision);Check.Equal(original,NpcRangeFacts(f.Database));
            }
            Check.Equal(original,NpcRangeFacts(f.Database));
            NpcRangeSql(f.Database,"CREATE TRIGGER fail_npc_range BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic NPC range failure'; END IF; END;");
            var failed=await f.Execute(command);Check.True(failed.Prepared is null);NpcRangePersistenceFailure(failed);Check.Equal(original,NpcRangeFacts(f.Database));
            NpcRangeSql(f.Database,"DROP TRIGGER fail_npc_range;");
            // The real MySQL transaction is already prepared. Inject a proved
            // failure before COMMIT to retain the publication/rollback boundary.
            f.Faults.Arm();
            var commitFailure=await f.Execute(command);Check.True(commitFailure.Prepared is not null);
            using(commitFailure.Prepared!)
            {
                Check.True(NpcArrived(NpcRangeProposed(commitFailure.Prepared!.Success).Selected!));
                var failure=commitFailure.Prepared!.Commit()??throw new InvalidOperationException("Failed NPC arrival commit lost its outcome");
                NpcRangePersistenceFailure(failure);
            }
            Check.Equal(original,NpcRangeFacts(f.Database));
            var committed=await f.Execute(command);
            using(committed.Prepared!)
            {
                Check.True(committed.Prepared is not null);Check.True(committed.Prepared!.Commit() is null);
                f.Account=NpcRangeProposed(committed.Prepared.Success);
            }
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
            Check.True(NpcArrived(f.Account.Selected!));Check.Equal(revision+1,f.Account.Selected!.Revision);
            Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(3162));Check.Equal(0u,f.Account.Selected.Gameplay.Progression.Experience);
            Check.True(f.Assets.Items.IsEmpty);Check.True(f.Assets.Receipts.IsEmpty);
        }
    }

    private static async Task QuestNpcRangeRefusals()
    {
        var pending=NpcRangeProfile(true);
        foreach(var active in new[]{pending.Quests.Active[3162] with {Remaining=[0]},
            pending.Quests.Active[3162] with {ObjectiveHash="OLD-HASH"}})
        {
            await using var f=await NpcRangeFixture.Create(pending with {Quests=pending.Quests with
                {Active=pending.Quests.Active.SetItem(3162,active)}});
            await f.Reject(new LocalQuestCompleteCommand(3162));
        }
        await using(var f=await NpcRangeFixture.Create(pending,599))
        {
            string facts=NpcRangeFacts(f.Database);
            var missingNpc=new LocalQuestsExecutor(f.Store,NpcRangeCatalog(),new ProgressionCatalog(),_=>null,
                new FoundationExecutor(),new NpcRangeRoutes(_=>false));
            var confirm=await missingNpc.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),Context(f.Account,f.Assets),default);
            Check.True(confirm.Prepared is null);Check.Equal(1u,((LocalGameplayOutcome)confirm.Outcome!).Remaining);
            Check.Equal(facts,NpcRangeFacts(f.Database));
            await f.Reject(new LocalQuestCompleteCommand(3162));
            foreach(var command in new SessionCommand[]{new LocalQuestTriggerCommand(3162,0,1),new LocalQuestTriggerCommand(3162,1,0)})
                await f.Reject(command);
            var context=Context(f.Account,f.Assets);
            var wrongOwner=await f.Quests.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),new(Guid.NewGuid(),context.Snapshot),default);
            Check.True(wrongOwner.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)wrongOwner.Outcome!).Result);
            var loading=await f.Quests.ExecuteAsync(new LocalQuestTriggerCommand(3162,0,0),Context(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Assets),default);
            Check.True(loading.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)loading.Outcome!).Result);
            Check.Equal(facts,NpcRangeFacts(f.Database));
        }
        await using(var f=await NpcRangeFixture.Create(pending))
        {
            var stale=f.Account;var assets=f.Assets;await f.Reconnect();string facts=NpcRangeFacts(f.Database);
            var entry=new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),new NpcRangeRoutes(),NpcRangeCatalog());
            var wrongLease=await entry.ExecuteAsync(new LocalPositionCommand(599,124,8),Context(stale,assets),default);
            Check.True(wrongLease.Prepared is null);Check.Equal(LocalEntryStatus.LeaseLost,((LocalEntryOutcome)wrongLease.Outcome!).Status);
            Check.Equal(facts,NpcRangeFacts(f.Database));Check.True(!NpcArrived(f.Account.Selected!));
        }
    }

    private static LocalAccountSnapshot NpcRangeProposed(CommandEffect effect)=>effect.Outcome switch
    {LocalGameplayOutcome gameplay=>gameplay.Account,LocalEntryOutcome entry=>entry.State,_=>throw new InvalidOperationException("Unexpected NPC range outcome")};
    private static void NpcRangePersistenceFailure(CommandEffect effect)
    {
        switch(effect.Outcome)
        {
            case LocalGameplayOutcome gameplay:Check.Equal(LocalGameplayStatus.PersistenceFailure,gameplay.Result);Check.True(gameplay.StateChanges.IsEmpty);break;
            case LocalEntryOutcome entry:Check.Equal(LocalEntryStatus.PersistenceFailure,entry.Status);Check.True(entry.StateChanges.IsEmpty);break;
            default:throw new InvalidOperationException("Unexpected NPC range failure outcome");
        }
    }
    private static void NpcRangeSql(GameplayFixture database,string statement)
    {
        using var db=database.Open();
        using var command=db.CreateCommand();command.CommandText=statement;command.ExecuteNonQuery();
    }
    private static string NpcRangeFacts(GameplayFixture database)
    {
        using var db=database.Open();
        using var command=db.CreateCommand();command.CommandText="SELECT town,area,x,y,direction,state,wire_tail,revision,stats_json,gameplay_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters ORDER BY id";
        using var reader=command.ExecuteReader();Check.True(reader.Read());var facts=new object[reader.FieldCount];reader.GetValues(facts);return JsonSerializer.Serialize(facts);
    }

    private sealed class NpcRangeFixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}
        public required GameplayFixture Database {get;init;}
        public required NpcRangeCommitStore Faults {get;init;}
        public required LocalAccountSnapshot Account {get;set;}
        public required LocalAssetsSnapshot Assets {get;set;}
        private readonly ILocalTownRoutes _routes=new NpcRangeRoutes();
        private static readonly LocalItemTemplate Reward=new(123,LocalItemKind.Stackable,65,150,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64));
        public LocalQuestsExecutor Quests=>new(Faults,NpcRangeCatalog(),new ProgressionCatalog(),id=>id==123?Reward:null,new FoundationExecutor(),_routes);
        private LocalEntryExecutor Entry=>new(Faults,new LocalEntryTests.SyntheticTemplates(),_routes,NpcRangeCatalog());
        public static async Task<NpcRangeFixture> Create(LocalGameplayProfile profile,ushort x=1200)
        {
            var seeded=await Seed("NPCRANGE",true,profile);
            try
            {
                var account=seeded.Account;
                // Seed the isolated SQL fixture directly; PrepareSave intentionally
                // does not persist an arbitrary same-revision level/profile edit.
                NpcRangeSql(seeded,$"UPDATE local_entry_characters SET town=40,area=3,x={x},y=124,level=25;");
                account=await seeded.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
                using(var write=await seeded.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
                {write.Commit();account=write.Proposed;}
                return new(){Store=seeded.Store,Database=seeded,Faults=new(seeded.Store),Account=account,Assets=await seeded.Store.ReadAssetsAsync(account,default)};
            }
            catch {await seeded.DisposeAsync();throw;}
        }
        public ValueTask<CommandEffect> Execute(SessionCommand command)=>command is LocalPositionCommand
            ?Entry.ExecuteAsync(command,Context(Account,Assets),default):Quests.ExecuteAsync(command,Context(Account,Assets),default);
        public async Task Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var outcome=Commit(await Quests.ExecuteAsync(command,Context(Account,Assets),default));Check.Equal(expected,outcome.Result);
            Account=outcome.Account;Assets=outcome.Assets!;
        }
        public async Task Reject(SessionCommand command)
        {
            string facts=NpcRangeFacts(Database);var effect=await Quests.ExecuteAsync(command,Context(Account,Assets),default);
            Check.True(effect.Prepared is null);var outcome=(LocalGameplayOutcome)effect.Outcome!;
            Check.Equal(LocalGameplayStatus.Rejected,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);Check.Equal(facts,NpcRangeFacts(Database));
        }
        public async Task Move(ushort x,ushort y)
        {
            var effect=await Entry.ExecuteAsync(new LocalPositionCommand(x,y,8),Context(Account,Assets),default);using var prepared=effect.Prepared;
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var outcome=(LocalEntryOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalEntryStatus.PositionSaved,outcome.Status);Account=outcome.State;Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public async Task Reconnect()
        {
            await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);
            using(var login=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=Account.Characters.Single()},false,default))
            {select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public async ValueTask DisposeAsync()
        {
            try {await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);}
            finally {await Database.DisposeAsync();}
        }
    }
}
