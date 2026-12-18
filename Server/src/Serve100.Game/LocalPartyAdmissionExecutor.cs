namespace Serve100.Game;

// This boundary precedes specialized dungeon executors, including Fate's
// authorization/selector override. A ready-only identity lookup is insufficient
// once a party member has already entered a selection phase.
public sealed class LocalPartyAdmissionExecutor(ILocalEntryStore store,LocalPartyWorld parties,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalFateAuthorizeCommand)
            ||command is LocalDungeonSelectCommand {DirectMoveReplaceActive:true} or LocalDungeonEnterCommand {DirectMoveReplaceActive:true}
            ||!parties.RequiresSharedAdmission(context.SessionId))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is null)throw new LocalEntryLeaseException();
        await store.ValidateLocalCharacterAsync(account,token);token.ThrowIfCancellationRequested();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        const string reason="Shared party dungeon admission is not yet available";
        return command is LocalFateAuthorizeCommand
            ?new("LocalPartyAdmission",new LocalFateOutcome(LocalFateStatus.Rejected,account,
                context.Snapshot.Get<LocalAssetsSnapshot>(),run,context.Snapshot.Get<LocalFateState>()??LocalFateState.Empty,Reason:reason))
            :new("LocalPartyAdmission",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:reason));
    }
}
