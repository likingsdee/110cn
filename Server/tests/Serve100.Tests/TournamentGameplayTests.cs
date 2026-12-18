using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class TournamentGameplayTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Tournament four-round actor prefix and fixed material claim share committed SQLite proofs",RoundsAndClaim);
    }
    internal static LocalDungeonDefinition Definition(uint id=123)
    {
        uint map=id==123?95265U:95266U;
        var source=new LocalTournamentDefinition(map,75,Enumerable.Range(1,15)
            .Select(i=>new LocalTournamentEnemy((uint)i,300,"Opponent "+i)).ToImmutableArray(),id==123?3329U:3323U);
        return new(id,75,0,0,0,new(0,0,map,[]))
        {Difficulty=2,DisableDrops=true,DisableExperience=true,UsesOrdinaryRewards=false,ResourceHash=new('A',64),Tournament=source};
    }
    private sealed class Items : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is 3329 or 3323
            ?new(id,LocalItemKind.Stackable,104,135,ushort.MaxValue,999,0,1,ushort.MaxValue,new('B',64)):null;
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('C',64);
        public uint Reward(uint monsterLevel,uint characterLevel,uint type,decimal multiplier)=>throw new InvalidOperationException("Tournament EXP must be disabled");
    }
    private static async Task RoundsAndClaim()
    {
        var definition=LocalTournamentRules.Freeze(Definition(),12345);
        var same=LocalTournamentRules.Freeze(Definition(),12345);
        Check.True(definition.Start.Monsters.SequenceEqual(same.Start.Monsters));
        Check.Equal(4,definition.Start.Monsters.Length);Check.Equal(4,definition.Start.Monsters.Select(m=>m.Code).Distinct().Count());
        Check.True(definition.Start.Monsters.All(m=>m.Level==75&&m.Type==0));
        Check.Equal(15,definition.Tournament!.Bracket.Length);
        Check.Throws<InvalidDataException>(()=>LocalTournamentRules.Freeze(Definition() with {DisableExperience=false},1));
        string file=Path.Combine(Program.Work,"TOURNAMENT-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,0,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"TOURNAMENT",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var quest=LocalQuestCatalog.Parse(3145,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","95265\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n123 -1\n[/dungeon info]\n");
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,quest,quests);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var allocation=new LocalDungeonActorSpace(account.OwnerGuid).Reserve(account.OwnerGuid,definition);
        Check.Equal(406,allocation.Next.NextActor);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,16,[123U],definition)
        {RunId=Guid.NewGuid(),ActorFirst=allocation.First,Room=definition.Start,RewardLevel=75,StartedAtTimestamp=Stopwatch.GetTimestamp(),
            InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        var combat=new LocalDungeonCombatExecutor(store,quests,
            new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        var rewards=new LocalTournamentExecutor(store,new Items(),new FoundationExecutor());
        LocalDungeonDeathCommand Death(int round)
        {
            ushort actor=checked((ushort)(allocation.First+round));byte[] body=new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),account.Selected!.Id);
            body[30]=1;return new(actor,account.Selected.Id,body.ToImmutableArray());
        }
        async Task DenyReward(SessionCommand command)
        {
            var denied=await rewards.ExecuteAsync(command,Context(),default);Check.True(denied.Prepared is null);
            Check.Equal(LocalTournamentStatus.Rejected,((LocalTournamentOutcome)denied.Outcome!).Result);
        }
        void Trigger(bool enabled)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString());db.Open();using var sql=db.CreateCommand();
            sql.CommandText=enabled?"CREATE TRIGGER tournament_failure BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'tournament failure'); END;":"DROP TRIGGER tournament_failure";
            sql.ExecuteNonQuery();
        }
        await DenyReward(new LocalTournamentCardsCommand());
        Check.Throws<InvalidDataException>(()=>LocalTournamentRules.Validate(run with {DeadActors=ImmutableHashSet.Create((ushort)403)}));
        for(int i=0;i<4;i++)
        {
            if(i<3)
            {
                var future=await combat.ExecuteAsync(Death(i+1),Context(),default);
                Check.True(future.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)future.Outcome!).Result);
            }
            if(i is 0 or 3)
            {
                Trigger(true);var failed=await combat.ExecuteAsync(Death(i),Context(),default);Trigger(false);
                Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
                Check.Equal(i,run.DeadActors.Count);Check.True(!run.DungeonCleared);
                Check.Equal(i,(await store.ReadAssetsAsync(account,default)).Receipts.Count);
                Check.Equal(1U,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Gameplay.Quests.Active[3145].Remaining[0]);
            }
            var effect=await combat.ExecuteAsync(Death(i),Context(),default);Check.True(effect.Prepared is not null);
            using(effect.Prepared!)
            {
                var next=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.Equal(i,run.DeadActors.Count);
                Check.True(effect.Prepared.Commit() is null);account=next.Account;assets=next.Assets!;run=next.Run;
            }
            Check.Equal(i+1,run.DeadActors.Count);Check.Equal(i==3,run.DungeonCleared);Check.Equal(i==3,run.ClearedRooms.Contains((0,0)));
            Check.Equal(i==3?0U:1U,account.Selected!.Gameplay.Quests.Active[3145].Remaining[0]);
            var replay=await combat.ExecuteAsync(Death(i),Context(),default);Check.True(replay.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
            if(i<3)await DenyReward(new LocalTournamentClaimCommand(0,0));
        }
        Check.Equal(4,LocalTournamentRules.Proof(account,assets,run).Length);Check.True(run.MonsterExperienceTotals.All(value=>value==0));
        Check.Equal(0U,account.Selected!.Gameplay.Progression.Experience);Check.Equal((ushort)0,account.Selected.Gameplay.Progression.Fatigue);
        var cards=await rewards.ExecuteAsync(new LocalTournamentCardsCommand(),Context(),default);
        Check.True(cards.Prepared is null);Check.Equal(LocalTournamentStatus.Cards,((LocalTournamentOutcome)cards.Outcome!).Result);
        await DenyReward(new LocalTournamentClaimCommand(1,0));await DenyReward(new LocalTournamentClaimCommand(0,2));
        Trigger(true);var failedClaim=await rewards.ExecuteAsync(new LocalTournamentClaimCommand(0,1),Context(),default);Trigger(false);
        Check.True(failedClaim.Prepared is null);Check.Equal(LocalTournamentStatus.PersistenceFailure,((LocalTournamentOutcome)failedClaim.Outcome!).Result);
        Check.True((await store.ReadAssetsAsync(account,default)).Items.IsEmpty);Check.Equal(4,assets.Receipts.Count);
        var claim=await rewards.ExecuteAsync(new LocalTournamentClaimCommand(0,1),Context(),default);Check.True(claim.Prepared is not null);
        using(claim.Prepared!)
        {
            Check.True(assets.Items.IsEmpty);var next=(LocalTournamentOutcome)claim.Prepared!.Success.Outcome!;
            Check.True(claim.Prepared.Commit() is null);account=next.Account;assets=next.Assets!;
        }
        Check.Equal(1U,assets.Items.Single().Count);Check.Equal(3329U,assets.Items.Single().Template.TemplateId);
        Check.Equal(5,assets.Receipts.Count);long revision=assets.Revision;
        var repeated=await rewards.ExecuteAsync(new LocalTournamentClaimCommand(0,1),Context(),default);
        Check.True(repeated.Prepared is null);Check.Equal(LocalTournamentStatus.Replay,((LocalTournamentOutcome)repeated.Outcome!).Result);
        Check.Equal(revision,((LocalTournamentOutcome)repeated.Outcome!).Assets!.Revision);
        await DenyReward(new LocalTournamentClaimCommand(0,0));
        var reopened=new SqliteStateStore(file);await reopened.InitializeLocalEntryAsync(default);
        var durable=await reopened.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var durableAssets=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(assets.Items.Single().InstanceId,durableAssets.Items.Single().InstanceId);Check.Equal(1U,durableAssets.Items.Single().Count);
        Check.Equal(assets.Receipts[LocalTournamentRules.ClaimKey(run)].Input,durableAssets.Receipts[LocalTournamentRules.ClaimKey(run)].Input);
        assets=assets with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty};
        var durableCards=await rewards.ExecuteAsync(new LocalTournamentCardsCommand(),Context(),default);
        Check.Equal(LocalTournamentStatus.Cards,((LocalTournamentOutcome)durableCards.Outcome!).Result);
        Check.Equal(5,((LocalTournamentOutcome)durableCards.Outcome!).Assets!.Receipts.Count);
        var durableReplay=await rewards.ExecuteAsync(new LocalTournamentClaimCommand(0,1),Context(),default);
        Check.True(durableReplay.Prepared is null);Check.Equal(LocalTournamentStatus.Replay,((LocalTournamentOutcome)durableReplay.Outcome!).Result);
        assets=((LocalTournamentOutcome)durableReplay.Outcome!).Assets!;
        run=run with {RunId=Guid.NewGuid()};await DenyReward(new LocalTournamentClaimCommand(0,1));
        using(var takeover=await store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        var retired=await rewards.ExecuteAsync(new LocalTournamentCardsCommand(),Context(),default);
        Check.Equal(LocalTournamentStatus.LeaseLost,((LocalTournamentOutcome)retired.Outcome!).Result);Check.True(retired.Prepared is null);
    }
}
