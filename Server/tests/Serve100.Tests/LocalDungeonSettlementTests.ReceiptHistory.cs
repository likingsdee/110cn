using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static void ReadOnlyAssetPublication(IModuleOutcome outcome,LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        Check.Equal(1,outcome.StateChanges.Length);
        var refreshed=outcome.StateChanges.OfType<LocalAssetsSnapshot>().Single();
        LocalAssetsRules.Validate(refreshed,account);
        Check.True(LocalItemRules.SameAssets(before,refreshed));
        Check.Equal(before.Revision,refreshed.Revision);Check.Equal(before.AccountRevision,refreshed.AccountRevision);
    }
    private static async Task OversizedReceiptHistory()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(105));var token=deadline.Token;
        await using var f=await Seed("oversized-receipt-reuse",token:token);
        await using(var db=await f.OpenSqlAsync(token))await ReceiptReuseMeasurements.SeedOversizedHistory(db,f.Account.Selected!.Id);
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,token);
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Run);
        using var measurements=new ReceiptReuseMeasurements("settlement");
        var samples=new List<ReceiptReuseMeasurements.Sample>();
        samples.Add(await measurements.Measure("death402-command-complete",()=>Kill(f,402)));
        samples.Add(await measurements.Measure("death403-command-complete",()=>Kill(f,403)));
        async Task Run(SessionCommand command,LocalDungeonSettlementStatus status)
            =>Check.Equal(status,(await Execute(f,command)).Result);
        samples.Add(await measurements.Measure("boss-confirmation-command-complete",()=>Run(Boss(),LocalDungeonSettlementStatus.Entered)));
        samples.Add(await measurements.Measure("C46-clear-result-command-complete",()=>Run(Play(),LocalDungeonSettlementStatus.Completed)));
        // A movement revision is allowed to retain the receipt candidate, while storage
        // still checks the current account, owner, revision and database generation.
        var moved=f.Account.Selected! with {X=(ushort)(f.Account.Selected!.X+1),Revision=f.Account.Selected.Revision+1};
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=moved,Characters=[moved]},false,token))
        {write.Commit();f.Account=write.Proposed;}
        Check.True(!f.Assets.Current(f.Account));
        samples.Add(await measurements.Measure("card-layout-after-coordinate-revision-command-complete",()=>Run(new LocalDungeonCardLayoutCommand(),LocalDungeonSettlementStatus.Layout)));
        await using(var db=await f.OpenSqlAsync(token))
            await ReceiptReuseMeasurements.AppendExternalReceipt(db,f.Account.Selected!.Id,"synthetic-scroll-generation-change",token);
        var scrollRefresh=await measurements.Measure("scroll-changed-generation-command-complete",()=>Run(new LocalDungeonCardScrollCommand(),LocalDungeonSettlementStatus.Scroll));
        bool scrollPublished=f.Assets.Receipts.ContainsKey("synthetic-scroll-generation-change");
        samples.Add(await measurements.Measure("scroll-published-generation-command-complete",()=>Run(new LocalDungeonCardScrollCommand(),LocalDungeonSettlementStatus.Scroll)));
        samples.Add(await measurements.Measure("C71-free-card-command-complete",()=>Run(new LocalDungeonFreeCardCommand(),LocalDungeonSettlementStatus.FreeCard)));
        Check.True(f.Assets.Receipts.Count>590);
        samples.Add(await measurements.Measure("C71-free-card-replay-command-complete",()=>Run(new LocalDungeonFreeCardCommand(),LocalDungeonSettlementStatus.FreeCard)));
        await using(var db=await f.OpenSqlAsync(token))
            await ReceiptReuseMeasurements.AppendExternalReceipt(db,f.Account.Selected!.Id,"synthetic-settlement-generation-change",token);
        var refreshed=await measurements.Measure("C72-choice-changed-generation-command-complete",()=>Run(ExitCommand(2,1,2),LocalDungeonSettlementStatus.ChoicePreview));
        bool publishedGeneration=f.Assets.Receipts.ContainsKey("synthetic-settlement-generation-change");
        samples.Add(await measurements.Measure("C72-choice-preview-command-complete",()=>Run(ExitCommand(2,1,2),LocalDungeonSettlementStatus.ChoicePreview)));
        var committed=f.Assets;
        await Sql(f,"CREATE TRIGGER receipt_reuse_return_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='receipt return rollback'");
        try{samples.Add(await measurements.Measure("C72-return-SQL-rollback-command-complete",()=>Run(ExitCommand(2,1),LocalDungeonSettlementStatus.PersistenceFailure)));}
        finally{await Sql(f,"DROP TRIGGER receipt_reuse_return_rollback");}
        Check.True(ReferenceEquals(committed,f.Assets),"Failed return must not replace the committed session receipt snapshot");
        samples.Add(await measurements.Measure("C72-return-command-complete",()=>Run(ExitCommand(2,1),LocalDungeonSettlementStatus.Exited)));
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Recovery!.Current(f.Account));
        var returned=f.Assets;
        samples.Add(await measurements.Measure("C72-return-replay-command-complete",()=>Run(ExitCommand(2,1),LocalDungeonSettlementStatus.ExitReplay)));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,token);
        using(var write=await f.Store.PrepareLoginAsync(Guid.NewGuid(),token)){write.Commit();f.Account=write.Proposed;}
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,token))
        {write.Commit();f.Account=write.Proposed;}
        var restored=await measurements.Measure("reconnect-cold-owner-read",async()=>{var cold=await f.ColdStoreAsync();f.Assets=await cold.ReadAssetsAsync(f.Account,token);});
        Check.Equal(returned.Gold,f.Assets.Gold);Check.Equal(returned.Coin,f.Assets.Coin);Check.Equal(returned.Receipts.Count,f.Assets.Receipts.Count);
        Check.True(f.Assets.Receipts.ContainsKey(resultKey));
        Check.True(scrollPublished,"Read-only card scrolling must publish the validated database generation to its session");
        Check.True(publishedGeneration,"A read-only settlement choice must publish the validated database generation to its session");
        Check.Equal(0,scrollRefresh.HistoryReads);Check.Equal(1,scrollRefresh.SuffixReads);
        Check.Equal(0,refreshed.HistoryReads);Check.Equal(1,refreshed.SuffixReads);
        Check.Equal(1,restored.HistoryReads);
        foreach(var sample in samples)Check.Equal(0,sample.HistoryReads);
    }
}
