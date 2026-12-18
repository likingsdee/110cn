using Serve100.Game;

namespace Serve100.Tests;

internal static partial class EquipmentDurabilityTests
{
    private static async Task OversizedReceiptHistory()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(75));var token=deadline.Token;
        var(f,run)=await Create(true);await using var fixture=f;
        await using(var db=await f.OpenMySqlAsync())await ReceiptReuseMeasurements.SeedOversizedHistory(db,f.Account.Selected!.Id);
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,token);
        var executor=new LocalEquipmentDurabilityExecutor(f.AssetsStore,new FoundationExecutor());
        LocalEquipmentDurabilityReplay? replay=null;
        async Task Apply(ushort sequence,LocalEquipmentDurabilityStatus expected)
        {
            var context=f.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run);
            if(replay is not null)modules=modules.SetItem(typeof(LocalEquipmentDurabilityReplay),replay);
            var effect=await executor.ExecuteAsync(new LocalEquipmentDurabilityCommand(sequence,14),context with {Snapshot=context.Snapshot with {Modules=modules}},token);
            using var prepared=effect.Prepared;Check.True(prepared?.Commit() is null);
            var result=(LocalEquipmentDurabilityOutcome)(prepared?.Success.Outcome??effect.Outcome)!;
            Check.Equal(expected,result.Result);
            if(result.Result==LocalEquipmentDurabilityStatus.Applied){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}
        }
        using var measurements=new ReceiptReuseMeasurements("durability");
        var first=await measurements.Measure("C48-first-command-complete",()=>Apply(324,LocalEquipmentDurabilityStatus.Applied));
        var committed=f.Assets;Check.Equal((ushort)9,LocalItemRules.All(committed).Single().Attributes.Durability);
        var repeated=await measurements.Measure("C48-replay-command-complete",()=>Apply(324,LocalEquipmentDurabilityStatus.Replay));
        Check.True(ReferenceEquals(committed,f.Assets));
        var next=await measurements.Measure("C48-consecutive-command-complete",()=>Apply(325,LocalEquipmentDurabilityStatus.Applied));
        Check.Equal((ushort)8,LocalItemRules.All(f.Assets).Single().Attributes.Durability);
        var oldContext=f.Context();oldContext=oldContext with {Snapshot=oldContext.Snapshot with {Modules=oldContext.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
        var saved=f.Assets;await f.Reconnect(Guid.NewGuid());
        var denied=await measurements.Measure("C48-old-owner-after-reconnect-command-complete",async()=>
        {
            var effect=await executor.ExecuteAsync(new LocalEquipmentDurabilityCommand(326,14),oldContext,token);
            Check.True(effect.Prepared is null);Check.Equal(LocalEquipmentDurabilityStatus.LeaseLost,((LocalEquipmentDurabilityOutcome)effect.Outcome!).Result);
            Check.True(effect.Outcome!.StateChanges.IsEmpty);
        });
        Check.Equal((ushort)8,LocalItemRules.All(f.Assets).Single().Attributes.Durability);Check.Equal(saved.Receipts.Count,f.Assets.Receipts.Count);
        foreach(var sample in new[]{first,repeated,next,denied})Check.Equal(0,sample.HistoryReads);
    }
}
