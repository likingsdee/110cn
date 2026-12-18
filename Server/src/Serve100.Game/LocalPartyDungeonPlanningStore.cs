using System.Collections.Immutable;

namespace Serve100.Game;

// Calls the ordinary dungeon rules while capturing their proposed write. No
// single-account prepared transaction is opened, committed or published.
internal sealed class LocalPartyDungeonPlanningStore(ILocalAssetsStore source,ILocalGuildDungeonStore? guildSource=null) : ILocalAssetsStore,ILocalGuildDungeonStore
{
    public LocalPartyDungeonMemberCommit? Plan {get;private set;}
    public LocalGuildDungeonEntryPlan? Admission {get;private set;}
    public LocalGuildDungeonClearPlan? Clear {get;private set;}
    public LocalBattlePassCombatProof? BattlePassCombat {get;private set;}
    public LocalBattlePassCombatProof? BattlePass=>BattlePassCombat;
    public LocalPetGrowthPlan? PetGrowth {get;private set;}
    public ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>(guildSource??throw new InvalidDataException("Guild party planner has no durable guild owner")).ReadGuildDungeonAsync(expected,token);
    public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>(guildSource??throw new InvalidDataException("Guild party planner has no durable guild owner")).ReadGuildAsync(expected,token);
    public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)=>throw new NotSupportedException();
    public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,string name,LocalGuildDefinition definition,CancellationToken token)=>throw new NotSupportedException();
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalGuildDungeonEntryPlan plan,CancellationToken token)
    {Admission=plan;return PrepareGameplayChangeAsync(expected,before,character,next,token);}
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalGuildDungeonClearPlan plan,CancellationToken token)
    {Clear=plan;return PrepareGameplayChangeAsync(expected,before,character,next,token);}
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
    {
        _=proof.Events(account,before,next);
        try
        {
            BattlePassCombat=proof;PetGrowth=petGrowth;
            return PrepareGameplayChangeAsync(account,before,character,next,token);
        }
        catch
        {
            BattlePassCombat=null;PetGrowth=null;
            throw;
        }
    }
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetGrowthPlan plan,CancellationToken token)
    {PetGrowth=plan;return PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,token);}
    public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>source.ReadAssetsAsync(expected,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        =>throw new NotSupportedException("Shared dungeon planning admits only complete gameplay plans");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(Plan is not null)throw new InvalidOperationException("A member supplied more than one gameplay plan");
        IPreparedLocalAssetsWrite write=new Captured(expected,before,nextCharacter,next,PetGrowth);
        Plan=new(expected,before,nextCharacter,next);
        return ValueTask.FromResult(write);
    }
    private sealed class Captured : IPreparedLocalAssetsWrite,ILocalPreparedGameplayPlan
    {
        public LocalAccountSnapshot Expected {get;}
        public LocalAssetsSnapshot Before {get;}
        public LocalCharacter Character {get;}
        public LocalAssetsSnapshot Planned {get;}
        public LocalPetGrowthPlan? PetGrowth {get;}
        public LocalAccountSnapshot ProposedAccount {get;}
        public LocalAssetsSnapshot ProposedAssets {get;}
        public Captured(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalPetGrowthPlan? petGrowth)
        {
            Expected=expected;Before=before;Character=character;Planned=next;PetGrowth=petGrowth;
            long revision=checked(before.Revision+1);
            ProposedAssets=next with {Revision=revision,Receipts=next.Receipts.ToImmutableDictionary(pair=>pair.Key,
                pair=>pair.Value.Revision==0?pair.Value with {Revision=revision}:pair.Value)};
            ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,ProposedAssets);
        }
        public void Commit()=>throw new InvalidOperationException("A shared plan cannot commit an individual account");
        public void Dispose() { }
    }
}
