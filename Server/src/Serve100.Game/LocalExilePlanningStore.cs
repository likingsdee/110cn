using System.Collections.Immutable;

namespace Serve100.Game;

// Captures complete event plans; no individual account transaction can commit.
internal sealed class LocalExilePlanningStore(ILocalAssetsStore source) : ILocalAssetsStore
{
    public LocalPartyDungeonMemberCommit? Plan {get;private set;}
    public LocalBattlePassCombatProof? BattlePassCombat {get;private set;}
    public LocalPetGrowthPlan? PetGrowth {get;private set;}
    public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>source.ReadAssetsAsync(account,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeAsync(account,before,account.Selected!,next,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
    {BattlePassCombat=proof;PetGrowth=petGrowth;return PrepareGameplayChangeAsync(account,before,character,next,token);}
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalPetGrowthPlan plan,CancellationToken token)
    {PetGrowth=plan;return PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,token);}
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(Plan is not null)throw new InvalidOperationException("Exile event supplied multiple complete gameplay plans");
        Plan=new(account,before,character,next);return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Captured(account,before,character,next));
    }
    private sealed class Captured : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount {get;}public LocalAssetsSnapshot ProposedAssets {get;}
        public Captured(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
        {
            long revision=checked(before.Revision+1);
            ProposedAssets=next with {Revision=revision,Receipts=next.Receipts.ToImmutableDictionary(pair=>pair.Key,
                pair=>pair.Value.Revision==0?pair.Value with {Revision=revision}:pair.Value)};
            ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,character,ProposedAssets);
        }
        public void Commit()=>throw new InvalidOperationException("Exile planning cannot commit an individual member");public void Dispose() { }
    }
}
