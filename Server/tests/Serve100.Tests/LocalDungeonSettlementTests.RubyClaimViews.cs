using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // Synthetic resources award one receipt-backed box per five-floor checkpoint.
    // Equal template IDs deliberately cannot stand in for distinct box sources.
    private static RubyExtensionTests.Catalog RubySingleBoxCatalog()=>new(RubyExtensionTests.Rules() with
    {
        Jumps=[..RubyExtensionTests.Rules().Jumps.Select(row=>row with {Rate=0})],
        HiddenRates=[..RubyExtensionTests.Rules().HiddenRates.Select(row=>row with {Rate=0})]
    });
    private static async Task RubyClaimTown(Fixture f)
    {
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        f.Apply(await new LocalRevivalExecutor(f.Store,new FoundationExecutor()).ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
    }
    private static async Task<Fixture> RubyViewSeed(string name,int boxes,Guid? owner=null)
    {
        var f=await RubyExtendedSeed(name,owner);
        try
        {
            var catalog=RubySingleBoxCatalog();
            while(LocalRubyTreasure.VisibleSlots(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes).Length<boxes)
            {Check.True(LocalRubyCurse.Progress(f.Assets,DateTimeOffset.UtcNow).Cleared<60);await RubyExtendedFloor(f,catalog);}
            await RubyClaimTown(f);Check.Equal(boxes,LocalRubyTreasure.VisibleSlots(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes).Length);
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    internal static async Task RubyClaimViews()
    {
        await using var f=await RubyViewSeed("ruby-claim-views",2);var now=DateTimeOffset.UtcNow;
        Check.Equal(LocalRubyTreasureStatus.Rejected,(await RubyClaim(f,0)).Result);
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
        var view=f.Run.RubyTreasureView!;long revision=f.Assets.Revision;
        // Reopening an unchanged list does not mint a new operation identity.
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
        Check.True(LocalRubyTreasure.SameView(view,f.Run.RubyTreasureView!));Check.Equal(revision,f.Assets.Revision);
        var first=await RubyClaim(f,0);Check.Equal(LocalRubyTreasureStatus.Claimed,first.Result);
        revision=f.Assets.Revision;var afterFirst=f.Assets;
        Check.Equal(LocalRubyTreasureStatus.Replay,(await RubyClaim(f,0)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.True(LocalItemRules.SameAssets(afterFirst,await f.Store.ReadAssetsAsync(f.Account,default)));
        Check.Equal(LocalRubyTreasureStatus.Rejected,(await RubyClaim(f,1)).Result);
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
        var secondView=f.Run.RubyTreasureView!;
        Check.True(!LocalRubyTreasure.SameView(view,secondView));Check.Equal((byte)1,secondView.Claimed);
        Check.True(secondView.Boxes.SequenceEqual(new uint[]{uint.MaxValue,10312271}));
        await Sql(f,"CREATE TRIGGER abort_ruby_second BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='second claim rollback'");
        Check.Equal(LocalRubyTreasureStatus.PersistenceFailure,(await RubyClaim(f,0)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.True(LocalRubyTreasure.SameView(secondView,LocalRubyTreasure.Read(await f.Store.ReadAssetsAsync(f.Account,default),now)));
        await Sql(f,"DROP TRIGGER abort_ruby_second");
        var second=await RubyClaim(f,0);Check.Equal(LocalRubyTreasureStatus.Claimed,second.Result);Check.True(first.Receipt!=second.Receipt);
        Check.Equal((byte)2,LocalRubyTreasure.Read(f.Assets,now).Claimed);
        Check.Equal(2U,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==10312271).Count);
        var cold=await f.ColdStoreAsync();var saved=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,saved));
        Check.Equal(LocalRubyTreasureStatus.Replay,(await RubyClaim(f,0)).Result);
        var receipt=f.Assets.Receipts[second.Receipt!];var proof=JsonSerializer.Deserialize<LocalRubyTreasureClaim>(receipt.Input)!;
        foreach(var altered in new[]{secondView with {Claimed=0},secondView with {Boxes=secondView.Boxes.SetItem(0,10312271)}})
        {
            string key=LocalRubyTreasure.ClaimKey(altered,RubyClaim(0).Body);
            var changed=receipt with {Key=key,Input=JsonSerializer.Serialize(proof with {View=altered})};
            var tampered=f.Assets with {Receipts=f.Assets.Receipts.Remove(receipt.Key).Add(key,changed)};
            Check.Throws<InvalidDataException>(()=>LocalRubyTreasure.Read(tampered,now));
        }
        var currentRun=f.Run;
        f.Run=f.Run with {RubyViewWeek=view.Week-1,RubyTreasureView=view with {Week=view.Week-1}};
        Check.Equal(LocalRubyTreasureStatus.Rejected,(await RubyClaim(f,0)).Result);f.Run=currentRun;
        Check.True(LocalRubyTreasure.Read(saved,now.AddDays(7)).Boxes.IsEmpty);
    }
    internal static async Task RubyClaimFiveVisits()
    {
        await using var f=await RubyExtendedSeed("ruby-five-claim-visits");var catalog=RubySingleBoxCatalog();
        for(int i=0;i<6;i++)
        {
            // Use the production entrance path to freeze the actual selector list.
            var selector=(LocalDungeonOutcome)f.Apply(await RubyExtendedExecutor(f,catalog).ExecuteAsync(new LocalDungeonSelectCommand(0),f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonStatus.SelectorOpened,selector.Result);Check.True(f.Run.RubyTreasureView is not null);
            while(LocalRubyTreasure.VisibleSlots(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes).IsEmpty)
            {Check.True(LocalRubyCurse.Progress(f.Assets,DateTimeOffset.UtcNow).Cleared<60);await RubyExtendedFloor(f,catalog);}
            await RubyClaimTown(f);
            Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
            var before=LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow);Check.Equal(1,LocalRubyTreasure.VisibleSlots(before.Boxes).Length);
            var claim=await RubyClaim(f,0);
            Check.Equal(i<5?LocalRubyTreasureStatus.Claimed:LocalRubyTreasureStatus.Rejected,claim.Result);
            Check.Equal((byte)Math.Min(i+1,5),LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Claimed);
            if(i<5)
            {
                long revision=f.Assets.Revision;Check.Equal(LocalRubyTreasureStatus.Replay,(await RubyClaim(f,0)).Result);Check.Equal(revision,f.Assets.Revision);
                Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
                Check.Equal(LocalRubyTreasureStatus.Rejected,(await RubyClaim(f,0)).Result);
            }
        }
        Check.Equal(5U,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==10312271).Count);
        Check.Equal(5,f.Assets.Receipts.Keys.Count(key=>key.StartsWith("ruby-treasure-v3:",StringComparison.Ordinal)));
    }
    internal static async Task RubyClaimHistory()
    {
        foreach(bool legacy in new[]{false,true})
        {
            await using var f=await RubyViewSeed("ruby-claim-history-"+legacy,2);
            await RubyClaim(f);var claimed=await RubyClaim(f,0);var receipt=f.Assets.Receipts[claimed.Receipt!];
            var proof=JsonSerializer.Deserialize<LocalRubyTreasureClaim>(receipt.Input)!;
            byte[] body=legacy?RubyExtensionTests.CompoundBody(0):RubyExtensionTests.Selection(0);
            string key=legacy?$"ruby-treasure:{proof.Week}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body))}":LocalRubyTreasure.ClaimKey(proof.Week,[..body]);
            var historical=proof with {Policy=legacy?LocalRubyTreasure.LegacyPolicy:LocalRubyTreasure.PreviousPolicy,Body=Convert.ToBase64String(body),View=null};
            var receipts=f.Assets.Receipts.Remove(receipt.Key).Add(key,receipt with {Key=key,Input=JsonSerializer.Serialize(historical)});
            // Convert only this synthetic ledger's representation, keeping the
            // real clear sources, committed UIDs and original receipt revision.
            await SaveReceipts(f,receipts);
            var cold=await f.ColdStoreAsync();f.Assets=await cold.ReadAssetsAsync(f.Account,default);
            Check.Equal((byte)1,LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Claimed);
            Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
            Check.Equal(LocalRubyTreasureStatus.Claimed,(await RubyClaim(f,0)).Result);
            var saved=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
            Check.Equal((byte)2,LocalRubyTreasure.Read(saved,DateTimeOffset.UtcNow).Claimed);
            Check.Equal(2U,LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==10312271).Count);
            Check.Equal(JsonSerializer.Serialize(receipts[key]),JsonSerializer.Serialize(saved.Receipts[key]));
        }
    }
    internal static async Task RubyClaimUncertain()
    {
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await RubyViewSeed("ruby-claim-uncertain",2,owner.Id);var before=f.Assets;var oldAccount=f.Account;
        var cause=new IOException("Synthetic Ruby claim COMMIT result lost");
        bootstrap.Fixture=f;bootstrap.Inner=RubyTreasures(f,new UnknownStore(f.Store,cause));
        await owner.SubmitAsync(new SyntheticBootstrapCommand());await owner.SubmitAsync(RubyClaim());
        Exception? caught=null;try{await owner.SubmitAsync(RubyClaim(0));}catch(Exception error){caught=error;}
        Check.True(ReferenceEquals(cause,caught));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(cause,owner.UncertainCommit!.Cause));
        Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await f.ColdStoreAsync();
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await cold.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters[0]},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);f.Run=LocalDungeonState.Empty;
        Check.Equal((byte)1,LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Claimed);
        Check.Equal(1U,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==10312271).Count);
        long revision=f.Assets.Revision;Check.Equal(LocalRubyTreasureStatus.Rejected,(await RubyClaim(f,0)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);
        Check.Equal(LocalRubyTreasureStatus.Claimed,(await RubyClaim(f,0)).Result);
        Check.Equal((byte)2,LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Claimed);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(oldAccount,default));
    }
}
