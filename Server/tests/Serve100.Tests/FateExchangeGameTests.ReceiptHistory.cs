using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class FateExchangeGameTests
{
    private static async Task ReceiptSnapshotQuery()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(75));var token=deadline.Token;
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);
        await using(var db=await f.Open())await ReceiptReuseMeasurements.SeedOversizedHistory(db,f.Account.Selected!.Id);
        await using var session=Session(f.Store,new Clock());await session.SubmitAsync(new Boot(),token);
        using var measurements=new ReceiptReuseMeasurements("npc-count");
        var before=Assets(session);var account=Account(session);
        async Task Query()
        {
            var result=(LocalFateExchangeQueryOutcome)(await session.SubmitAsync(new LocalFateExchangeQueryCommand(400001285),token)).Outcome!;
            Check.Equal(LocalFateExchangeQueryStatus.Projected,result.Result);
            Check.True(ReferenceEquals(Assets(session),result.StateChanges.OfType<LocalAssetsSnapshot>().Single()));
            Check.True(!JsonSerializer.Serialize(result).Contains("synthetic-receipt-reuse:",StringComparison.Ordinal),"NPC count diagnostics must not include the private receipt history");
        }
        var first=await measurements.Measure("npc-count-command-complete",Query);
        await using(var db=await f.Open())await ReceiptReuseMeasurements.AppendExternalReceipt(db,account.Selected!.Id,"synthetic-npc-generation-change",token);
        var refreshed=await measurements.Measure("npc-count-changed-generation-command-complete",Query);
        Check.True(Assets(session).Receipts.ContainsKey("synthetic-npc-generation-change"));
        var repeated=await measurements.Measure("npc-count-published-generation-command-complete",Query);
        Check.True(ReferenceEquals(account,Account(session)),"Counting must not publish or save an account change");
        Check.Equal(before.Revision,Assets(session).Revision);Check.Equal(before.AccountRevision,Assets(session).AccountRevision);
        Check.Equal(before.Gold,Assets(session).Gold);Check.Equal(before.Cera,Assets(session).Cera);
        var rejected=(LocalFateExchangeQueryOutcome)(await session.SubmitAsync(new LocalFateExchangeQueryCommand(uint.MaxValue),token)).Outcome!;
        Check.Equal(LocalFateExchangeQueryStatus.Rejected,rejected.Result);Check.True(rejected.StateChanges.IsEmpty);
        Check.Equal(0,first.HistoryReads);Check.Equal(0,refreshed.HistoryReads);Check.Equal(1,refreshed.SuffixReads);Check.Equal(0,repeated.HistoryReads);
    }
}
