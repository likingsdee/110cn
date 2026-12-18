using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static partial class RaidInitializationActualTests
{
    private static Task ActualPreyGuide()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        string digest;using(var stream=File.OpenRead(config.PvfPath))digest=Convert.ToHexString(SHA256.HashData(stream));
        var archive=new StageArchiveIdentity(digest,new FileInfo(config.PvfPath).Length);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:digest,stableSource:true);
        var resources=new LocalRaidResourceCatalog(provider);resources.Prepare();
        var stages=new LocalRaidStageCatalog(provider,resources,archive);stages.Prepare();
        Check.True(stages.TryGet(3,LocalRaidMode.Guide,out var program));
        Check.Equal(LocalRaidMode.Guide,program.Mode);Check.Equal(2,program.Stages.Length);
        Check.True(program.Stages.SelectMany(s=>s.Dungeons).Select(d=>d.Id.Value).Order().SequenceEqual(
            new[]{291100382}.Concat(Enumerable.Range(291100384,14))));
        foreach(ulong seed in new ulong[]{0,1})
        {
            var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),3,0,1,StageRuntimeKernel.SourceIdentity(program));
            var prepared=LocalRaidInitialization.Prepare(program,scope,[23],Guid.NewGuid(),100,
                new DateTimeOffset(2026,11,18,0,0,0,TimeSpan.Zero),10,seed);
            var values=prepared.Image.Symbols.ToDictionary(row=>row.Symbol.Key,row=>row.Value);
            Check.Equal((int)seed,values[129]);
            var placed=prepared.Mechanics.PreyAreas!.Areas.Values.Where(a=>a.Dungeon!=0).Select(a=>a.Dungeon).ToHashSet();
            Check.Equal(6,placed.Count);
            foreach(var dungeon in program.Stages[0].Dungeons.Where(d=>d.SingleType is not null))
                Check.Equal(dungeon.SingleType==(int)seed&&dungeon.TypeRaw!="magic tower",placed.Contains(dungeon.Id.Value));
            LocalRaidInitialization.ValidateImage(prepared.Image);
            // Actual source VM/area consumers with explicit synthetic owner
            // facts; the real owner and complete native path are tested by TCP.
            var vm=prepared.Before;var mechanics=prepared.Mechanics;long tick=100;
            void Step(StageOwnerFact? fact=null,long? nextTick=null)
            {
                tick=nextTick??tick;
                var moment=prepared.Image.ActivatedAtUtc.AddSeconds((tick-100)/10);
                var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.MonsterDeath,program,vm,mechanics,
                    null,null,null,null,null,fact is null?prepared.Image.EvidenceId:Guid.NewGuid(),tick,moment,10);
                var planner=new LocalRaidMechanicsPlanner(context,null,null);
                var deps=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,10),
                    [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                var plan=new StageRuntimeKernel().Plan(program,vm,new(scope,vm.Version,tick,context.EvidenceId,fact??prepared.Activation(planner)),deps);
                mechanics=planner.Materialize(plan,deps);vm=plan.After;
            }
            Step();
            var tower=program.Stages[0].Dungeons.Single(d=>d.TypeRaw=="magic tower"&&d.SingleType==(int)seed);
            Step(new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,new(291100382)));
            Check.True(mechanics.PreyAreas!.Reservations.ContainsKey(tower.Id.Value));
            Check.Equal(1,mechanics.PreyAreas.Reservations.Count);
            long due=vm.Timers[new(StageTimerFamily.Ordinary,500,tower.Id.Value)].DueTick;
            Step(new StageClockFact(),due);
            Check.True(mechanics.PreyAreas!.Areas.Values.Any(area=>area.Dungeon==tower.Id.Value));
            Check.Equal(0,mechanics.PreyAreas.Reservations.Count);
            foreach(var wrong in program.Stages[0].Dungeons.Where(d=>d.TypeRaw=="sanctuary"&&d.SingleType!=(int)seed))
                Step(new StageOwnerDungeonState(wrong.Id,StageDungeonState.Cleared));
            Check.True(!vm.Cleared);
            foreach(var shrine in program.Stages[0].Dungeons.Where(d=>d.TypeRaw=="sanctuary"&&d.SingleType==(int)seed))
                Step(new StageOwnerDungeonState(shrine.Id,StageDungeonState.Cleared));
            Check.True(vm.Cleared);
        }
        var layouts=new LocalRaidDungeonCatalog(provider,resources,stages);Check.Equal(121,layouts.Prepare());
        Check.Equal(15,layouts.AllLayouts.Count(row=>row.RaidType==3&&row.Mode==LocalRaidMode.Guide));
        var rewards=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(provider,resources,stages,new LocalPvfGiftBoxCatalog(provider));
        Check.Equal(6,rewards.Prepare());var source=rewards.Get(3,LocalRaidMode.Guide);
        Check.Equal(LocalRaidMode.Guide,source.Mode);Check.True(source.UnavailableReason is null);
        Check.Equal((uint)10309342,source.Retry!.Item);
        Check.True(source.Phases[0].Pools.IsEmpty);Check.True(!source.Phases[1].Pools.IsEmpty);
        var fwGuide=rewards.Get(2,LocalRaidMode.Guide);
        Check.Equal(LocalRaidMode.Guide,fwGuide.Mode);Check.True(fwGuide.UnavailableReason is null);
        Check.Equal((uint)10309054,fwGuide.Retry!.Item);
        Check.True(!fwGuide.Phases[0].Pools.IsEmpty);
        return Task.CompletedTask;
    }
}
