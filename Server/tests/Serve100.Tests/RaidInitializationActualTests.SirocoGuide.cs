using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static partial class RaidInitializationActualTests
{
    // Real borrowed resources; synthetic owner/clock and source VM only. This
    // does not claim committed admission, live combat or client observation.
    private static Task ActualSirocoGuide()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        string digest;using(var stream=File.OpenRead(config.PvfPath))digest=Convert.ToHexString(SHA256.HashData(stream));
        var archive=new StageArchiveIdentity(digest,new FileInfo(config.PvfPath).Length);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:digest,stableSource:true);
        var resources=new LocalRaidResourceCatalog(provider);resources.Prepare();
        var stages=new LocalRaidStageCatalog(provider,resources,archive);stages.Prepare();
        Check.True(stages.TryGet(6,LocalRaidMode.Guide,out var source));
        var layouts=new LocalRaidDungeonCatalog(provider,resources,stages);layouts.Prepare();
        Check.Equal(source.Stages.Sum(s=>s.Dungeons.Length),layouts.AllLayouts.Count(row=>row.RaidType==6&&row.Mode==LocalRaidMode.Guide));
        foreach(var phase in source.Stages)foreach(var dgn in phase.Dungeons){
            Check.True(layouts.TryGet(6,LocalRaidMode.Guide,phase.WireIndex,(uint)dgn.Id.Value,out var prepared));
            Check.Equal(LocalRaidMode.Guide,prepared.Mode);Check.True(!prepared.Layout.UsesOrdinaryRewards);
        }
        var products=new LocalRaidSharedSourceCatalog(provider,stages.AllPrograms,archive,layouts);
        var forms=products.Forms(source)??throw new Exception("Missing actual Guide forms");
        Check.Equal(1,forms.Slots.Length);Check.Equal(100000411,forms.Slots[0].Dungeon.Value);
        Check.Equal(5,SirocoSharedHpDefinition.Freeze(source,forms).Writes.Length);
        Check.True(stages.TryGetOrdinary(6,out var normal));
        Check.True(products.Forms(normal) is not null&&!ReferenceEquals(products.Forms(normal),forms));
        Check.True(products.Gates(source) is null&&products.Gates(normal) is not null&&products.OzmaNative(source) is null);
        Check.True(products.Forms(source with {Source=source.Source with {RuleEntrySha256=new('0',64)}}) is null);
        var rewards=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(provider,resources,stages,new LocalPvfGiftBoxCatalog(provider));rewards.Prepare();
        var reward=rewards.Get(6,LocalRaidMode.Guide);
        Check.True(reward.UnavailableReason is null);Check.Equal((uint)10316916,reward.Retry!.Item);
        Check.True(reward.Phases.All(p=>p.MinimumClears==2));
        var services=new LocalRaidSharedSourceServices(stages,layouts,products.Forms,products.Gates,
            ozmaNative:products.OzmaNative,ozmaPersonal:products.OzmaPersonal);
        var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),6,0,1,StageRuntimeKernel.SourceIdentity(source));
        var utc=new DateTimeOffset(2026,11,18,0,0,0,TimeSpan.Zero);
        var initial=LocalRaidInitialization.Prepare(source,scope,[23],Guid.NewGuid(),100,utc,10,123);
        LocalRaidInitialization.ValidateImage(initial.Image);
        var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.Activation,source,initial.Before,initial.Mechanics,
            null,null,null,null,null,initial.Image.EvidenceId,100,utc,10);
        Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.Activation,source,null));
        var planner=services.CreatePlanner(context);var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(source,10),
            [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
        var preflight=StageRuntimeKernel.Preflight(source,dependencies);Check.True(preflight.Ready,JsonSerializer.Serialize(preflight));
        var plan=new StageRuntimeKernel().Plan(source,initial.Before,new(scope,0,100,context.EvidenceId,initial.Activation(planner)),dependencies);
        Check.True(plan.OrderedRequests.All(services.Consumes));
        var result=services.MaterializeExternal(context,plan,planner.Materialize(plan,dependencies));
        Check.Equal(LocalRaidSharedRuntimePhase.Running,result.Phase);Check.Equal(0,result.Stage.Symbols[source.Symbols["FLOOR"].Key]);
        Check.Equal(StageDungeonState.Open,result.Stage.Dungeons[new(100000387)]);
        foreach(int id in new[]{100000388,100000389,100000390})Check.Equal(StageDungeonState.Cleared,result.Stage.Dungeons[new(id)]);
        return Task.CompletedTask;
    }
}
