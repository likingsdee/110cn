namespace Serve100.Game;

// The native tournament reward window uses the same C72 button producer.
// Its entitlement is its own four-round/material claim, never ordinary C46.
public sealed class LocalTournamentExitExecutor(ILocalAssetsStore store,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var old=context.Snapshot.Get<LocalDungeonSettlementState>();
        if(command is not LocalDungeonSettlementExitCommand exit
            ||run.Definition?.Tournament is null&&!(run.Phase==LocalDungeonPhase.Idle&&old?.TournamentExit==true))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
            LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        try
        {
            if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is null)throw new LocalEntryLeaseException();
            // Native state9 conditionally disables retry; its eligibility field
            // is not established. This local policy exposes only options1..3.
            if(exit.Action is not (1 or 2)||exit.Option is <1 or >3||exit.CompleteBody.IsDefault
                ||exit.CompleteBody.Length!=3||exit.CompleteBody[0]!=exit.Action||exit.CompleteBody[1]!=exit.Option||exit.CompleteBody[2]!=1)
                return Reject("Unsupported tournament exit selection");
            var assets=await store.ReadAssetsAsync(account,token);
            string body=Convert.ToBase64String(exit.CompleteBody.AsSpan());
            if(old?.TournamentExit==true&&old.Exited(account,run))
            {
                if(exit.Action!=1||old.ExitBody!=body&&exit.Option!=3)return Reject("Tournament exit conflicts with the committed choice");
                LocalTournamentRules.ReadClaimReceipt(account,assets,old.RunId,old.ExitDungeon);
                var returned=new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,assets,run);
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitReplay,
                    account,run,old,assets){Return=returned});
            }
            LocalTournamentRules.RequireClaim(account,assets,run);
            var state=new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,0,ResultSent:true,LayoutSent:true)
                {TournamentExit=true};
            if(exit.Action==2)return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.ChoicePreview,account,run,state,assets));
            state=state with {ExitOption=exit.Option,ExitBody=body,ExitDungeon=run.Definition!.Id,ExitGate=run.Gate};
            var effect=await inner.ExecuteAsync(new LocalDungeonReturnCommand(),context,token);
            CommandEffect Project(CommandEffect result)
            {
                if(result.Outcome is not LocalRevivalOutcome returned||returned.Result!=LocalRevivalStatus.Returned)
                    return Reject("Tournament return did not commit");
                if(exit.Option==1)returned=returned with {Recovery=null};
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,
                    returned.Account,returned.Run,state,returned.Assets,Apply:true){Return=returned});
            }
            return effect.Prepared is {} prepared?new("LocalDungeonSettlement",Prepared:new ExitPrepared(prepared,Project)):Project(effect);
        }
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(LocalEntryPersistenceException){return Reject("Tournament exit transaction rolled back");}
    }
    private sealed class ExitPrepared(IPreparedCommandEffect inner,Func<CommandEffect,CommandEffect> project) : IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=project(inner.Success);
        public CommandEffect? Commit(){var failed=inner.Commit();return failed is null?null:project(failed);}
        public void Dispose()=>inner.Dispose();
    }
}
