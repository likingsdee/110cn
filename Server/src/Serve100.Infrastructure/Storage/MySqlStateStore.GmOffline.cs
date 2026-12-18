using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalGmOfflineGrantStore, ILocalGmRosterMailStore
{
    private LocalGmWeiyangMailRules? _gmWeiyangMail;
    public void BindGmWeiyangMailRules(LocalGmWeiyangMailRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var prior=Interlocked.CompareExchange(ref _gmWeiyangMail,rules,null);
        if(prior is not null&&!ReferenceEquals(prior,rules))
            throw new InvalidOperationException("Custom odd mail resources cannot change after the store is bound");
    }
    public Task<LocalGmOfflineGrantResult> GrantWalletAsync(LocalGmWalletGrantCommand command,CancellationToken token)
        =>GrantOfflineAsync(command.Account,command.Character,new(command,null,null,DateTimeOffset.UtcNow,
            _lease.OperatorAuthority,_lease.Generation),token);
    public Task<LocalGmOfflineGrantResult> GrantMailAsync(LocalGmMailGrantCommand command,LocalItemTemplate? template,CancellationToken token)
        =>GrantOfflineAsync(command.Account,command.Character,new(null,command,template,DateTimeOffset.UtcNow,
            _lease.OperatorAuthority,_lease.Generation,_gmWeiyangMail),token);
    public Task<LocalGmOfflineGrantResult> GrantSpecialMailAsync(LocalGmMailGrantCommand command,LocalGiftSpecialProduct special,CancellationToken token)
        =>GrantOfflineAsync(command.Account,command.Character,new(null,command,null,DateTimeOffset.UtcNow,
            _lease.OperatorAuthority,_lease.Generation,Special:special),token);
    public Task<LocalGmOfflineGrantResult> ExecuteMaintenanceAsync(LocalGmMaintenanceCommand command,CancellationToken token)
        =>GrantOfflineAsync(command.Account,command.Character,new(null,null,null,DateTimeOffset.UtcNow,
            _lease.OperatorAuthority,_lease.Generation,Maintenance:command),token);
    public async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)?> InspectCharacterAsync(
        string accountName,ushort target,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var (account,assets,_)=await ReadGmTargetSnapshot(db,tx,accountName,target,token,requireOffline:false);
            await tx.CommitAsync(token);
            return (account,assets);
        }
        catch(Exception error) when(error is InvalidDataException or KeyNotFoundException)
        {
            return null;
        }
    }

    public async Task<(LocalAccountSnapshot Target, LocalAssetsSnapshot Assets)> ReadGmMailTargetAsync(
        LocalAccountSnapshot owner, ushort target, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var (account, assets, _) = await ReadGmTargetSnapshot(db, tx, owner.Account, target, token, onlineOwner: owner);
            if (account.Selected!.Revision != owner.Characters.SingleOrDefault(row => row.Id == target)?.Revision)
                throw new LocalEntryLeaseException();
            await tx.CommitAsync(token);
            return (account, assets);
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("GmRosterMailQuery", error);
        }
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareGmRosterMailAsync(LocalAccountSnapshot owner,
        LocalAccountSnapshot target, LocalAssetsSnapshot before, LocalGmOfflineGrantPlan plan,
        LocalGmMailGrantCommand command, LocalItemTemplate? template, DateTimeOffset now, CancellationToken token)
        => PrepareGameplayChangeCore(target, before, plan.Character, plan.Assets, null, token,
            gmGrant: new(null, command, template, now, _lease.OperatorAuthority, _lease.Generation, _gmWeiyangMail, owner));
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGmRosterSpecialMailAsync(LocalAccountSnapshot owner,
        LocalAccountSnapshot target, LocalAssetsSnapshot before, LocalGmOfflineGrantPlan plan,
        LocalGmMailGrantCommand command, LocalGiftSpecialProduct special, DateTimeOffset now, CancellationToken token)
        => PrepareGameplayChangeCore(target, before, plan.Character, plan.Assets, null, token,
            gmGrant: new(null, command, null, now, _lease.OperatorAuthority, _lease.Generation, null, owner, special));

    // There is no additional queue, cache, lock registry or owner. Host supplies its bounded
    // operator queue and cancellation; these calls live only until the original SQL transaction ends.
    private async Task<LocalGmOfflineGrantResult> GrantOfflineAsync(string accountName,ushort target,
        GmGrantProof proof,CancellationToken token)
    {
        bool commitAttempted=false,readbackStarted=false;
        try
        {
            proof.ValidateIntent();
            using(var write=await BeginLocalAccountWriteAsync(token,accountName))
            {
                var current=await ReadLocalSnapshot(write.Connection,write.Transaction,token,accountName,validateGlobalAssets:false);
                if(current.OwnerGuid!=Guid.Empty)return new(LocalGmOfflineGrantStatus.Busy,Reason:"Account has an online owner");
                RequireOfflineAccount(current);
                if(!current.Characters.Any(character=>character.Id==target&&character.Gameplay.Initialized))
                    return new(LocalGmOfflineGrantStatus.Rejected,Reason:"Offline GM target is absent or uninitialized");
                await LockAssetCharactersAsync(write,target,null,token);
                var (account,before,_)=await ReadGmTargetSnapshot(write.Connection,write.Transaction,accountName,target,token);
                if(proof.Receipt(before) is not null)
                {
                    // Dispose the write transaction before opening the independent cold reader.
                }
                else
                {
                    var plan=proof.Plan(account,before);
                    using var prepared=await PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,
                        sharedWrite:write,gmGrant:proof);
                    commitAttempted=true;
                    try { prepared.Commit(); }
                    catch(Exception primary)
                    {
                        // No session owner exists to retire. Close this same writer lease instead;
                        // the normal ownership monitor ends the Host, and recovery reads SQL receipts.
                        try { await _lease.DisposeAsync(); }
                        catch(Exception cleanup){primary.Data["OfflineWriterCleanup"]=cleanup.GetType().FullName;}
                        throw;
                    }
                }
            }
            readbackStarted=true;
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var (saved,assets,_)=await ReadGmTargetSnapshot(db,tx,accountName,target,token,requireOffline:false);
            if(proof.Receipt(assets) is null)throw new InvalidDataException("Committed GM receipt is absent from the cold SQL read");
            token.ThrowIfCancellationRequested();await tx.CommitAsync(token);
            return new(commitAttempted?LocalGmOfflineGrantStatus.Granted:LocalGmOfflineGrantStatus.Replay,saved,assets,ReadBack:true);
        }
        catch(Exception error) when(!commitAttempted&&!readbackStarted&&(error is InvalidDataException or JsonException or OverflowException))
        { return new(LocalGmOfflineGrantStatus.Rejected,Reason:error.Message); }
        catch(MySqlException error)
        {
            // This wrapper preserves the original error; a failed COMMIT never becomes Rejected.
            throw new LocalEntryPersistenceException(commitAttempted?"OfflineGrantCommitOrReadback":"OfflineGrantPrepare",error);
        }
    }

    private static void RequireOfflineAccount(LocalAccountSnapshot account)
    {
        if(account.OwnerGuid!=Guid.Empty||account.Phase!=LocalEntryPhase.Exited||account.Selected is not null)
            throw new InvalidDataException("Account is not in the persisted unowned exited state");
    }
    private async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,ReceiptJson? Receipts)>
        ReadGmTargetSnapshot(MySqlConnection db,MySqlTransaction tx,string accountName,ushort target,
            CancellationToken token,ReceiptJson? expectedReceipts=null,bool requireOffline=true,LocalAccountSnapshot? onlineOwner=null)
    {
        var account=await ReadLocalSnapshot(db,tx,token,accountName,validateGlobalAssets:false);
        if (onlineOwner is not null)
        {
            Fence(account, onlineOwner);
            if (account.Selected?.Id == target || account.Selected?.Revision != onlineOwner.Selected?.Revision)
                throw new LocalEntryLeaseException();
        }
        else if(requireOffline)RequireOfflineAccount(account);
        var character=account.Characters.SingleOrDefault(row=>row.Id==target);
        if(character is not {Gameplay.Initialized:true})throw new InvalidDataException("GM target is absent or uninitialized");
        // A target projection is local to this read. Never persist selected_id, phase, epoch or owner.
        account=account with {Selected=character};
        var (assets,receipts)=await ReadAssetsAndReceipts(db,tx,account,token,expectedReceipts,fingerprintCache:false);
        LocalAssetsRules.Validate(assets,account);
        return(account,assets,receipts);
    }
    private sealed record GmGrantProof(LocalGmWalletGrantCommand? Wallet,LocalGmMailGrantCommand? Mail,
        LocalItemTemplate? Template,DateTimeOffset Now,Guid Authority,long Generation,LocalGmWeiyangMailRules? Weiyang=null,
        LocalAccountSnapshot? OnlineOwner=null,LocalGiftSpecialProduct? Special=null,LocalGmMaintenanceCommand? Maintenance=null)
    {
        public void ValidateIntent()
        {
            if(Wallet is {} wallet)LocalGmOfflineGrantRules.ValidateWalletIntent(wallet);
            else if(Maintenance is {} maint)LocalGmMaintenanceRules.ValidateIntent(maint);
            else if(Special is {} special)LocalGmOfflineGrantRules.ValidateSpecialMailIntent(Mail!,special);
            else LocalGmOfflineGrantRules.ValidateMailIntent(Mail!,Template,Weiyang);
        }
        public LocalRewardReceipt? Receipt(LocalAssetsSnapshot assets)=>Wallet is {} wallet
            ?LocalGmOfflineGrantRules.WalletReceipt(assets,wallet)
            :Maintenance is {} maint?LocalGmMaintenanceRules.Receipt(assets,maint)
            :Special is {} special?LocalGmOfflineGrantRules.SpecialMailReceipt(assets,Mail!,special)
            :LocalGmOfflineGrantRules.MailReceipt(assets,Mail!,Template,Weiyang);
        public LocalGmOfflineGrantPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before)
        {
            if (Wallet is {} wallet) return LocalGmOfflineGrantRules.Wallet(account,before,wallet,Authority,Generation);
            if (Maintenance is {} maint) return LocalGmMaintenanceRules.Plan(account,before,maint,Now);
            if (Special is {} special)
                return OnlineOwner is null
                    ? LocalGmOfflineGrantRules.SpecialMail(account,before,Mail!,special,Now)
                    : LocalGmOfflineGrantRules.SpecialMailForOwner(account,before,Mail!,special,Now,OnlineOwner.OwnerGuid);
            return OnlineOwner is null
                ? LocalGmOfflineGrantRules.Mail(account,before,Mail!,Template,Now,Weiyang)
                : LocalGmOfflineGrantRules.MailForOwner(account,before,Mail!,Template,Now,OnlineOwner.OwnerGuid,Weiyang);
        }
        public void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
        {
            var plan=Plan(account,before);
            if(!LocalItemRules.SameAssets(plan.Assets,next)||!LocalAssetsRules.SameAccountFacts(
                account with{Selected=plan.Character},account with{Selected=character}))
                throw new InvalidDataException("GM mutation differs from the full frozen operation");
        }
    }
}
