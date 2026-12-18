using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class OzmaSanityPlanner
{
    private static OzmaSanityException Fail(string code,string message)=>new(code,message);
    private static void Scope(OzmaSanityDefinition definition,StageExecutionScope scope)
    {
        if(scope.Owner==Guid.Empty||scope.RaidId==Guid.Empty||scope.Epoch<=0||scope.PhaseGeneration<=0
            ||scope.RaidType!=7||!definition.Actions.ContainsKey(scope.StageIndex))
            throw Fail("InvalidScope","A real current ordinary Ozma owner, raid and phase generation is required.");
        if(scope.SourceIdentity!=definition.SourceIdentity)throw Fail("SourceMismatch","Sanity source differs from the frozen stage source.");
    }
    private static void Roster(OzmaSanityDefinition definition,ImmutableArray<ushort> roster)
    {
        if(roster.IsDefaultOrEmpty||roster.Length>definition.MaximumMembers||roster.Any(uid=>uid is 0 or ushort.MaxValue)||roster.Distinct().Count()!=roster.Length)
            throw Fail("InvalidRoster","Only a positive unique supplied real roster within the source member bound is accepted.");
    }
    public static OzmaSanitySnapshot Create(OzmaSanityDefinition definition,StageExecutionScope scope,
        ImmutableArray<ushort> roster,long clockTick,OzmaSanityPolicy policy,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();Scope(definition,scope);Roster(definition,roster);
        if(clockTick<0)throw Fail("InvalidInput","Clock ticks must be nonnegative.");
        var members=roster.ToImmutableDictionary(uid=>uid,_=>new OzmaSanityMember(definition.StartMax,definition.Start));
        token.ThrowIfCancellationRequested();
        return new(scope,definition.Identity,policy.Identity,0,clockTick,roster,members,false,null,null,null,
            ImmutableDictionary<Guid,OzmaSanityReceipt>.Empty);
    }
    private static void Snapshot(OzmaSanityDefinition definition,OzmaSanitySnapshot before,OzmaSanityPolicy policy)
    {
        Scope(definition,before.Scope);Roster(definition,before.Roster);
        if(before.DefinitionIdentity!=definition.Identity)throw Fail("SourceMismatch","Sanity configuration or frozen action sources changed.");
        if(before.PolicyIdentity!=policy.Identity)throw Fail("PolicyMismatch","Clock units, behavior policy or receipt capacity changed.");
        if(before.Version<0||before.ClockTick<0||before.Members.Count!=before.Roster.Length
            ||before.Roster.Any(uid=>!before.Members.ContainsKey(uid))
            ||before.Members.Values.Any(m=>m.Max<definition.StartMax||m.Max>definition.LimitMax||m.Current<0||m.Current>m.Max)
            ||before.RecoveryAlways!=before.NextAlwaysTick.HasValue||before.NextAlwaysTick is {} a&&a<=before.ClockTick
            ||before.NextRecoveryTick.HasValue!=before.RecoveryUntilTick.HasValue
            ||before.NextRecoveryTick is {} n&&n<=before.ClockTick||before.RecoveryUntilTick is {} e&&e<=before.ClockTick
            ||before.Receipts.Count>policy.MaximumOperations||before.Receipts.Count>before.Version
            ||before.Receipts.Keys.Any(id=>id==Guid.Empty)
            ||before.Receipts.Values.Any(r=>r.ExpectedVersion<0||r.ExpectedVersion>=before.Version||r.InputIdentity.Length!=64||!r.InputIdentity.All(Uri.IsHexDigit))
            ||before.Receipts.Values.Select(r=>r.ExpectedVersion).Distinct().Count()!=before.Receipts.Count)
            throw Fail("InvalidSnapshot","Sanity snapshot contains invalid members, clock schedules or operation receipts.");
    }
    private static string InputIdentity(OzmaSanityInput input)=>OzmaSanityIdentity.Hash(w=>
    {
        w.Write(input.Scope.Owner.ToByteArray());w.Write(input.Scope.Epoch);w.Write(input.Scope.RaidId.ToByteArray());
        w.Write(input.Scope.RaidType);w.Write(input.Scope.StageIndex);w.Write(input.Scope.PhaseGeneration);w.Write(input.Scope.SourceIdentity);
        w.Write(input.ExpectedVersion);w.Write(input.OperationId.ToByteArray());w.Write(input.ClockTick);
        w.Write(input.Roster.Length);foreach(ushort uid in input.Roster)w.Write(uid);
        w.Write(input.Actions.Length);foreach(var action in input.Actions)OzmaSanityIdentity.Action(w,action);
    });
    public OzmaSanityPlan Plan(OzmaSanityDefinition definition,OzmaSanitySnapshot before,OzmaSanityInput input,
        OzmaSanityPolicy policy,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();Snapshot(definition,before,policy);
        if(input.Scope!=before.Scope)throw Fail("ScopeMismatch","Sanity operation belongs to another immutable owner/phase scope.");
        if(input.Roster.IsDefault||!input.Roster.SequenceEqual(before.Roster))throw Fail("RosterMismatch","The complete real roster changed.");
        if(input.OperationId==Guid.Empty||input.ExpectedVersion<0||input.ClockTick<0||input.Actions.IsDefault)
            throw Fail("InvalidInput","A bounded immutable action input and operation identity are required.");
        if(input.Actions.Length>128)throw Fail("ActionLimit","Sanity actions per operation exceed the bounded planner input.");
        foreach(var action in input.Actions)
        {
            token.ThrowIfCancellationRequested();
            if(action is null||!OzmaSanityDefinition.IsSanity(action)||!definition.Actions[before.Scope.StageIndex].Contains(action))
                throw Fail("UnsupportedAction","Action, raw operand or source span is absent from this frozen ordinary stage.");
        }
        string identity=InputIdentity(input);
        if(before.Receipts.TryGetValue(input.OperationId,out var receipt))
        {
            if(receipt.ExpectedVersion!=input.ExpectedVersion||receipt.InputIdentity!=identity)
                throw Fail("OperationConflict","A prior operation identity has a different immutable payload.");
            token.ThrowIfCancellationRequested();return new(before.Scope,before.Version,input.OperationId,before,[],0,0,true);
        }
        if(input.ExpectedVersion!=before.Version)throw Fail("VersionMismatch","Sanity operation was prepared against another version.");
        if(input.ClockTick<before.ClockTick)throw Fail("ClockRegression","Sanity clock cannot move backwards.");
        if(before.Receipts.Count>=policy.MaximumOperations)throw Fail("OperationLimit","Per-phase operation receipt capacity is exhausted; no history is evicted.");
        try{return Calculate(definition,before,input,policy,identity,token);}
        catch(OverflowException){throw Fail("ArithmeticOverflow","Sanity clock, version or arithmetic exceeds its explicit supported range.");}
    }
    private static OzmaSanityPlan Calculate(OzmaSanityDefinition definition,OzmaSanitySnapshot before,OzmaSanityInput input,
        OzmaSanityPolicy policy,string identity,CancellationToken token)
    {
        var members=before.Members.ToBuilder();bool always=before.RecoveryAlways;
        long? nextAlways=before.NextAlwaysTick,nextTemporary=before.NextRecoveryTick,end=before.RecoveryUntilTick;
        long temporaryPulses=0,alwaysPulses=0;
        ImmutableArray<int> Recovery(string tag)=>tag=="SANITY HEAL BUFF"?definition.Recovery:definition.RecoveryAlways;
        long Period(string tag)=>checked((long)Recovery(tag)[1]*policy.TicksPerSecond);
        void Heal(string tag,long pulses)
        {
            if(pulses==0)return;int amount=Recovery(tag)[0];
            foreach(ushort uid in before.Roster)
            {
                token.ThrowIfCancellationRequested();var member=members[uid];
                int needed=(member.Max-member.Current+amount-1)/amount;
                int value=pulses>=needed?member.Max:checked(member.Current+checked((int)pulses)*amount);
                members[uid]=member with {Current=value};
            }
        }
        // Advance the previous schedules before source actions at this observation.
        if(nextTemporary is {} timed&&end is {} until)
        {
            long last=Math.Min(input.ClockTick,until-1),period=Period("SANITY HEAL BUFF");
            if(timed<=last)temporaryPulses=checked(1+(last-timed)/period);
            Heal("SANITY HEAL BUFF",temporaryPulses);
            if(input.ClockTick>=until){nextTemporary=null;end=null;}
            else if(temporaryPulses>0)
                nextTemporary=temporaryPulses>(until-timed)/period?until:checked(timed+temporaryPulses*period);
        }
        if(nextAlways is {} permanent)
        {
            long period=Period("SANITY HEAL BUFF ALWAYS");
            if(permanent<=input.ClockTick)
            {
                alwaysPulses=checked(1+(input.ClockTick-permanent)/period);Heal("SANITY HEAL BUFF ALWAYS",alwaysPulses);
                nextAlways=checked(permanent+checked(alwaysPulses*period));
            }
        }
        foreach(var action in input.Actions)
        {
            token.ThrowIfCancellationRequested();
            switch(action)
            {
                case StageOzmaInitSanity init:
                    foreach(ushort uid in before.Roster){token.ThrowIfCancellationRequested();members[uid]=new(definition.StartMax,init.RawValue);}
                    nextTemporary=null;end=null;break;
                case StageOzmaSetSanityMax bonus:
                    int maximum=checked(definition.StartMax+bonus.RawValue);
                    foreach(ushort uid in before.Roster){token.ThrowIfCancellationRequested();members[uid]=new(maximum,Math.Min(members[uid].Current,maximum));}
                    break;
                case StageOzmaSanityRecovery:
                    long duration=checked((long)definition.Recovery[2]*policy.TicksPerSecond);
                    end=checked(input.ClockTick+duration);
                    nextTemporary=checked(input.ClockTick+Math.Min(duration,Period("SANITY HEAL BUFF")));break;
                case StageOzmaSanityFullRecovery:
                    foreach(ushort uid in before.Roster){token.ThrowIfCancellationRequested();members[uid]=members[uid] with {Current=members[uid].Max};}break;
                case StageOzmaSanityRecoveryAlways:
                    if(!always){always=true;nextAlways=checked(input.ClockTick+Period("SANITY HEAL BUFF ALWAYS"));}break;
                default:throw Fail("UnsupportedAction","Unsupported sanity action.");
            }
        }
        token.ThrowIfCancellationRequested();long version=checked(before.Version+1);
        var after=before with {Version=version,ClockTick=input.ClockTick,Members=members.ToImmutable(),RecoveryAlways=always,
            NextAlwaysTick=nextAlways,NextRecoveryTick=nextTemporary,RecoveryUntilTick=end,
            Receipts=before.Receipts.Add(input.OperationId,new(before.Version,identity))};
        var changes=before.Roster.Where(uid=>before.Members[uid]!=after.Members[uid])
            .Select(uid=>new OzmaSanityChange(uid,before.Members[uid],after.Members[uid])).ToImmutableArray();
        token.ThrowIfCancellationRequested();return new(before.Scope,before.Version,input.OperationId,after,changes,temporaryPulses,alwaysPulses,false);
    }
}
