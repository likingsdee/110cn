using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusEntryTests
{
    private static LocalOculusEntryCreditReceipt Credit(LocalAssetsSnapshot assets,DateTimeOffset at)
    {
        var source=assets.Receipts.Values.Single(r=>r.Key.StartsWith("oculus-entry:run:",StringComparison.Ordinal));
        var admission=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(source.Input)!;
        var period=LocalOculusEntryRules.Periods(at);
        return new(LocalOculusEntryRules.CreditPolicy,Guid.NewGuid(),assets.CharacterId,admission.RunId,
            source.Revision,source.Input,at.ToUniversalTime(),period.Day,period.Week,true,false,"Isolated native party HUD verification");
    }
    private static LocalAssetsSnapshot AppendCredit(LocalAssetsSnapshot assets,LocalOculusEntryCreditReceipt credit)
    {
        string key=LocalOculusEntryRules.CreditKey(credit.OperationId);long revision=assets.Revision+1;
        return assets with {Revision=revision,Receipts=assets.Receipts.Add(key,
            new(key,JsonSerializer.Serialize(credit),LocalOculusEntryRules.CreditResult,revision))};
    }
    private static async Task OfflineCreditRoundTrip()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
        var owner=await f.EnterOwner();await Ready(f,owner);await Enter(owner);
        var account=f.Account;var before=await f.AssetsStore.ReadAssetsAsync(account,f.Token);
        var credit=Credit(before,f.Clock.AddSeconds(1));var restored=AppendCredit(before,credit);
        Counts(before,f.Clock,20261018,20261015,1,1);Counts(restored,f.Clock,20261018,20261015,0,1);
        foreach(var original in before.Receipts)Check.Equal(original.Value,restored.Receipts[original.Key]);
        Check.Equal(before.Receipts.Count+1,restored.Receipts.Count);Check.Equal(before.Items,restored.Items);
        Check.Equal(before.Gold,restored.Gold);Check.True(LocalOculusGuideBindingRules.Same(before,restored));
        var cold=JsonSerializer.Deserialize<LocalAssetsSnapshot>(JsonSerializer.Serialize(restored))!;
        Counts(cold,f.Clock,20261018,20261015,0,1);
        var selected=account.Selected!;
        var afterAccount=account with {Selected=selected with {Revision=restored.Revision}};
        Guid runId=Guid.NewGuid();var party=f.Party with {PartyId=runId,Phase=LocalOculusPhase.Starting};
        var run=owner.Snapshot.Get<LocalDungeonState>()! with {RunId=runId,Phase=LocalDungeonPhase.Loading};
        var plan=LocalOculusEntryRules.Plan(afterAccount,restored,party,f.Catalog.Get(2)!,run,f.Clock.AddSeconds(2));
        Check.Equal((byte)1,plan.Counts.DailyUsed);Check.Equal((byte)2,plan.Counts.WeeklyUsed);
        Check.Equal(2L,plan.Receipt.DailyTicket);Check.Equal(2L,plan.Receipt.WeeklyTicket);
        Check.Equal((ushort)0,plan.Character.Gameplay.Progression.Fatigue);
        Check.Equal(restored.Receipts.Count+3,plan.Assets.Receipts.Count);
        // Prepared receipts are deliberately unreadable until the store stamps
        // their jointly committed revision (covered by AdmissionAndReplay).
        Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(plan.Assets,f.Clock));
        long revision=restored.Revision+1;
        var committed=plan.Assets with {Revision=revision,Receipts=plan.Assets.Receipts
            .ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
        Counts(committed,f.Clock,20261018,20261015,1,2);
    }
    private static async Task OfflineCreditRejected()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
        var owner=await f.EnterOwner();await Ready(f,owner);await Enter(owner);
        var assets=await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token);var credit=Credit(assets,f.Clock.AddSeconds(1));
        foreach(var invalid in new[]{credit with {OperationId=Guid.Empty},credit with {CharacterId=2},
            credit with {RunId=Guid.NewGuid()},credit with {EntryRevision=credit.EntryRevision+1},
            credit with {EntryInput=credit.EntryInput+" "},credit with {ReleaseDaily=false},
            credit with {Reason=""},credit with {Policy="unknown"},credit with {Day=credit.Day+1},
            credit with {CreditedAt=credit.CreditedAt.ToOffset(TimeSpan.FromHours(8))},
            credit with {CreditedAt=credit.CreditedAt.AddDays(1),Day=20261019}})
            Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(AppendCredit(assets,invalid),f.Clock));
        var restored=AppendCredit(assets,credit);
        Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(AppendCredit(restored,credit with {OperationId=Guid.NewGuid()}),f.Clock));
        var weekly=AppendCredit(restored,credit with {OperationId=Guid.NewGuid(),ReleaseDaily=false,ReleaseWeekly=true});
        Counts(weekly,f.Clock,20261018,20261015,0,0);
        Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(AppendCredit(weekly,credit with {OperationId=Guid.NewGuid(),ReleaseDaily=false,ReleaseWeekly=true}),f.Clock));
    }
}
