using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;

internal static partial class RaidInitializationActualTests
{
    private sealed class HardGateOnlyStages(StageProgram source):ILocalRaidStageCatalog
    {
        public bool TryGetOrdinary(byte type,out StageProgram program){program=null!;return false;}
        public bool TryGet(byte type,LocalRaidMode mode,out StageProgram program)
        {program=source;return type==6&&mode==LocalRaidMode.Hard;}
    }
    private sealed class HardGateIdle:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Idle"));}
    // One actual read-only provider; source-bound resource/VM/consumer checks
    // with synthetic owner facts. No committed admission, TCP or client UI claim.
    private static async Task ActualSirocoHardGates()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        string digest;using(var stream=File.OpenRead(config.PvfPath))digest=Convert.ToHexString(SHA256.HashData(stream));
        var archive=new StageArchiveIdentity(digest,new FileInfo(config.PvfPath).Length);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:digest,stableSource:true);
        var resources=new LocalRaidResourceCatalog(provider);resources.Prepare();
        var raw=resources.Definitions.Single(r=>r.Type==6);string symbol=raw.Path+".symbol";
        var source=new LocalRaidStageTextCompiler().Compile(6,raw.Path,raw.NativeRules,raw.Hash,
            provider.ReadText(symbol,1024*1024),provider.Probe(symbol).Sha256,LocalRaidMode.Hard,archive);
        var stages=new HardGateOnlyStages(source);var layouts=new LocalRaidDungeonCatalog(provider,resources,stages);layouts.Prepare();
        Check.Equal(source.Stages.Sum(s=>s.Dungeons.Length),layouts.AllLayouts.Length);Check.True(layouts.Layouts.IsEmpty);
        var gates=SirocoGateSourceAdapter.Prepare(provider,source,archive,layouts);
        Check.Equal(StageRuntimeKernel.SourceIdentity(source),gates.SourceIdentity);Check.Equal(4,gates.Bindings.Length);Check.Equal(9,gates.Actions.Length);
        var occupancy=LocalRaidSirocoOccupancyDefinition.Freeze(source);Check.Equal(4,occupancy.Predicates.Length);
        Check.True(occupancy.Predicates.Select(p=>p.Dungeon.Value).SequenceEqual(Enumerable.Range(100000343,4)));
        var forms=SirocoBossFormSourceAdapter.Prepare(provider,source,archive).Bindings;Check.Equal(3,forms.Slots.Length);
        var services=new LocalRaidSharedSourceServices(stages,layouts,_=>forms,_=>gates);
        var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),6,0,1,StageRuntimeKernel.SourceIdentity(source));
        var utc=new DateTimeOffset(2026,11,18,0,0,0,TimeSpan.Zero);
        var initial=LocalRaidInitialization.Prepare(source,scope,[23],Guid.NewGuid(),100,utc,10,123);
        var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.Activation,source,initial.Before,initial.Mechanics,
            null,null,null,null,null,initial.Image.EvidenceId,100,utc,10);
        var planner=services.CreatePlanner(context);var deps=Dependencies(planner);var preflight=StageRuntimeKernel.Preflight(source,deps);
        Check.True(preflight.Ready,JsonSerializer.Serialize(preflight));
        var activation=new StageRuntimeKernel().Plan(source,initial.Before,new(scope,0,100,context.EvidenceId,initial.Activation(planner)),deps);
        var active=services.MaterializeExternal(context,activation,planner.Materialize(activation,deps));
        Check.Equal(LocalRaidSharedRuntimePhase.Running,active.Phase);
        await using var session=new GameSession(8,new HardGateIdle());
        var identity=new LocalPlayerIdentity(session,"synthetic:hard23",session.Id,1,23,1,67,67,1);
        var raid=new LocalSharedRaid(scope.RaidId,1,67,67,6,LocalRaidPhase.Running,[],7,new('7',64),1,identity,[]){Mode=LocalRaidMode.Hard};
        var lobby=new LocalRaidLobbyDefinition(6,67,95,8935,new(83,1,820,200,5),new(83,2,900,260,5),1,2,1,16,false,false,new('7',64)){MaximumParties=8};
        LocalRaidSharedPlanningContext Current(StageExecutionState vm,LocalRaidMechanicsSnapshot mechanics,LocalRaidSharedRun run)
        {
            var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),raid,[],lobby,source,initial.Image,vm,mechanics);
            var runtime=new LocalRaidSharedRuntime(scope.RaidId,1,1,LocalRaidSharedRuntimePhase.Running,reservation,vm,mechanics,new(10,100,utc,123),null,
                ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty.Add(run.PartyId,run),[],[],1);
            return new(LocalRaidSharedRuntimeEventKind.SourceSymbol,source,vm,mechanics,runtime,run,run,identity,null,Guid.NewGuid(),100,utc,10);
        }
        LocalRaidSharedRun Run(SirocoGateSourceBinding binding)
        {
            var layout=binding.Prepared.Layout;var room=LocalDungeonNavigation.OrderedRooms(layout).Single(r=>r.MapId==(uint)binding.Map.Value);
            return new(Guid.NewGuid(),1,1,identity,Guid.NewGuid(),binding.Prepared,1,402,500,LocalDungeonPhase.Ready,room,1,true,false,
                [new(identity,0,LocalRaidSharedMemberLife.Ready)],[],[]);
        }
        StageRuntimeDependencies Dependencies(LocalRaidMechanicsPlanner value)=>new(value,LocalRaidClockUnits.LocalSeconds(source,10),
            [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
        foreach(var binding in gates.Bindings)
        {
            var run=Run(binding);Check.Equal(LocalRaidMode.Hard,run.Prepared.Mode);
            Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.SourceSymbol,source,run.Prepared));
            Check.True(!services.Supports(LocalRaidSharedRuntimeEventKind.SourceSymbol,source,run.Prepared with{Mode=LocalRaidMode.Normal}));
            var current=Current(active.Stage,active.Mechanics,run);
            var fence=new LocalRaidSharedRunFence(scope.RaidId,1,1,run.PartyId,run.RunId,1,scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
            var input=new LocalRaidSharedSourceSymbolInput(fence,(uint)binding.Kill.Key,1,0,1);
            var fact=(StageOwnerSymbolValue)services.Facts(current with{SourceSymbol=input}).Single();Check.Equal(binding.Kill,fact.Symbol);Check.Equal(1,fact.Value);
            Check.Throws<InvalidDataException>(()=>services.Facts(current with{SourceSymbol=input with{Key=(uint)(binding.Kill.Key==206?203:binding.Kill.Key+1)}}));
            Check.Throws<InvalidDataException>(()=>services.Facts(current with{SourceSymbol=input with{Value=2}}));
            Check.True(run.DeadActors.IsEmpty);
        }
        var present=Run(gates.Bindings[0]);var entering=Current(active.Stage,active.Mechanics,present);
        var enterPlanner=services.CreatePlanner(entering);var enterDeps=Dependencies(enterPlanner);
        var entered=new StageRuntimeKernel().Plan(source,active.Stage,new(scope,active.Stage.Version,100,entering.EvidenceId,
            new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(100000343))),enterDeps);
        var enterMechanics=enterPlanner.Materialize(entered,enterDeps);
        int latch=source.Symbols["GATE OF RULE ENTER"].Key;Check.Equal(1,entered.After.Symbols[latch]);
        foreach(bool occupied in new[]{true,false})
        {
            var run=occupied?present:present with{Members=present.Members.Select(m=>m with{Life=LocalRaidSharedMemberLife.Exited}).ToImmutableArray()};
            var current=Current(entered.After,enterMechanics,run);var consumer=services.CreatePlanner(current);var units=Dependencies(consumer);
            var probe=new StageDomainPlanningContext(scope,entered.After.Version,100,entered.After.Symbols,entered.After.Dungeons,null);
            Check.Equal(occupied?1:0,consumer.DungeonTypeInCount(probe,"gate of rule",default));
            var plan=new StageRuntimeKernel().Plan(source,entered.After,new(scope,entered.After.Version,100,current.EvidenceId,
                new StageOwnerDungeonOccurrence(StageDungeonEventKind.GaveUp,new(100000343))),units);
            _=consumer.Materialize(plan,units);Check.Equal(occupied?1:0,plan.After.Symbols[latch]);
            Check.Equal(!occupied,plan.OrderedRequests.OfType<StageTimerResetRequest>().Any(reset=>reset.Key==new StageTimerKey(StageTimerFamily.Ordinary,7,99999)));
        }
        Check.Throws<InvalidDataException>(()=>SirocoGateSourceAdapter.Prepare(provider,source,archive with{Bytes=archive.Bytes+1},layouts));
    }
}
