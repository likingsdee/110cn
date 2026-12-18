using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

internal static class PreyShipIdentity
{
    internal const string LocalPolicy="LocalRawHpPerSecondRing301To316Armor6000And2000V1";
    private static string Number(long value)=>value.ToString(CultureInfo.InvariantCulture);
    internal static string Program(StageProgram program)=>StageRuntimeKernel.SourceIdentity(program);
    private static string Hash(IEnumerable<string> fields)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length=stackalloc byte[4];
        foreach(string field in fields)
        {
            byte[] value=Encoding.UTF8.GetBytes(field);BinaryPrimitives.WriteInt32LittleEndian(length,value.Length);
            hash.AppendData(length);hash.AppendData(value);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static string Definition(string source,StagePreyShipConfiguration configuration)
        =>Hash(new[]{"PreyShipDefinitionV1",source,Number(configuration.MaxHpRaw),Number(configuration.DefenceFailRaw),
            Number(configuration.SingleDefenceFailRaw),Number(configuration.IsysFailRaw)}
            .Concat(configuration.HpDecreaseRaw.Select(v=>"rate:"+Number(v)))
            .Concat(configuration.ArmorLevelHpBoundaryRaw.Select(v=>"armor:"+Number(v))));
    internal static string Policy(long frequency,long gap)=>LocalPolicy+":"+Hash(new[]{Number(frequency),Number(gap)});
}

// Pure local-policy calculation; no packet, asset or owner publication.
public static class PreyShipPlanner
{
    private static PreyShipException Fail(string code,string message)=>new(code,message);
    private static int Armor(int hp)=>hp>6000?0:hp>2000?1:2;
    private static bool RingArea(int area)=>area is >=301 and <=316;
    private static void Policy(PreyShipPolicy policy,string code)
    {
        if(policy.TimestampFrequency is <=0 or >1_000_000_000||policy.MaximumElapsedTicks<=0
            ||policy.MaximumElapsedTicks>policy.TimestampFrequency*86400
            ||policy.MaximumElapsedTicks%policy.TimestampFrequency!=0
            ||policy.Identity!=PreyShipIdentity.Policy(policy.TimestampFrequency,policy.MaximumElapsedTicks))
            throw Fail(code,"Policy/frequency/catchup bounds differ from the explicit local policy.");
    }
    private static void Scope(PreyShipDefinition definition,StageExecutionScope scope)
    {
        if(scope.SourceIdentity!=definition.SourceIdentity)throw Fail("SourceMismatch","Program source changed.");
        if(scope.Owner==Guid.Empty||scope.RaidId==Guid.Empty||scope.Epoch<=0||scope.PhaseGeneration<=0
            ||scope.RaidType!=3||scope.StageIndex>1)
            throw Fail("InvalidScope","Current owner/epoch/raid/stage generation is required.");
    }
    private static void Moment(PreyShipMoment moment)
    {
        if(moment.MonotonicTick<0||moment.UnixSeconds is <0 or >int.MaxValue)
            throw Fail("InvalidClock","Owner must supply a bounded paired monotonic tick and Unix second.");
    }
    private static void Snapshot(PreyShipDefinition definition,PreyShipSnapshot snapshot,PreyShipPolicy policy)
    {
        Scope(definition,snapshot.Scope);
        if(snapshot.DefinitionIdentity!=definition.Identity)throw Fail("DefinitionMismatch","Typed configuration changed.");
        if(snapshot.PolicyIdentity!=policy.Identity||snapshot.TimestampFrequency!=policy.TimestampFrequency)
            throw Fail("PolicyMismatch","Snapshot belongs to a different clock/policy identity.");
        if(snapshot.Version<0||snapshot.Hp<0||snapshot.Hp>definition.Configuration.MaxHpRaw
            ||!RingArea(snapshot.ToArea)||(snapshot.FromArea!=0&&!RingArea(snapshot.FromArea))
            ||snapshot.ArrivalUnixSeconds is <0 or >int.MaxValue||snapshot.LastMonotonicTick<0
            ||snapshot.LastUnixSeconds is <0 or >int.MaxValue||snapshot.DamageRemainder<0
            ||snapshot.DamageRemainder>=policy.TimestampFrequency
            ||((snapshot.Invincible||snapshot.Hp==0)&&snapshot.DamageRemainder!=0)
            ||snapshot.ArmorRaw!=Armor(snapshot.Hp))
            throw Fail("InvalidSnapshot","Ship snapshot violates local-state bounds.");
    }
    public static PreyShipPlan Initialize(PreyShipDefinition definition,StageExecutionScope scope,
        PreyShipMoment moment,PreyShipPolicy policy,PreyShipInitialization initialization)
    {
        Scope(definition,scope);Policy(policy,"InvalidPolicy");Moment(moment);
        if(!Enum.IsDefined(initialization.HpSeed)
            ||(initialization.HpSeed==PreyShipHpSeed.Maximum&&initialization.RetainedHp is not null)
            ||(initialization.HpSeed==PreyShipHpSeed.RetainSupplied
                &&(scope.StageIndex!=1||initialization.RetainedHp is null)))
            throw Fail("InvalidInitialization","Stage2 retention must be explicitly supplied; stage1 starts at configured max.");
        int hp=initialization.HpSeed==PreyShipHpSeed.Maximum?definition.Configuration.MaxHpRaw:initialization.RetainedHp!.Value;
        if(hp<0||hp>definition.Configuration.MaxHpRaw)throw Fail("InvalidInitialization","Retained HP is outside configured bounds.");
        var after=new PreyShipSnapshot(scope,0,definition.Identity,policy.Identity,policy.TimestampFrequency,
            hp,0,301,moment.UnixSeconds,moment.MonotonicTick,moment.UnixSeconds,0,initialization.Invincible,Armor(hp));
        var deltas=Values(after).Select(p=>new PreyShipSymbolDelta(p.Key,null,p.Value)).ToImmutableArray();
        return new(after,deltas,hp==0?new(scope,PreyShipFailureReason.HpDepleted):null,false);
    }
    public static PreyShipPlan Plan(PreyShipDefinition definition,PreyShipSnapshot before,PreyShipInput input,
        PreyShipPolicy policy,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Policy(policy,"PolicyMismatch");Snapshot(definition,before,policy);
        if(input.Scope!=before.Scope)throw Fail("ScopeMismatch","Input belongs to another owner/epoch/raid/phase generation.");
        if(input.ExpectedVersion!=before.Version)throw Fail("VersionMismatch","Owner snapshot version changed.");
        Moment(input.Moment);
        if(input.Moment.MonotonicTick<before.LastMonotonicTick||input.Moment.UnixSeconds<before.LastUnixSeconds)
            throw Fail("ClockRegression","Owner clock moved backwards.");
        if(input.Moment.MonotonicTick==before.LastMonotonicTick&&input.Moment.UnixSeconds!=before.LastUnixSeconds)
            throw Fail("ClockPairMismatch","The same monotonic instant cannot have two Unix values.");
        if(input.Command is not (PreyShipClock or PreyShipSlenikon or PreyShipSetInvincible))
            throw Fail("UnsupportedCommand","Only clock, protection and SLENIKON are in this candidate.");
        try
        {
            long elapsed=checked(input.Moment.MonotonicTick-before.LastMonotonicTick);
            if(elapsed>policy.MaximumElapsedTicks)throw Fail("ClockGapExceeded","Owner clock exceeds bounded catchup policy.");
            int hp=before.Hp;long remainder=0;
            if(!before.Invincible&&hp>0)
            {
                long rate=definition.Configuration.HpDecreaseRaw[before.StageIndex];
                long numerator=checked(elapsed%policy.TimestampFrequency*rate+before.DamageRemainder);
                long damage=checked(elapsed/policy.TimestampFrequency*rate+numerator/policy.TimestampFrequency);
                hp=(int)Math.Max(0L,hp-damage);remainder=hp==0?0:numerator%policy.TimestampFrequency;
            }
            var after=before with {Hp=hp,ArmorRaw=Armor(hp),DamageRemainder=remainder,
                LastMonotonicTick=input.Moment.MonotonicTick,LastUnixSeconds=input.Moment.UnixSeconds};
            // Clock damage precedes the action. Reaching0 cannot also move the ship.
            // Protection is still mirrored when this clock observation is
            // fatal. It cannot undo damage or failure, and a dead ship cannot move.
            switch(input.Command)
                {
                    case PreyShipSetInvincible protection:
                        after=after with {Invincible=protection.Value,
                            DamageRemainder=protection.Value?0:after.DamageRemainder};
                        break;
                    case PreyShipSlenikon when hp>0:
                        if(!input.CurrentStageSymbols.TryGetValue(202,out int speed))throw Fail("MissingSpeed","Current-stage symbol202 is required.");
                        if(speed<=0)throw Fail("InvalidSpeed","SLENIKON SPEED must be positive.");
                        if(input.Moment.UnixSeconds<after.ArrivalUnixSeconds)throw Fail("MoveBeforeArrival","Previous local-policy movement has not arrived.");
                        int arrival=checked((int)checked(input.Moment.UnixSeconds+speed));
                        after=after with {FromArea=after.ToArea,ToArea=after.ToArea==316?301:after.ToArea+1,ArrivalUnixSeconds=arrival};
                        break;
                }
            if(after==before)
                return new(before,[],null,input.Command is PreyShipClock);
            after=after with {Version=checked(before.Version+1)};
            var deltas=ImmutableArray.CreateBuilder<PreyShipSymbolDelta>();
            var prior=Values(before);var current=Values(after);
            for(int index=0;index<prior.Length;index++)
                if(prior[index].Value!=current[index].Value)
                    deltas.Add(new(current[index].Key,prior[index].Value,current[index].Value));
            cancellationToken.ThrowIfCancellationRequested();
            return new(after,deltas.ToImmutable(),before.Hp>0&&hp==0?new(after.Scope,PreyShipFailureReason.HpDepleted):null,false);
        }
        catch(OverflowException){throw Fail("ArithmeticOverflow","Checked planning arithmetic exceeds supported bounds; no plan was produced.");}
    }
    private static (int Key,int Value)[] Values(PreyShipSnapshot snapshot)=>
        [(201,snapshot.Hp),(203,snapshot.FromArea),(204,snapshot.ToArea),(205,(int)snapshot.ArrivalUnixSeconds),
         (206,snapshot.Invincible?1:0),(207,snapshot.ArmorRaw)];
}
