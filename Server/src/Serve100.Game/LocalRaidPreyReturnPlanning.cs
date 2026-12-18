using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
namespace Serve100.Game;
internal sealed partial record LocalRaidPreyReturnPlanning(LocalRaidExecutionState Execution,Guid EvidenceId,Guid OperationId,string? ClearReceiptHash,ImmutableArray<StageExecutionPlan> Plans)
{
    internal static LocalRaidPreyReturnPlanning Prepare(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalRaidOwnerWitness owner,LocalRaidRunWitness witness,LocalAssetsSnapshot stock,long tick,DateTimeOffset utc,CancellationToken token,SirocoBossFormSourceBindings? forms=null)
    {
        if(program.RaidType!=3)return PrepareStage(context,program,prepared,owner,witness,stock,tick,utc,token,forms);
        // Authenticate the committed clear against the real captured context,
        // never a fabricated context containing calculated clock After values.
        var committedClear=witness.Run.DungeonCleared?LocalRaidPreyBattleClear.ReadCommitted(context,program,prepared,stock,token):null;
        var execution=owner.Execution;var plans=ImmutableArray.CreateBuilder<StageExecutionPlan>();
        long frequency=execution.Origin!.TimestampFrequency,unix=utc.ToUnixTimeSeconds();int clockSteps=0;
        void Step(StageOwnerFact fact,Guid? suppliedEvidence=null)
        {
            token.ThrowIfCancellationRequested();
            var previous=execution;var evidence=suppliedEvidence??Guid.NewGuid();
            var planner=new LocalRaidMechanicsPlanner(program,previous.Stage,previous.Mechanics,evidence,frequency,unix);
            var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,frequency),
                [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
            var plan=new StageRuntimeKernel().Plan(program,previous.Stage,
                new(previous.Stage.Scope,previous.Stage.Version,tick,evidence,fact),dependencies,cancellationToken:token);
            var mechanics=planner.Materialize(plan,dependencies,token);
            if(!LocalRaidClockRules.CanPublish(plan))
                throw new InvalidDataException("Return step needs an unregistered phase/run/asset/external consumer");
            var next=previous with {Stage=plan.After,Mechanics=mechanics};
            if(next.Stage.Version!=checked(previous.Stage.Version+1)||next.Stage.Scope!=owner.Scope
                ||!next.Current(owner.Account,owner.Channel,owner.Raid))
                throw new InvalidDataException("Return step lost its exact actual owner/VM version");
            execution=next;plans.Add(plan);
        }
        void DrainClock()
        {
            while(LocalRaidClockRules.NextDue(execution.Stage) is {} due&&due<=tick)
            {
                if(clockSteps++>=16)throw new InvalidDataException("Return same-tick clock work exceeds the explicit 16-step owner budget");
                // Newly scheduled zero-delay work is taken only by a subsequent
                // explicit clock fact, under this same captured tick/Unix pair.
                Step(new StageClockFact());
            }
        }
        DrainClock();
        var mechanics=execution.Mechanics;
        if(mechanics.PreyAreas is not {} areas||mechanics.PreyPresence is not {} before||before.Runs.IsDefault||before.PlacementHolds.IsDefault)
            throw new InvalidDataException("Return needs its complete observed Prey domain");
        var definition=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));
        var policy=PreyAreaSpawnPolicy.LocalV1(execution.Origin!.TimestampFrequency,0);
        var frame=new StageDomainPlanningContext(owner.Scope,execution.Stage.Version,tick,execution.Stage.Symbols,execution.Stage.Dungeons,null);
        Guid evidence=Guid.NewGuid(),operation=Guid.NewGuid();PreyAreaPresence after;PreyAreaSpawnCommand command;string? clearHash=null;
        if(witness.Run.DungeonCleared)
        {
            var clear=committedClear!;
            var actual=clear.Outcome.Run;
            bool Same(PreyAreaRunBinding candidate)=>candidate.Area==actual.Area&&candidate.Dungeon==actual.Dungeon
                &&candidate.PartyId==actual.PartyId&&candidate.RunId==actual.RunId&&!candidate.Members.IsDefault&&candidate.Members.SequenceEqual(actual.Members);
            var holds=before.PlacementHolds.Where(hold=>!(hold.EvidenceId==clear.EvidenceId&&Same(hold.Run))).ToImmutableArray();
            if(holds.Length!=before.PlacementHolds.Length-1)throw new InvalidDataException("Qualified clear must release only its one retained placement");
            after=before with {Version=checked(before.Version+1),PlacementHolds=holds};
            command=new PreyAreaObservePresence(before,evidence);
            clearHash=Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false,true).GetBytes(stock.Receipts[LocalRaidPreyBattleClear.Key(witness.RunId)].Input)));
        }
        else
        {
            if(!witness.IsBattleActive)throw new InvalidDataException("Only a current actual active run may voluntarily give up");
            var runs=before.Runs.Where(run=>run.RunId==witness.RunId&&run.PartyId==witness.PartyId&&run.Dungeon.Value==checked((int)witness.Dungeon)
                &&!run.Members.IsDefault&&run.Members.SequenceEqual(new[]{owner.CharacterId})).ToArray();
            if(runs.Length!=1)throw new InvalidDataException("GaveUp requires the one exact actual formerly observed run");
            var actual=runs[0];after=before with {Version=checked(before.Version+1),Runs=before.Runs.Remove(actual)};
            command=new PreyAreaRunEnded(new PreyAreaRunEndProof(owner.Scope,evidence,execution.Stage.Version,PreyAreaRunEndKind.GaveUp,actual,before,PreyAreaTerminalProtection.Release));
        }
        var planned=PreyAreaSpawnPlanner.Plan(definition,areas,new(owner.Scope,areas.Version,operation,areas.OwnerSeed,frame,after,new(tick,utc.ToUnixTimeSeconds()),command),policy,token);
        if(planned.Replay||!planned.Symbols.IsEmpty||!planned.Dungeons.IsEmpty||!planned.Areas.IsEmpty
            ||planned.After.Version!=checked(areas.Version+1)||planned.After.DrawCounter!=areas.DrawCounter)
            throw new InvalidDataException("Return terminal/release before-step cannot change VM or placement");
        if(witness.Run.DungeonCleared?planned.Outcome is not null:planned.Outcome is not {Kind:PreyAreaRunEndKind.GaveUp,Protection:PreyAreaTerminalProtection.Release} terminal
            ||terminal.Scope!=owner.Scope||terminal.EvidenceId!=evidence||terminal.Run.RunId!=witness.RunId||terminal.Run.PartyId!=witness.PartyId)
            throw new InvalidDataException("Return terminal outcome differs from its qualified owner cause");
        execution=execution with {Mechanics=mechanics with {PreyAreas=planned.After,PreyPresence=after}};
        if(!witness.Run.DungeonCleared)
            Step(new StageOwnerDungeonOccurrence(StageDungeonEventKind.GaveUp,new(checked((int)witness.Dungeon))),evidence);
        DrainClock();
        token.ThrowIfCancellationRequested();
        return new(execution,evidence,operation,clearHash,plans.ToImmutable());
    }
}
