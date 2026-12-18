using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;
internal static partial class DungeonDropTests
{
    private static LocalDungeonDropReward ArtifactReward=>new(0,null,123456789,45)
        {Artifact=new(64501,LocalSpecialItemKind.PetArtifact,29,45,1,ushort.MaxValue,new('A',64)){InitialSealed=true}};
    private static async Task ArtifactPickup()
    {
        await using var f=await Fixture.Create([ArtifactReward]);var drop=f.Run.GroundDrops.Values.Single();
        var command=Pickup(drop.ObjectKey);long revision=f.Account.Selected!.Revision;
        var abandoned=await f.Execute(command);Check.True(abandoned.Prepared is not null,((LocalDungeonPickupOutcome?)abandoned.Outcome)?.Reason??"Pickup preparation missing");abandoned.Prepared!.Dispose();
        Check.True((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        await Sql(f.Database,"CREATE TRIGGER reject_artifact BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic artifact failure'");
        Rejected(await f.Execute(command));await Sql(f.Database,"DROP TRIGGER reject_artifact");
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(1,(await f.Store.ReadAssetsAsync(f.Account,default)).Receipts.Count);
        await f.Commit(command);var item=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.True(item.InstanceId!=Guid.Empty&&item.Artifact!.DetailId!=Guid.Empty&&item.InstanceId!=item.Artifact.DetailId);
        Check.Equal((byte)7,item.Location);Check.Equal((ushort)160,item.Slot);Check.Equal(123456789U,item.Attributes.QualitySeed);
        Check.Equal((byte)1,item.Attributes.Binding);Check.True(f.Assets.Items.IsEmpty&&f.Assets.Weapons.IsEmpty);
        string key=LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,drop.ObjectKey);
        Check.True(LocalSpecialAssetsRules.Same(item,f.Assets.Receipts[key].SpecialGrants.Single()));
        Check.True(f.Assets.Receipts[key].Grants.IsEmpty);
        var restored=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.Same(item,restored.Selected!.Gameplay.SpecialAssets.Items.Single()));
        var moved=item with {Slot=161};var c=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=new([moved])}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var replay=(LocalDungeonPickupOutcome)(await f.Execute(command)).Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Replay,replay.Result);Check.True(replay.StateChanges.IsEmpty);
        Check.Equal((ushort)160,replay.SpecialGranted!.Slot);Check.Equal((ushort)161,replay.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Slot);
        await using var full=await Fixture.Create([ArtifactReward]);
        var grant=LocalGiftSpecialRewards.Artifact(ArtifactReward.Artifact!,DateTimeOffset.UnixEpoch,123456789);
        var filled=LocalSpecialAssetsRules.PlanGrant(full.Account.Selected!.Gameplay,Enumerable.Repeat(grant,56).ToImmutableArray());
        using(var write=await full.Store.PrepareGameplayChangeAsync(full.Account,full.Assets,full.Account.Selected with {Gameplay=filled},full.Assets,default))
        {write.Commit();full.Account=write.ProposedAccount;full.Assets=write.ProposedAssets;}
        Rejected(await full.Execute(Pickup(full.Run.GroundDrops.Keys.Single())));
        Check.Equal(56,full.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(1,full.Run.GroundDrops.Count);
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ArtifactReward with {Gold=1}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ArtifactReward with {StackCount=2}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ArtifactReward with {Artifact=ArtifactReward.Artifact! with {DailyDeletion=true}}));
    }
    private static async Task ArtifactUnknownCommit()
    {
        var fault=new IOException("Synthetic lost artifact commit response");
        var bootstrap=new Bootstrap();await using var owner=new GameSession(4,bootstrap);
        await using var f=await Fixture.Create([ArtifactReward],owner.Id);bootstrap.Attach(f,fault);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticDungeonDropBootstrap"));
        Exception? caught=null;try{await owner.SubmitAsync(Pickup(f.Run.GroundDrops.Keys.Single()));}catch(Exception e){caught=e;}
        Check.True(ReferenceEquals(fault,caught));Check.True(!owner.Snapshot.Active);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        var reopened=await f.ColdStoreAsync();
        var actual=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await reopened.ReadAssetsAsync(actual,default);Check.Equal(1,actual.Selected!.Gameplay.SpecialAssets.Items.Length);
        var receipt=assets.Receipts.Single(p=>p.Key.StartsWith("dungeon-pickup:")).Value;
        Check.True(LocalSpecialAssetsRules.Same(actual.Selected.Gameplay.SpecialAssets.Items.Single(),receipt.SpecialGrants.Single()));
        Check.Equal(2,assets.Receipts.Count);
    }
}
