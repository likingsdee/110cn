using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonStoreTests
{
    private static async Task CheckpointAdmission()
    {
        await using var first=new GameSession(8,new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var second=new GameSession(8,new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var fixture=await Fixture.Create([first.Id,second.Id]);
        var account=fixture.Members[0].Account;var assets=fixture.Members[0].Assets!;
        var room=new LocalDungeonRoom(0,0,100,[]);
        var definition=new LocalDungeonDefinition(42,1,0,0,0,room){ResourceHash=new('A',64)};
        var solo=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,11,[42],definition)
            {RunId=Guid.NewGuid(),Room=room};
        var checkpoint=LocalDungeonCheckpoint.Capture(account.Selected!,solo);
        using(var seed=await fixture.Store.PrepareGameplayChangeAsync(account,assets,checkpoint,assets,fixture.Token))
        {seed.Commit();fixture.Replace(new(seed.ProposedAccount,seed.ProposedAssets));}
        GameSession[] sessions=[first,second];
        var roster=new LocalPartyRoster(1,Guid.NewGuid(),1,first.Id,LocalPartyPreferences.Default,
            fixture.Members.Select((member,index)=>new LocalPartyMember(new(sessions[index],member.Account.Account,
                member.Account.OwnerGuid,member.Account.Epoch,member.Account.Selected!.Id,1,1),(byte)index)).ToImmutableArray());
        Guid runId=Guid.NewGuid();
        var plans=fixture.Members.Select(member=>
        {
            var cost=Plan(member);var before=new LocalDungeonState(member.Account.OwnerGuid,member.Account.Epoch,member.Account.Selected!.Id,
                LocalDungeonPhase.Selecting,11,[42]){SharedPartyGeneration=roster.Generation,PartyMemberCount=2};
            var entered=before with {Phase=LocalDungeonPhase.Loading,Definition=definition,Room=room,RunId=runId,RequestedDungeon=42};
            return new LocalGuildPartyDungeonMemberCommit(cost.Expected,cost.Before,
                cost.Character with {Gameplay=cost.Character.Gameplay with {DungeonCheckpoint=null}},cost.Assets,before,entered);
        }).ToImmutableArray();
        var command=new LocalDungeonEnterCommand(42,true,0);string retained=await fixture.Facts();
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var unqualified=await fixture.Store.PreparePartyDungeonAsync(plans.Select(member=>new LocalPartyDungeonMemberCommit(
            member.Expected,member.Before,member.Character,member.Assets)).ToImmutableArray(),fixture.Token);});
        var old=plans[0].Expected.Selected!.Gameplay.DungeonCheckpoint!;
        foreach(var invalid in new[]{
            plans.SetItem(0,plans[0] with {Character=plans[0].Character with {Gameplay=plans[0].Character.Gameplay with {DungeonCheckpoint=old}}}),
            plans.SetItem(0,plans[0] with {Character=plans[0].Character with {Gameplay=plans[0].Character.Gameplay with {DungeonCheckpoint=old with {ElapsedMilliseconds=1}}}}),
            plans.SetItem(1,plans[1] with {Character=plans[1].Character with {Gameplay=plans[1].Character.Gameplay with {DungeonCheckpoint=old}}}),
            plans.SetItem(0,plans[0] with {BeforeRun=plans[0].BeforeRun with {Phase=LocalDungeonPhase.Ready}}),
            plans.SetItem(0,plans[0] with {NextRun=plans[0].NextRun with {Phase=LocalDungeonPhase.Ready}}),
            plans.SetItem(0,plans[0] with {BeforeRun=plans[0].BeforeRun with {SharedPartyGeneration=Guid.NewGuid()}}),
            plans.SetItem(0,plans[0] with {NextRun=plans[0].NextRun with {RequestedDungeon=43}})})
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var rejected=await fixture.Store.PreparePartyDungeonEntryAsync(roster,command,invalid,fixture.Token);});
            Check.Equal(retained,await fixture.Facts());
        }
        using(var abandoned=await fixture.Store.PreparePartyDungeonEntryAsync(roster,command,plans,fixture.Token)){}
        Check.Equal(retained,await fixture.Facts());
        await fixture.Sql($"CREATE TRIGGER fail_checkpoint_last BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={plans[^1].Character.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='checkpoint rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var failed=await fixture.Store.PreparePartyDungeonEntryAsync(roster,command,plans,fixture.Token);});
            Check.Equal(retained,await fixture.Facts());
        }
        finally{await fixture.Sql("DROP TRIGGER fail_checkpoint_last");}
        using(var committed=await fixture.Store.PreparePartyDungeonEntryAsync(roster,command,plans,fixture.Token))
        {
            committed.Commit();
            foreach(var result in committed.ProposedMembers)
            {
                var cold=await fixture.Cold().ReadSocialParticipantAsync(result.Account,fixture.Token);
                Check.True(cold.Account.Selected!.Gameplay.DungeonCheckpoint is null);
                Check.Equal(result.Account.Selected!.Gameplay.Progression.Fatigue,cold.Account.Selected.Gameplay.Progression.Fatigue);
                Check.True(LocalItemRules.SameAssets(result.Assets,cold.Assets!));
            }
        }
    }
}
