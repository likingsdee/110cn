using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WisdomTicketTests
{
    private static async Task PartyReceipts()
    {
        await using var fixture=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2);
        var roster=fixture.World.For(fixture.Leader)!;
        var id=Guid.NewGuid();
        var room=new LocalDungeonRoom(0,0,100,[]);
        var commits=ImmutableArray.CreateBuilder<LocalGuildPartyDungeonMemberCommit>();
        foreach(var player in fixture.Players)
        {
            await player.Change(c=>c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Cleared=c.Gameplay.Quests.Cleared.SetItem(12177,1)}}},fixture.Store);
            var owner=player.Account;var original=owner.Selected!;
            var stone=Item(LocalWisdomRules.Ticket,36,121);
            var before=fixture.Store.Accounts[owner.Account].Assets with {Items=[stone]};
            var equipment=new LocalDungeonDropReward(0,new((uint)(11000+original.Id),LocalItemKind.Weapon,9,64,12,1,45,1,1,new('D',64)),123,45);
            var reward=new LocalWisdomReward(LocalWisdomRules.BoostedPolicy,new('B',64),11000,2,equipment){PillarRewards=true};
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,96,0,0,0,room)
                {ResourceHash=new('C',64),Difficulty=1,EntryTicketCount=18,EntryFatigueCost=8,WisdomReward=reward};
            var selector=new LocalDungeonState(owner.OwnerGuid,owner.Epoch,original.Id,LocalDungeonPhase.Selecting,
                LocalWisdomRules.Gate,[LocalWisdomRules.Dungeon],null,0){PartyMemberCount=2,SharedPartyGeneration=roster.Generation};
            var run=selector with {Definition=definition,Phase=LocalDungeonPhase.Loading,Room=room,RunId=id,Seed=555,
                PartyCombatMembers=roster.Members.Select(m=>m.Identity.Character).ToImmutableArray(),
                PartyCombatSlots=roster.Members.Select(m=>m.Slot).ToImmutableArray()};
            var character=original with {Gameplay=original.Gameplay with {Progression=LocalProgressionRules.ChargeFatigue(
                original.Gameplay.Progression,DateTimeOffset.UtcNow,true,cost:definition.EntryFatigueCost)}};
            var debits=LocalWisdomRules.EntryDebits(before,18);
            var input=new LocalWisdomEntryInput(reward.Policy,owner.OwnerGuid,owner.Epoch,original.Id,id,definition.Id,
                definition.ResourceHash,definition.ResourceVariant,definition.Difficulty,18,run.Seed,reward,debits);
            var assets=LocalAssetMutations.PlanChange(owner,before,debits,[],new(),new(LocalWisdomRules.EntryKey(id),
                JsonSerializer.Serialize(input),"admitted"),character);
            commits.Add(new(owner,before,character,assets,selector,run));
        }
        var plans=commits.ToImmutable();var first=plans[0];var second=plans[1];
        var enter=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0){Difficulty=1};
        LocalOperationHopePartyWrites.Validate(roster,enter,plans);
        Check.Equal(18U,first.Assets.Items.Single().Count);
        Check.True(first.NextRun.Definition!.WisdomReward!.Reward!=second.NextRun.Definition!.WisdomReward!.Reward);
        void Reject(LocalGuildPartyDungeonMemberCommit changed)=>
            Check.Throws<InvalidDataException>(()=>LocalOperationHopePartyWrites.Validate(roster,enter,[first,changed]));
        Reject(second with {Assets=second.Assets with {Items=second.Before.Items}});
        Reject(second with {Character=second.Expected.Selected!});
        Reject(second with {NextRun=second.NextRun with {Definition=first.NextRun.Definition}});
        Reject(second with {Assets=second.Assets with {Receipts=first.Assets.Receipts}});

        using var prepared=await fixture.Store.PrepareSharedPartyGameplayAsync(roster,enter,plans,default);
        var saved=prepared.ProposedMembers[1];var own=second.NextRun with {Phase=LocalDungeonPhase.Ready};
        LocalWisdomRules.RequireEntry(saved.Assets,own);
        var change=new LocalGuildPartyDungeonMemberCommit(saved.Account,saved.Assets,saved.Account.Selected!,saved.Assets,own,own);
        var tick=new LocalDungeonLuckTickCommand(own.CharacterId,0);
        LocalOperationHopePartyWrites.Validate(roster,tick,[change]);
        Check.Throws<InvalidDataException>(()=>LocalOperationHopePartyWrites.Validate(roster,tick,
            [change with {NextRun=own with {Definition=first.NextRun.Definition}}]));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(prepared.ProposedMembers[0].Assets,own));
        var drop=LocalDungeonDropRules.Freeze(own,room,402,own.CharacterId,[own.Definition!.WisdomReward!.Reward!]).Single();
        var swapped=own with {GroundDrops=own.GroundDrops.Add(drop.ObjectKey,drop)};
        var invalidPickup=new LocalDungeonPickupCommand(drop.ObjectKey,new byte[20].ToImmutableArray());
        Check.Throws<InvalidDataException>(()=>LocalOperationHopePartyWrites.Validate(roster,invalidPickup,
            [change with {NextRun=swapped}]));
        Check.Throws<InvalidDataException>(()=>LocalOperationHopePartyWrites.Validate(roster,invalidPickup,
            [change with {BeforeRun=swapped}]));
    }
}
