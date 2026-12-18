namespace Serve100.Game;

/// <summary>Captures existing gameplay and combat proofs without opening an individual write transaction.</summary>
internal sealed class LocalBlackPurgatoryPlanningStore(ILocalAssetsStore source,LocalDungeonState run) : ILocalAssetsStore
{
    public LocalBlackPurgatoryMemberCommit? Plan {get;private set;}
    public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>source.ReadAssetsAsync(expected,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        =>throw new NotSupportedException("Black Purgatory requires complete gameplay plans");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        =>Capture(expected,before,character,next,null,null,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
        =>Capture(expected,before,character,next,proof,petGrowth,token);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetGrowthPlan plan,CancellationToken token)
        =>Capture(expected,before,plan.Character,plan.Assets,null,plan,token);
    private ValueTask<IPreparedLocalAssetsWrite> Capture(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalBattlePassCombatProof? combat,LocalPetGrowthPlan? petGrowth,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(Plan is not null)throw new InvalidDataException("Black Purgatory participant supplied multiple gameplay writes");
        Plan=new(expected,before,character,next,run){BattlePassCombat=combat,PetGrowth=petGrowth};
        return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Captured(expected,before,character,next));
    }
    private sealed class Captured : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount {get;}
        public LocalAssetsSnapshot ProposedAssets {get;}
        public Captured(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
        {
            ProposedAssets=LocalReceiptChanges.MapNewReceipts(before,next,receipt=>receipt with {Revision=before.Revision+1}) with {Revision=before.Revision+1};
            ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,ProposedAssets);
        }
        public void Commit()=>throw new InvalidOperationException("Black Purgatory individual plans cannot commit");
        public void Dispose() { }
    }
}
