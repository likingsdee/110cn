using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalEvildomWarCombatMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Evildom MySQL complete cohort monster death rolls back together and cold reads one actual clear",()=>Transaction(false));
        yield return("Evildom MySQL wide destroy objective retains full source through rollback commit and cold read",()=>Transaction(true));
        yield return("Evildom MySQL self death rolls back safely and the dead real member keeps the shared committed kill",()=>Transaction(false,true));
    }
    private static async Task Transaction(bool destroy,bool deadRecipient=false)
    {
        await using var f=await LocalEvildomWarAdmissionMySqlTests.Fixture.Create();var admission=f.Plan();
        ImmutableArray<LocalPartyDungeonMemberResult> admitted;
        using(var entry=await f.Store.PrepareAdmissionAsync(admission,f.Token)){entry.Commit();admitted=entry.ProposedMembers;}
        var common=admission[0].Context;Guid scene=Guid.NewGuid();
        var room=new LocalDungeonRoom(0,0,500122,[new(42,95,3)]){PassiveObjectCodes=destroy?[109049759]:[]};
        var definition=new LocalDungeonDefinition(5417,95,0,0,0,room)
            {Rooms=[room],ResourceHash=new('B',64),EntryFatigueCost=0,RoomFatigueCost=0,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,
                EvildomClearCondition=destroy?new(true,109049759,1):null};
        uint code=destroy?109049759U:402;ushort owner=destroy?ushort.MaxValue:admitted[0].Account.Selected!.Id;
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,code);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
        var report=new LocalDungeonDeathCommand(code,owner,body.ToImmutableArray());
        var witness=new LocalEvildomWarCombatWitness(common.ChallengeId,common.PartyGeneration,common.PartyVersion,1,5,
            admitted[0].Account.OwnerGuid,admitted[0].Account.Selected!.Id,common.Members);
        var plans=ImmutableArray.CreateBuilder<LocalEvildomWarCombatMember>();var quests=new Quests();
        for(int i=0;i<admitted.Length;i++)
        {
            var current=admitted[i];var account=current.Account;var assets=current.Assets;
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,154,[],definition,common.Seed)
                {RunId=scene,Room=room,ActorFirst=402,RewardLevel=account.Selected.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),SharedPartyGeneration=common.PartyGeneration,PartyMemberCount=4,
                    EvildomWarProof=new(common.ChallengeId,common.PartyGeneration,account.OwnerGuid,account.Epoch,account.Selected.Id,
                        admission[i].Context.SelectionGeneration,scene,0,definition.ResourceHash)};
            if(deadRecipient&&i==1)
            {
                var capture=new LocalPartyDungeonPlanningStore(f.Store);var command=new LocalPlayerDeathCommand(10,20,account.Selected!.Id);
                var executor=new LocalRevivalExecutor(capture,new FoundationExecutor());
                var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run));
                var effect=await executor.ExecuteAsync(command,new(account.OwnerGuid,snapshot),f.Token);
                using var prepared=effect.Prepared??throw new InvalidOperationException("Self death planning was rejected");
                var outcome=(LocalRevivalOutcome)prepared.Success.Outcome!;var captured=capture.Plan!;
                var life=LocalEvildomWarLifeMember.Freeze(new(account,assets,run,command,captured.Character,captured.Assets,outcome.Run));
                string unchanged=await f.Facts();using(var abandoned=await f.Store.PrepareLifecycleAsync([life],f.Token)){}
                Check.Equal(unchanged,await f.Facts());
                await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await f.Store.PrepareLifecycleAsync([life with {Assets=life.Assets with {Gold=1}}],f.Token);});
                await f.Sql($"CREATE TRIGGER fail_evildom_life BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={account.Selected.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='evildom life rollback'; END IF; END");
                try {await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareLifecycleAsync([life],f.Token);});Check.Equal(unchanged,await f.Facts());}
                finally {await f.Sql("DROP TRIGGER fail_evildom_life");}
                using var lifeWrite=await f.Store.PrepareLifecycleAsync([life],f.Token);lifeWrite.Commit();
                account=lifeWrite.ProposedMembers[0].Account;assets=lifeWrite.ProposedMembers[0].Assets;run=outcome.Run;
                Check.Equal(0U,account.Selected!.Gameplay.Progression.Hp);Check.True(run.Death is not null);
                admitted=admitted.SetItem(i,new(account,assets));
            }
            if(destroy)
            {
                var plan=LocalEvildomWarObjectClearProof.Plan(account,assets,run,report,witness,quests);
                var proof=new LocalBattlePassCombatProof(run,plan.Run,room,0,quests){EvildomObject=new(run,plan.Run,report,witness,quests)};
                var outcome=new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,plan.Assets,plan.Run,Apply:true)
                    {PassiveObjectCode=code,DungeonClearCommitted=true};
                plans.Add(LocalEvildomWarCombatMember.Freeze(new(account,assets,plan.Character,plan.Assets,outcome,proof,null)));
            }
            else
            {
                var capture=new LocalPartyDungeonPlanningStore(f.Store);
                var executor=new LocalDungeonCombatExecutor(capture,quests,new Progression(),new Experience(),new FoundationExecutor(),enabled:true,
                    enableServerQuestDropRolls:false);
                var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run));
                var effect=await executor.ExecuteAsync(report with {EvildomParty=witness},new(account.OwnerGuid,snapshot),f.Token);
                using var prepared=effect.Prepared??throw new InvalidOperationException("Combat planning was rejected");
                var outcome=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;var plan=capture.Plan!;
                plans.Add(LocalEvildomWarCombatMember.Freeze(new(account,assets,plan.Character,plan.Assets,outcome,capture.BattlePass,null)));
            }
        }
        var members=plans.ToImmutable();string before=await f.Facts();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await f.Store.PrepareCombatAsync(members.RemoveAt(3),f.Token);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await f.Store.PrepareCombatAsync(members.SetItem(0,members[0] with {Assets=members[0].Assets with {Gold=1}}),f.Token);});
        using(var abandoned=await f.Store.PrepareCombatAsync(members,f.Token)){}
        Check.Equal(before,await f.Facts());
        await f.Sql($"CREATE TRIGGER fail_evildom_combat BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={members[^1].Expected.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='evildom combat rollback'; END IF; END");
        try
        {await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareCombatAsync(members,f.Token);});Check.Equal(before,await f.Facts());}
        finally{await f.Sql("DROP TRIGGER fail_evildom_combat");}
        using var write=await f.Store.PrepareCombatAsync(members,f.Token);write.Commit();
        var cold=new MySqlStateStore(f.Lease);
        for(int i=0;i<members.Length;i++)
        {
            var actual=await cold.ReadSocialParticipantAsync(write.ProposedMembers[i].Account,f.Token);
            Check.Equal(admitted[i].Assets.Revision+1,actual.Assets!.Revision);
            Check.True(LocalItemRules.SameAssets(write.ProposedMembers[i].Assets,actual.Assets));
            var run=members[i].Outcome.Run;
            if(deadRecipient&&i==1){Check.Equal(0U,actual.Account.Selected!.Gameplay.Progression.Hp);Check.True(run.Death is not null);}
            if(destroy)LocalEvildomWarObjectClearProof.ReadCommitted(actual.Account,actual.Assets,run,report);
            else Check.True(LocalDungeonCombatRules.ReadCommittedDeath(actual.Account,actual.Assets,run,room,402).DungeonCleared);
        }
        string committed=await f.Facts();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareCombatAsync(members,f.Token);});
        Check.Equal(committed,await f.Facts());
    }
    private sealed class Quests : ILocalQuestCatalog
    {public ImmutableArray<LocalQuestDefinition> All=>[];public LocalQuestDefinition? Get(ushort id)=>null;public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;}
    private sealed class Progression : ILocalProgressionCatalog
    {public long ThresholdForNext(byte level)=>long.MaxValue;public ushort SkillPointsAtLevel(byte level)=>0;public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;}
}
