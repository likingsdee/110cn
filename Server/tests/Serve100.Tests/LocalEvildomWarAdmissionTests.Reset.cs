using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEvildomWarAdmissionTests
{
    private static IEnumerable<(string,Func<Task>)> ResetCases()
    {
        yield return("Evildom maintenance reset restores one admission while retaining every original entry and reward fact",ResetCredit);
        yield return("Evildom maintenance reset refuses forged identity revisions periods credits and unknown facts",ResetRefusals);
        yield return("Evildom maintenance reset credits stay in their day and week and retain clock high water",ResetPeriods);
    }
    private static LocalRewardReceipt ResetReceipt(LocalAssetsSnapshot source,Guid operation,long day=20261113,long week=20261112,
        byte daily=1,byte weekly=1,ushort character=1,long? revision=null,DateTimeOffset? at=null)
    {
        string key="evildom-admission:v1:reset:"+operation.ToString("N");
        string input=JsonSerializer.Serialize(new {Policy="evildom-admission-reset:v1",OperationId=operation,CharacterId=character,
            SourceRevision=source.Revision,At=(at??Now).ToUniversalTime(),Day=day,Week=week,DailyUsed=(byte)1,WeeklyUsed=(byte)1,
            DailyCredit=daily,WeeklyCredit=weekly,Reason="User requested entry allowance reset"});
        return new(key,input,"allowance-reset",revision??source.Revision+1);
    }
    private static LocalAssetsSnapshot WithReset(LocalAssetsSnapshot before,LocalRewardReceipt reset)
        =>before with {Revision=before.Revision+1,Receipts=before.Receipts.Add(reset.Key,reset)};
    private static Task ResetCredit()
    {
        var (account,assets)=Source();var mode=Mode(6);var context=Context(account,mode);
        var saved=Commit(account,assets,LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now));
        var reset=WithReset(saved.Assets,ResetReceipt(saved.Assets,Guid.NewGuid()));
        var counts=LocalEvildomWarAdmissionRules.Read(reset,Now);
        Check.Equal((byte)1,counts.DailyRemaining);Check.Equal((byte)1,counts.WeeklyRemaining);
        foreach(var original in saved.Assets.Receipts)Check.Equal(original.Value,reset.Receipts[original.Key]);
        var selected=saved.Account.Selected! with {Revision=reset.Revision};
        var current=saved.Account with {Selected=selected,Characters=[selected]};
        var next=LocalEvildomWarAdmissionRules.Plan(current,reset,Context(current,mode),mode,Now);
        Check.Equal((byte)2,next.Receipt.DailyOrdinal);Check.Equal((byte)2,next.Receipt.WeeklyOrdinal);
        Check.Equal((byte)2,next.Receipt.DailyLimit);Check.Equal((byte)2,next.Receipt.WeeklyLimit);
        var committed=Commit(current,reset,next);
        Check.Equal((byte)0,LocalEvildomWarAdmissionRules.Read(committed.Assets,Now).WeeklyRemaining);
        LocalEvildomWarAdmissionRules.ValidateCommitted(committed.Account,committed.Assets,context,mode);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(committed.Account,committed.Assets,Context(committed.Account,mode),mode,Now));
        return Task.CompletedTask;
    }
    private static Task ResetRefusals()
    {
        var (account,assets)=Source();var mode=Mode(6);
        var saved=Commit(account,assets,LocalEvildomWarAdmissionRules.Plan(account,assets,Context(account,mode),mode,Now));
        foreach(var reset in new[]{ResetReceipt(saved.Assets,Guid.Empty),ResetReceipt(saved.Assets,Guid.NewGuid(),character:2),
            ResetReceipt(saved.Assets,Guid.NewGuid(),revision:saved.Assets.Revision+2),
            ResetReceipt(saved.Assets,Guid.NewGuid(),day:20261112),ResetReceipt(saved.Assets,Guid.NewGuid(),week:20261105),
            ResetReceipt(saved.Assets,Guid.NewGuid(),daily:2),ResetReceipt(saved.Assets,Guid.NewGuid(),daily:0,weekly:0)})
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(WithReset(saved.Assets,reset),Now));
        var one=ResetReceipt(saved.Assets,Guid.NewGuid());var applied=WithReset(saved.Assets,one);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(WithReset(applied,ResetReceipt(applied,Guid.NewGuid())),Now));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(applied with {Receipts=applied.Receipts.SetItem(one.Key,one with {Input=one.Input+" "})},Now));
        return Task.CompletedTask;
    }
    private static Task ResetPeriods()
    {
        var (account,assets)=Source();var mode=Mode(6);
        var saved=Commit(account,assets,LocalEvildomWarAdmissionRules.Plan(account,assets,Context(account,mode),mode,Now));
        var reset=WithReset(saved.Assets,ResetReceipt(saved.Assets,Guid.NewGuid()));
        var rollback=LocalEvildomWarAdmissionRules.Read(reset,Now.AddDays(-7));
        Check.Equal(20261113L,rollback.Day);Check.Equal(20261112L,rollback.Week);
        var tomorrow=LocalEvildomWarAdmissionRules.Read(reset,Now.AddDays(1));
        Check.Equal((byte)1,tomorrow.DailyRemaining);Check.Equal((byte)1,tomorrow.WeeklyRemaining);
        var nextWeek=LocalEvildomWarAdmissionRules.Read(reset,Now.AddDays(7));
        Check.Equal((byte)1,nextWeek.DailyRemaining);Check.Equal((byte)1,nextWeek.WeeklyRemaining);
        return Task.CompletedTask;
    }
}
