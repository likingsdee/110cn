using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>Pure LocalPermutationAndRotateV1. Assignments describe resource
/// choices, not actor creation, actual occupancy, admission or clear authority.</summary>
public sealed class SirocoBossFormPlanner
{
    private static SirocoBossFormException Fail(string code,string message)=>new(code,message);
    private static void Scope(SirocoBossFormSourceBindings bindings,StageExecutionScope scope)
    {
        if(scope.SourceIdentity!=bindings.SourceIdentity)throw Fail("SourceMismatch","Frozen ordinary stage source changed.");
        if(scope.Owner==Guid.Empty||scope.RaidId==Guid.Empty||scope.Epoch<=0||scope.PhaseGeneration<=0||scope.RaidType!=6||scope.StageIndex!=1)
            throw Fail("InvalidScope","A real current ordinary Siroco stage2 scope is required.");
    }
    public static SirocoBossFormSnapshot Create(SirocoBossFormSourceBindings bindings,StageExecutionScope scope,
        ulong ownerSeed,SirocoBossFormPolicy policy,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();Scope(bindings,scope);
        Policy(bindings,policy);
        return new(scope,bindings.Identity,policy.Identity,0,ownerSeed,0,ImmutableDictionary<int,int>.Empty,ImmutableDictionary<Guid,SirocoBossFormReceipt>.Empty);
    }
    private static void Snapshot(SirocoBossFormSourceBindings bindings,SirocoBossFormSnapshot b,SirocoBossFormPolicy policy)
    {
        Policy(bindings,policy);
        Scope(bindings,b.Scope);
        if(b.BindingsIdentity!=bindings.Identity)throw Fail("BindingsMismatch","Proc, monster or ordinary source bindings changed.");
        if(b.PolicyIdentity!=policy.Identity)throw Fail("PolicyMismatch","Local policy identity or finite capacities changed.");
        var keys=bindings.Slots.Select(s=>s.TypeSymbol.Key).Append(bindings.Origin.Key).ToHashSet();
        if(b.Version<0||b.Receipts.Count!=b.Version||b.Receipts.Count>policy.MaximumOperations
            ||b.Receipts.Keys.Any(id=>id==Guid.Empty)||b.Receipts.Values.Any(r=>r.ExpectedVersion<0||r.ExpectedVersion>=b.Version||!SirocoBossFormIdentity.Digest(r.InputIdentity))
            ||b.Receipts.Values.Select(r=>r.ExpectedVersion).Distinct().Count()!=b.Receipts.Count
            ||b.SymbolValues.Count!=0&&(b.SymbolValues.Count!=keys.Count||b.SymbolValues.Keys.Any(k=>!keys.Contains(k))
                ||b.SymbolValues.Values.Any(v=>v is <0 or >2)
                ||!policy.Single&&!bindings.Slots.Select(s=>b.SymbolValues[s.TypeSymbol.Key]).Order().SequenceEqual(new[]{0,1,2})))
            throw Fail("InvalidSnapshot","Unknown types, partial slots or operation history corruption.");
        if((b.SymbolValues.Count==0)!=(b.Version==0))throw Fail("InvalidSnapshot","Initialization and operation history disagree.");
    }
    private static void Policy(SirocoBossFormSourceBindings bindings,SirocoBossFormPolicy policy)
    {
        if(policy.Single!=(bindings.Mode==LocalRaidMode.Guide))
            throw Fail("PolicyMismatch","The named local policy must match the source mode and slot count.");
    }
    private static string InputIdentity(SirocoBossFormInput input,SirocoBossFormSourceBindings bindings,SirocoBossFormPolicy policy)
        =>SirocoBossFormIdentity.Hash(w=>
        {
            w.Write(input.Scope.Owner.ToByteArray());w.Write(input.Scope.Epoch);w.Write(input.Scope.RaidId.ToByteArray());
            w.Write(input.Scope.RaidType);w.Write(input.Scope.StageIndex);w.Write(input.Scope.PhaseGeneration);w.Write(input.Scope.SourceIdentity);
            w.Write(bindings.Identity);w.Write(policy.Identity);w.Write(input.ExpectedVersion);w.Write(input.OperationId.ToByteArray());w.Write(input.OwnerSeed);
            SirocoBossFormIdentity.Action(w,input.Action);
        });
    public SirocoBossFormPlan Plan(SirocoBossFormSourceBindings bindings,SirocoBossFormSnapshot before,
        SirocoBossFormInput input,SirocoBossFormPolicy policy,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();Snapshot(bindings,before,policy);
        if(input.Scope!=before.Scope)throw Fail("ScopeMismatch","Input belongs to another immutable owner/raid/phase.");
        if(input.OwnerSeed!=before.OwnerSeed)throw Fail("SeedMismatch","Owner's already-frozen seed cannot be rebound.");
        if(input.ExpectedVersion<0||input.OperationId==Guid.Empty)throw Fail("InvalidInput","A real operation identity and nonnegative version are required.");
        if(input.Action is not (StageSirocoSetBossType or StageSirocoChangeBossType)||!bindings.Actions.Contains(input.Action))
            throw Fail("UnsupportedAction","Action/source span is not in this frozen ordinary phase.");
        string identity=InputIdentity(input,bindings,policy);
        if(before.Receipts.TryGetValue(input.OperationId,out var receipt))
        {
            if(receipt.ExpectedVersion!=input.ExpectedVersion||receipt.InputIdentity!=identity)throw Fail("OperationConflict","Operation identity has a different immutable payload.");
            token.ThrowIfCancellationRequested();return new(before.Scope,before.Version,input.OperationId,before,[],[],true);
        }
        if(input.ExpectedVersion!=before.Version)throw Fail("VersionMismatch","Expected version differs from the current form snapshot.");
        if(before.Receipts.Count>=policy.MaximumOperations)throw Fail("OperationLimit","No operation receipt history is evicted.");
        try{return Calculate(bindings,before,input,policy,identity,token);}
        catch(OverflowException){throw Fail("ArithmeticOverflow","PRNG counter or snapshot version exhausted; no plan returned.");}
    }
    private static SirocoBossFormPlan Calculate(SirocoBossFormSourceBindings bindings,SirocoBossFormSnapshot before,
        SirocoBossFormInput input,SirocoBossFormPolicy policy,string identity,CancellationToken token)
    {
        ulong counter=before.PrngCounter;
        int Choose(int count)
        {
            // Accepted range[0,limit) has a multiple of count elements. No wrap.
            ulong bound=(ulong)count,limit=ulong.MaxValue-ulong.MaxValue%bound;
            for(int attempt=0;attempt<policy.MaximumDrawsPerChoice;attempt++)
            {
                token.ThrowIfCancellationRequested();ulong drawCounter=counter;counter=checked(counter+1);
                string digest=SirocoBossFormIdentity.Hash(w=>{w.Write(policy.RandomDomain);w.Write(before.OwnerSeed);w.Write(drawCounter);});
                ulong draw=BinaryPrimitives.ReadUInt64LittleEndian(Convert.FromHexString(digest));
                if(draw<limit)return checked((int)(draw%bound));
            }
            throw Fail("RandomDrawLimit","Finite deterministic PRNG rejection budget exhausted.");
        }
        int[] values;int origin;
        if(input.Action is StageSirocoSetBossType)
        {
            if(policy.Single){values=[Choose(3)];origin=values[0];}
            else{
                values=[0,1,2];for(int i=2;i>0;i--){int j=Choose(i+1);(values[i],values[j])=(values[j],values[i]);}
                origin=values[Choose(3)];
            }
        }
        else
        {
            if(before.SymbolValues.Count==0)throw Fail("UninitializedForms","CHANGE requires existing real slot types.");
            var old=bindings.Slots.Select(s=>before.SymbolValues[s.TypeSymbol.Key]).ToArray();values=policy.Single?[(old[0]+1)%3]:[old[2],old[0],old[1]];
            origin=before.SymbolValues[bindings.Origin.Key];
        }
        var symbols=ImmutableDictionary.CreateBuilder<int,int>();var changes=ImmutableArray.CreateBuilder<SirocoBossFormSymbolChange>();
        for(int i=0;i<bindings.Slots.Length;i++)symbols.Add(bindings.Slots[i].TypeSymbol.Key,values[i]);symbols.Add(bindings.Origin.Key,origin);
        foreach(var symbol in bindings.Slots.Select(s=>s.TypeSymbol).Append(bindings.Origin))
        {
            token.ThrowIfCancellationRequested();int? old=before.SymbolValues.TryGetValue(symbol.Key,out int value)?value:null;
            if(old!=symbols[symbol.Key])changes.Add(new(symbol,old,symbols[symbol.Key]));
        }
        var assignments=bindings.Slots.Select((slot,i)=>
        {
            token.ThrowIfCancellationRequested();var form=bindings.Forms.Single(f=>f.TypeValue==values[i]);
            return new SirocoBossFormAssignment(slot.Dungeon,slot.TypeSymbol,values[i],form.MonsterIndex,form.PhaseShiftRaw,form.MonsterSource,bindings.ProcSource);
        }).ToImmutableArray();
        token.ThrowIfCancellationRequested();long version=checked(before.Version+1);
        var after=before with {Version=version,PrngCounter=counter,SymbolValues=symbols.ToImmutable(),Receipts=before.Receipts.Add(input.OperationId,new(before.Version,identity))};
        token.ThrowIfCancellationRequested();return new(before.Scope,before.Version,input.OperationId,after,changes.ToImmutable(),assignments,false);
    }
}
