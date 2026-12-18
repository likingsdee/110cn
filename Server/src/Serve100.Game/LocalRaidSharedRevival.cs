using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalRaidSharedRevivalClaimStatus { Pending,Confirmed,Aborted }
public sealed record LocalRaidSharedRevivalClaim(Guid ClaimId,Guid RequestId,LocalRaidSharedRunFence Fence,
    LocalPlayerIdentity Identity,uint DeathCycle,long ReservedAtTick,int Maximum,LocalRaidSharedRevivalClaimStatus Status)
{
    public LocalPlayerIdentity? PayerIdentity {get;init;}
    public LocalPlayerIdentity Payer=>PayerIdentity??Identity;
}
public sealed record LocalRaidSharedRevivalBudget(int Max,int Used,ImmutableDictionary<Guid,LocalRaidSharedRevivalClaim> Claims)
{
    public int Pending=>Claims.Values.Count(claim=>claim.Status==LocalRaidSharedRevivalClaimStatus.Pending);
}
public sealed record LocalRaidSharedRevivalPlan(LocalRaidSharedRevivalClaim Claim,LocalAccountSnapshot BeforeAccount,
    LocalAssetsSnapshot BeforeAssets,LocalCharacter Character,LocalAssetsSnapshot Assets,string ReceiptInput);

/// <summary>Shared party revival rules for self and same-room ally coin spends.</summary>
public static class LocalRaidSharedRevivalRules
{
    public const string Result="shared-self-coin:-1;hp/mp:maximum";
    public const string AllyResult="shared-ally-coin:-1";
    public static string ExpectedResult(LocalRaidSharedRevivalClaim claim)=>claim.Payer==claim.Identity?Result:AllyResult;
    public static string Key(LocalRaidSharedRevivalClaim claim)=>$"raid-shared-revival:v1:{claim.Fence.RunId:N}:{claim.Identity.Uid}:{claim.DeathCycle}";
    public static LocalRaidSharedRevivalPlan Plan(LocalRaidSharedRevivalClaim claim,LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        var payer=claim.Payer;var actor=account.Selected;bool self=payer==claim.Identity;
        if(claim.Status!=LocalRaidSharedRevivalClaimStatus.Pending||claim.ClaimId==Guid.Empty||claim.DeathCycle==0
            ||!LocalEntryRules.Owns(account,payer.OwnerGuid)||account.Account!=payer.Account||account.Epoch!=payer.Epoch
            ||actor is null||actor.Id!=payer.Uid||(self?actor.Gameplay.Progression.Hp!=0:actor.Gameplay.Progression.Hp==0)
            ||!before.Current(account)||before.Coin<=0||before.Receipts.ContainsKey(Key(claim)))
            throw new InvalidDataException("Revival needs its reserved exact payer account, fresh assets and one unspent coin");
        LocalCharacter character;string input;
        if(self)
        {
            uint hp=checked((uint)actor.Stats.Get("hp_max")),mp=checked((uint)actor.Stats.Get("mp_max"));
            if(hp==0)throw new InvalidDataException("Self revival has no real maximum HP");
            character=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {Hp=hp,Mp=mp}}};
            input=JsonSerializer.Serialize(new {Policy="SharedSelfRevivalFromReservedRunBudgetV1",claim.ClaimId,claim.RequestId,claim.Fence,
                Identity=LocalRaidSharedAdmissionRules.Identity(payer),claim.DeathCycle,claim.Maximum,Revision=before.Revision,
                before.AccountRevision,CoinBefore=before.Coin,Hp=hp,Mp=mp});
        }
        else
        {
            character=actor;
            input=JsonSerializer.Serialize(new {Policy="SharedAllyRevivalFromReservedRunBudgetV1",claim.ClaimId,claim.RequestId,claim.Fence,
                Payer=LocalRaidSharedAdmissionRules.Identity(payer),Target=LocalRaidSharedAdmissionRules.Identity(claim.Identity),
                claim.DeathCycle,claim.Maximum,Revision=before.Revision,before.AccountRevision,CoinBefore=before.Coin});
        }
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(Coin:-1),new(Key(claim),input,ExpectedResult(claim)));
        return new(claim,account,before,character,assets,input);
    }
    internal static void ValidateCommitted(LocalRaidSharedRevivalPlan plan,LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        var player=plan.Claim.Payer;
        if(!LocalEntryRules.Owns(account,player.OwnerGuid)||account.Account!=player.Account||account.Epoch!=player.Epoch||account.Selected?.Id!=player.Uid
            ||!assets.Current(account)||!assets.Receipts.TryGetValue(Key(plan.Claim),out var saved)||saved.Input!=plan.ReceiptInput
            ||saved.Result!=ExpectedResult(plan.Claim)||saved.Revision!=plan.BeforeAssets.Revision+1||assets.Revision<saved.Revision
            ||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty)
            throw new InvalidDataException("No exact committed revival receipt exists for this frozen claim");
    }
    public static void ValidateStoredReceipt(LocalRaidSharedRevivalPlan plan,LocalRewardReceipt saved,long characterRevision)
    {
        if(saved.Key!=Key(plan.Claim)||saved.Input!=plan.ReceiptInput||saved.Result!=ExpectedResult(plan.Claim)
            ||saved.Revision!=plan.BeforeAssets.Revision+1||characterRevision<saved.Revision
            ||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty)
            throw new InvalidDataException("No exact durable revival receipt exists for this original frozen claim");
    }
}
public sealed class LocalRaidSharedCommittedRevival
{
    private LocalRaidSharedCommittedRevival(LocalRaidSharedRevivalPlan plan)=>Plan=plan;
    public LocalRaidSharedRevivalPlan Plan {get;}
    public static LocalRaidSharedCommittedRevival Commit(LocalRaidSharedRevivalPlan plan,IPreparedLocalAssetsWrite write)
    {
        LocalPreparedGameplayProof.Validate(write,plan.BeforeAccount,plan.BeforeAssets,plan.Character,plan.Assets);
        LocalRaidSharedRevivalRules.ValidateCommitted(plan,write.ProposedAccount,write.ProposedAssets);
        try{write.Commit();return new(plan);}
        catch(LocalEntryPersistenceException error){throw new LocalRaidSharedRevivalRolledBackException(new(plan.Claim),error);}
    }
    public static async Task<LocalRaidSharedCommittedRevival?> ResolveAsync(LocalRaidSharedRevivalPlan plan,ILocalEntryStore entries,
        ILocalAssetsStore assets,CancellationToken token=default)
    {
        if(plan.Claim.Payer==plan.Claim.Identity&&assets is ILocalRaidSharedDurableReceiptReader historical)
            return await historical.ReadCommittedRevivalAsync(plan,token)?new(plan):null;
        var player=plan.Claim.Payer;var account=await entries.ReadLocalEntryAsync(player.OwnerGuid,player.Epoch,token);
        var stock=await assets.ReadAssetsAsync(account,token);
        if(!stock.Receipts.ContainsKey(LocalRaidSharedRevivalRules.Key(plan.Claim)))return null;
        LocalRaidSharedRevivalRules.ValidateCommitted(plan,account,stock);return new(plan);
    }
}
public sealed class LocalRaidSharedRevivalRollback
{
    internal LocalRaidSharedRevivalRollback(LocalRaidSharedRevivalClaim claim)=>Claim=claim;
    public LocalRaidSharedRevivalClaim Claim {get;}
    internal static LocalRaidSharedRevivalRollback Uncommitted(LocalRaidSharedRevivalClaim claim)=>new(claim);
}
public sealed class LocalRaidSharedRevivalRolledBackException:Exception
{
    internal LocalRaidSharedRevivalRolledBackException(LocalRaidSharedRevivalRollback proof,Exception cause):base("Self revival outer write proved rollback",cause)=>Proof=proof;
    public LocalRaidSharedRevivalRollback Proof {get;}
}
