namespace Serve100.Game;

/// <summary>Opaque same-command proof of an accepted generated-monster terminal.
/// Only the qualified death owner creates it before planning source effects.
/// It grants no client authentication, actor HP, commit or publication authority.</summary>
public sealed class LocalRaidQualifiedClearTransition
{
    private readonly CommandContext context;
    private readonly StageProgram program;
    private readonly LocalRaidDungeonDefinition prepared;
    private readonly LocalRaidRunWitness witness;
    private readonly LocalAssetsSnapshot stock,pending;
    private readonly LocalDungeonState before,after;
    private LocalRaidQualifiedClearTransition(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalRaidRunWitness witness,LocalAssetsSnapshot stock,LocalAssetsSnapshot pending,LocalDungeonState before,LocalDungeonState after,string key)
    {this.context=context;this.program=program;this.prepared=prepared;this.witness=witness;this.stock=stock;this.pending=pending;this.before=before;this.after=after;DeathKey=key;}
    public StageExecutionScope Scope=>witness.Scope;
    public Guid PartyId=>witness.PartyId;
    public Guid RunId=>witness.RunId;
    public uint Dungeon=>witness.Dungeon;
    public string DeathKey {get;}
    internal static LocalRaidQualifiedClearTransition Capture(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalRaidOwnerWitness owner,LocalRaidRunWitness witness,LocalAssetsSnapshot stock,LocalAssetsSnapshot pending,
        LocalDungeonState before,LocalDungeonState after,LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report,CancellationToken token)
    {
        owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);
        _=LocalRaidStageBattleClear.RequireSource(program,owner.Scope,witness.Dungeon);
        if(!witness.IsBattleActive||!ReferenceEquals(witness.Run,before)||stock?.Receipts is null||pending?.Receipts is null
            ||!stock.Current(owner.Account)||witness.Assets is null||!LocalItemRules.SameAssets(stock,witness.Assets))
            throw new InvalidDataException("Qualified terminal needs its original real active run and complete current stock");
        string key=LocalRaidPreyBattleClear.Qualify(owner.Account,stock,pending,before,after,room,actor,report);
        token.ThrowIfCancellationRequested();return new(context,program,prepared,witness,stock,pending,before,after,key);
    }
    internal void Validate(CommandContext current,StageProgram source,LocalRaidDungeonDefinition dungeon,LocalRaidRunWitness actualReadyWitness)
    {
        if(current.SessionId!=context.SessionId||!ReferenceEquals(current.Snapshot,context.Snapshot)||!ReferenceEquals(source,program)
            ||!ReferenceEquals(dungeon,prepared)||actualReadyWitness is null||!ReferenceEquals(actualReadyWitness.Run,before)
            ||!ReferenceEquals(actualReadyWitness.Binding,witness.Binding)||!ReferenceEquals(actualReadyWitness.Prepared,prepared)
            ||!ReferenceEquals(actualReadyWitness.Owner.Account,witness.Owner.Account)||!ReferenceEquals(actualReadyWitness.Owner.Execution,witness.Owner.Execution)
            ||!actualReadyWitness.IsBattleActive||!after.DungeonCleared||after.RunId!=RunId||!stock.Current(witness.Owner.Account)
            ||stock.Receipts.ContainsKey(DeathKey)||!pending.Receipts.ContainsKey(DeathKey))
            throw new InvalidDataException("Qualified terminal cannot leave its original accepted command transition");
        actualReadyWitness.Revalidate(current,source,dungeon);
    }
}
