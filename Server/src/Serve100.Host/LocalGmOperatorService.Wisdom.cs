using System.IO.Pipes;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> SupplyWisdomAsync(LocalGmWisdomSupplyCommand intent,CancellationToken token)
    {
        if(!policy.CanUse(intent.Account))return new("Forbidden",intent.OperationId,"Account has no operator permission");
        var candidates=_sessions.Values.Where(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalEntryRules.Owns(account,session.Id)
            &&account.Account==intent.Account&&account.Selected?.Id==intent.Character).ToArray();
        if(candidates.Length!=1)return new("Rejected",intent.OperationId,"Exactly one current selected owner is required");
        var session=candidates[0];
        var first=(await session.SubmitAsync(intent,token)).Outcome as LocalGmOutcome??throw new InvalidDataException("Unexpected supply result");
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        var read=(await session.SubmitAsync(intent,token)).Outcome as LocalGmOutcome??throw new InvalidDataException("Unexpected supply readback");
        if(read.Result!=LocalGmStatus.Replay||read.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"Supply completed but readback was not confirmed");
        var receipt=assets.Receipts[$"gm-wisdom-supply:{intent.OperationId:N}"];
        var result=JsonSerializer.Deserialize<LocalGmWisdomSupplyResult>(receipt.Result)??throw new InvalidDataException("Supply result absent");
        return new(first.Status,intent.OperationId,CharacterRevision:assets.Revision,AccountRevision:assets.AccountRevision,
            ReadBack:true,WisdomSupply:result,CurrentFatigue:read.Account.Selected!.Gameplay.Progression.Fatigue);
    }
    public static async Task<LocalGmOperatorReply> CallWisdomSupplyAsync(string root,LocalGmWisdomSupplyCommand intent,CancellationToken token,Guid databaseId=default)
    {
        using var pipe=new NamedPipeClientStream(".",PipeName(root,databaseId),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000,token);
        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(intent,Json),token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe,token),Json)??throw new InvalidDataException("Supply response absent");
    }
}
