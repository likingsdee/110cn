namespace Serve100.Game;

public sealed partial class LocalRaidInitialization
{
    // The factory output and the actual materializer must agree before an
    // initial owner fact can be constructed. No wire-ready flag is accepted.
    public StageActivationFact Activation(LocalRaidMechanicsPlanner planner)
    {
        ArgumentNullException.ThrowIfNull(planner);
        if(!planner.AcceptsInitialization(this))
            throw new StageRuntimeException("InvalidInitialization","Initialization does not belong to this exact prepared stage, mechanics, roster, evidence and paired clock.");
        ValidateImage(Image);
        return new(new LocalRaidInitializationSeed(this,planner));
    }
}

// Read-only bound internal input. Only the source factory can create the
// prepared object; only its real matching materializer can bind this seed.
public sealed class LocalRaidInitializationSeed
{
    private readonly LocalRaidInitialization prepared;
    private readonly LocalRaidMechanicsPlanner planner;
    internal LocalRaidInitializationSeed(LocalRaidInitialization prepared,LocalRaidMechanicsPlanner planner)
    {this.prepared=prepared;this.planner=planner;}
    public LocalRaidInitializationImage Image=>prepared.Image;
    public string DomainIdentity=>planner.Identity;
    internal void Validate(StageProgram program,StageExecutionState before,StageExecutionInput input,
        StageRuntimeDependencies dependencies,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(program,prepared.Program)||before!=prepared.Before||before.Version!=0
            ||before.Scope!=Image.Scope||input.Scope!=Image.Scope||input.ExpectedVersion!=0
            ||input.EvidenceId!=Image.EvidenceId||input.ClockTick!=Image.ClockTick
            ||!ReferenceEquals(dependencies.Domain,planner)||!planner.AcceptsInitialization(prepared))
            throw new StageRuntimeException("InvalidInitialization","Initial seed changed its frozen source, baseline, evidence, clock or real materializer.");
        try{LocalRaidInitialization.ValidateImage(Image);}
        catch(InvalidDataException error){throw new StageRuntimeException("InvalidInitialization",error.Message);}
        token.ThrowIfCancellationRequested();
    }
}

public sealed record StageInitializedRequest(LocalRaidInitializationImage Initialization,string DomainIdentity) : StageRuntimeRequest;
