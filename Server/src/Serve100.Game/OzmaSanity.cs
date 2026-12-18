using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed class OzmaSanityException(string code,string message) : Exception(message)
{ public string Code {get;}=code; }

internal static class OzmaSanityIdentity
{
    internal static string Hash(Action<BinaryWriter> append)
    {
        using var stream=new MemoryStream();
        using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),leaveOpen:true))append(writer);
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));
    }
    internal static void Action(BinaryWriter writer,StageAction action)
    {
        switch(action)
        {
            case StageOzmaInitSanity a:writer.Write((byte)1);writer.Write(a.RawValue);break;
            case StageOzmaSetSanityMax a:writer.Write((byte)2);writer.Write(a.RawValue);break;
            case StageOzmaSanityRecovery:writer.Write((byte)3);break;
            case StageOzmaSanityFullRecovery:writer.Write((byte)4);break;
            case StageOzmaSanityRecoveryAlways:writer.Write((byte)5);break;
            default:throw new OzmaSanityException("UnsupportedAction","This calculator accepts only the five frozen ordinary sanity actions.");
        }
        writer.Write(action.Source.ResourcePath);writer.Write(action.Source.StartLine);writer.Write(action.Source.EndLine);
        writer.Write(action.Source.NormalizedLfUtf8Sha256);
    }
}

/// <summary>Validated ordinary configuration. Preserves guide/other values but
/// only ordinary recovery vectors are consumed by the explicit local policy.</summary>
public sealed class OzmaSanityDefinition
{
    private OzmaSanityDefinition(LocalRaidMode mode,string source,string identity,int maximumMembers,
        ImmutableArray<StageRawRow> raw,ImmutableDictionary<string,ImmutableArray<int>> fields,
        ImmutableDictionary<byte,ImmutableArray<StageAction>> actions)
    {Mode=mode;SourceIdentity=source;Identity=identity;MaximumMembers=maximumMembers;RawRows=raw;Fields=fields;Actions=actions;}
    public LocalRaidMode Mode {get;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    public int MaximumMembers {get;}
    public ImmutableArray<StageRawRow> RawRows {get;}
    public ImmutableDictionary<string,ImmutableArray<int>> Fields {get;}
    public ImmutableDictionary<byte,ImmutableArray<StageAction>> Actions {get;}
    public int Start=>Fields["START"][0];
    public int StartMax=>Fields["START MAX"][0];
    public int LimitMax=>Fields["LIMIT EXPAND MAX"][0];
    public ImmutableArray<int> Recovery=>Fields[Mode==LocalRaidMode.Guide?"SANITY HEAL BUFF GUIDE":"SANITY HEAL BUFF"];
    public ImmutableArray<int> RecoveryAlways=>Fields[Mode==LocalRaidMode.Guide?"SANITY HEAL BUFF ALWAYS GUIDE":"SANITY HEAL BUFF ALWAYS"];
    internal static bool IsSanity(StageAction action)=>action is StageOzmaInitSanity or StageOzmaSetSanityMax
        or StageOzmaSanityRecovery or StageOzmaSanityFullRecovery or StageOzmaSanityRecoveryAlways;
    public static OzmaSanityDefinition Freeze(StageProgram program)
    {
        OzmaSanityException Invalid()=>new("InvalidConfiguration","Ordinary Ozma sanity requires complete unambiguous bounded raw fields and action sources.");
        if(program.RaidType!=7||program.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide)||program.Common.RaidMemberMax is <1 or >64||program.Stages.IsDefaultOrEmpty
            ||program.Stages.Any(s=>s.WireIndex>1)||program.Stages.Select(s=>s.WireIndex).Distinct().Count()!=program.Stages.Length)
            throw Invalid();
        var expected=new Dictionary<string,int>(StringComparer.Ordinal)
        {
            ["START"]=1,["START MAX"]=1,["LIMIT EXPAND MAX"]=1,["THRONE OF THE CHAOS ENTER LIMIT"]=1,
            ["RETURN VILLAGE"]=1,["REVIVAL COIN"]=1,["EGO IN CHAOS MAP CLEAR"]=1,["SANITY HEAL BUFF"]=3,
            ["SANITY HEAL BUFF ALWAYS"]=2,["EGO IN CHAOS MAP TIME"]=1,["SPECIAL EGO IN CHAOS MAP TIME"]=1,
            ["EGO IN CHAOS MAP RETURN MERCY TIME"]=1,["EGO IN VICTIM MONSTER INDEX"]=1,["EGO OUT VICTIM MONSTER INDEX"]=1,
            ["SPECIAL EGO IN VICTIM MONSTER INDEX"]=1,["SANITY HEAL BUFF GUIDE"]=3,["SANITY HEAL BUFF ALWAYS GUIDE"]=2
        };
        var rows=program.Special.OzmaSanityRaw;
        if(rows.IsDefaultOrEmpty||rows.Length!=expected.Count+2||rows[0].Tag!="SANITY GAUGE"||rows[^1].Tag!="/SANITY GAUGE"
            ||!rows[0].Atoms.IsEmpty||!rows[^1].Atoms.IsEmpty)throw Invalid();
        var fields=ImmutableDictionary.CreateBuilder<string,ImmutableArray<int>>(StringComparer.Ordinal);
        foreach(var row in rows)
        {
            if(row.Source.ResourcePath!=program.Source.RulePath||row.Source.StartLine<=0||row.Source.EndLine<row.Source.StartLine)throw Invalid();
            if(row==rows[0]||row==rows[^1])continue;
            if(!expected.TryGetValue(row.Tag,out int count)||row.Atoms.Length!=count||fields.ContainsKey(row.Tag)
                ||row.Atoms.Any(a=>a is not StageRawInteger {Value:>=0}))throw Invalid();
            fields.Add(row.Tag,row.Atoms.Cast<StageRawInteger>().Select(a=>a.Value).ToImmutableArray());
        }
        if(fields.Count!=expected.Count)throw Invalid();
        int start=fields["START"][0],max=fields["START MAX"][0],limit=fields["LIMIT EXPAND MAX"][0];
        if(max is <1 or >255||start>max||limit<max||limit>255||fields["THRONE OF THE CHAOS ENTER LIMIT"][0]>limit
            ||fields["SANITY HEAL BUFF"].Any(v=>v<=0)||fields["SANITY HEAL BUFF ALWAYS"].Any(v=>v<=0)
            ||fields["SANITY HEAL BUFF"][0]>limit||fields["SANITY HEAL BUFF ALWAYS"][0]>limit)throw Invalid();
        if(program.Mode==LocalRaidMode.Guide&&(program.Common.RaidMemberMax!=1
            ||fields["SANITY HEAL BUFF GUIDE"].Any(v=>v<=0)||fields["SANITY HEAL BUFF ALWAYS GUIDE"].Any(v=>v<=0)
            ||fields["SANITY HEAL BUFF GUIDE"][0]>limit||fields["SANITY HEAL BUFF ALWAYS GUIDE"][0]>limit))throw Invalid();
        var actions=program.Stages.ToImmutableDictionary(s=>s.WireIndex,s=>s.Rules.SelectMany(r=>r.OrderedActions).Where(IsSanity).ToImmutableArray());
        foreach(var action in actions.Values.SelectMany(a=>a))
            if(action.Source.ResourcePath!=program.Source.RulePath||action is StageOzmaInitSanity init&&(init.RawValue<0||init.RawValue>max)
                ||action is StageOzmaSetSanityMax bonus&&(bonus.RawValue<0||bonus.RawValue>limit-max))throw Invalid();
        string source=StageRuntimeKernel.SourceIdentity(program);
        string identity=OzmaSanityIdentity.Hash(writer=>
        {
            writer.Write("ordinary-ozma-sanity-definition/v1");writer.Write(source);writer.Write(program.Common.RaidMemberMax);
            foreach(var row in fields.OrderBy(p=>p.Key,StringComparer.Ordinal))
            {writer.Write(row.Key);writer.Write(row.Value.Length);foreach(int value in row.Value)writer.Write(value);}
            foreach(var stage in actions.OrderBy(p=>p.Key))
            {writer.Write(stage.Key);writer.Write(stage.Value.Length);foreach(var action in stage.Value)OzmaSanityIdentity.Action(writer,action);}
        });
        return new(program.Mode,source,identity,program.Common.RaidMemberMax,rows,fields.ToImmutable(),actions);
    }
}

/// <summary>Local timing and action policy, not a recovered native VM contract.</summary>
public sealed class OzmaSanityPolicy
{
    private OzmaSanityPolicy(long ticksPerSecond,int maximumOperations)
    {
        if(ticksPerSecond is <1 or >1000000000||maximumOperations is <1 or >65536)
            throw new OzmaSanityException("InvalidPolicy","Positive bounded tick scale and operation capacity are required.");
        TicksPerSecond=ticksPerSecond;MaximumOperations=maximumOperations;
        Identity=OzmaSanityIdentity.Hash(w=>{w.Write("local-ozma-sanity/v1/base-plus-bonus/init-baseline/exclusive-window/additive-channels");w.Write(ticksPerSecond);w.Write(maximumOperations);});
    }
    public long TicksPerSecond {get;}
    public int MaximumOperations {get;}
    public string Identity {get;}
    public static OzmaSanityPolicy LocalSeconds(long ticksPerSecond=1,int maximumOperations=8192)=>new(ticksPerSecond,maximumOperations);
}
public sealed record OzmaSanityMember(int Max,int Current);
public sealed record OzmaSanityReceipt(long ExpectedVersion,string InputIdentity);
public sealed record OzmaSanitySnapshot(StageExecutionScope Scope,string DefinitionIdentity,string PolicyIdentity,
    long Version,long ClockTick,ImmutableArray<ushort> Roster,ImmutableDictionary<ushort,OzmaSanityMember> Members,
    bool RecoveryAlways,long? NextAlwaysTick,long? NextRecoveryTick,long? RecoveryUntilTick,
    ImmutableDictionary<Guid,OzmaSanityReceipt> Receipts);
public sealed class OzmaSanityInput(StageExecutionScope scope,long expectedVersion,Guid operationId,long clockTick,
    ImmutableArray<ushort> roster,ImmutableArray<StageAction> actions)
{
    public StageExecutionScope Scope {get;}=scope;
    public long ExpectedVersion {get;}=expectedVersion;
    public Guid OperationId {get;}=operationId;
    public long ClockTick {get;}=clockTick;
    public ImmutableArray<ushort> Roster {get;}=roster;
    public ImmutableArray<StageAction> Actions {get;}=actions;
}
public sealed record OzmaSanityChange(ushort Member,OzmaSanityMember Before,OzmaSanityMember After);
public sealed record OzmaSanityPlan(StageExecutionScope Scope,long ExpectedVersion,Guid OperationId,OzmaSanitySnapshot After,
    ImmutableArray<OzmaSanityChange> Changes,long TemporaryPulses,long AlwaysPulses,bool Replay);
