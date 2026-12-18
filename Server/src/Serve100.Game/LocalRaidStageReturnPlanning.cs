using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

internal sealed partial record LocalRaidPreyReturnPlanning
{
    private static LocalRaidPreyReturnPlanning PrepareStage(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalRaidOwnerWitness owner,LocalRaidRunWitness witness,LocalAssetsSnapshot stock,long tick,DateTimeOffset utc,
        CancellationToken token,SirocoBossFormSourceBindings? forms)
    {
        _=LocalRaidStageBattleClear.RequireSource(program,owner.Scope,witness.Dungeon);
        string? clearHash=null;
        if(witness.Run.DungeonCleared)
        {
            _=LocalRaidStageBattleClear.ReadCommitted(context,program,prepared,stock,token);
            clearHash=Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false,true).GetBytes(stock.Receipts[LocalRaidStageBattleClear.Key(witness.RunId)].Input)));
        }
        else if(!witness.IsBattleActive)throw new InvalidDataException("Stage giveup needs its current real active Ready run");
        var occupancy=program.RaidType==6&&owner.Scope.StageIndex==0&&LocalRaidSirocoOccupancyDefinition.Requires(program)?LocalRaidSirocoOccupancy.CaptureCurrent(context,program,prepared,token):null;
        var execution=owner.Execution;var plans=ImmutableArray.CreateBuilder<StageExecutionPlan>();
        long frequency=execution.Origin!.TimestampFrequency,unix=utc.ToUnixTimeSeconds();int clockSteps=0;
        Guid evidence=Guid.NewGuid(),operation=Guid.NewGuid();
        void Step(StageOwnerFact fact,Guid? supplied=null)
        {
            var previous=execution;var id=supplied??Guid.NewGuid();
            var planner=new LocalRaidMechanicsPlanner(program,previous.Stage,previous.Mechanics,id,frequency,unix,program.RaidType==6?forms:null,occupancy?.ForStep(previous.Stage,token));
            var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,frequency),
                [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
            var plan=new StageRuntimeKernel().Plan(program,previous.Stage,new(previous.Stage.Scope,previous.Stage.Version,tick,id,fact),dependencies,cancellationToken:token);
            var mechanics=planner.Materialize(plan,dependencies,token);
            if(!LocalRaidClockRules.CanPublish(plan))throw new InvalidDataException("Stage return needs an unregistered phase/run/asset/external consumer");
            execution=previous with {Stage=plan.After,Mechanics=mechanics};
            if(execution.Stage.Version!=checked(previous.Stage.Version+1)||execution.Stage.Scope!=owner.Scope||!execution.Current(owner.Account,owner.Channel,owner.Raid))
                throw new InvalidDataException("Stage return lost its current owner/VM version");
            plans.Add(plan);
        }
        void Drain()
        {
            while(LocalRaidClockRules.NextDue(execution.Stage) is {} due&&due<=tick)
            {if(clockSteps++>=16)throw new InvalidDataException("Stage return exceeds its paired 16-step clock budget");Step(new StageClockFact());}
        }
        Drain();
        if(!witness.Run.DungeonCleared)occupancy=occupancy?.ProposeGaveUp(witness,token);
        if(!witness.Run.DungeonCleared)Step(new StageOwnerDungeonOccurrence(StageDungeonEventKind.GaveUp,new(checked((int)witness.Dungeon))),evidence);
        Drain();owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);token.ThrowIfCancellationRequested();
        return new(execution,evidence,operation,clearHash,plans.ToImmutable());
    }
}
