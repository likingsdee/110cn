using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RaidInitializationActualTests
{
    // Full-suite resource composition only. This borrows Actual's one provider;
    // identities, clocks, participation and draw envelopes are synthetic. There
    // is no listener, selected player account, admission COMMIT or combat actor.
    private static async Task<LocalRaidDungeonCatalog> ActualSharedSourceProducts(PvfResourceProvider provider,
        LocalRaidResourceCatalog resources,LocalRaidStageCatalog stages,StageArchiveIdentity archive)
    {
        var layouts=new LocalRaidDungeonCatalog(provider,resources,stages);
        Check.Equal(121,layouts.Prepare());
        var siroco=stages.Programs.Single(program=>program.RaidType==6);
        var ozma=stages.Programs.Single(program=>program.RaidType==7);
        var forms=SirocoBossFormSourceAdapter.Prepare(provider,siroco,archive).Bindings;
        var gates=SirocoGateSourceAdapter.Prepare(provider,siroco,archive,layouts);
        var native=LocalRaidSharedOzmaNativeSourceAdapter.Prepare(provider,ozma,layouts);
        var personal=LocalRaidSharedOzmaPersonalSourceAdapter.Prepare(provider,ozma,layouts);
        var rewardGifts=new LocalPvfGiftBoxCatalog(provider);
        var rewards=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(provider,resources,stages,rewardGifts);
        Check.Equal(6,rewards.Prepare());
        var unlimited=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(provider,resources,stages,rewardGifts,unlimitedChallenges:true);
        Check.Equal(6,unlimited.Prepare());
        var directResets=ImmutableDictionary.CreateBuilder<byte,LocalRaidRewardResetPolicy>();
        var directBindings=ImmutableDictionary.CreateBuilder<(byte Raid,byte Stage),LocalRaidRewardVerifiedPhase>();
        foreach(byte type in new byte[]{0,1,2,3,6,7})
        {
            var source=rewards.Get(type);directResets.Add(type,source.Reset);
            foreach(var phase in source.Phases)
            {
                // Reuse the public, already reviewed source rows and audience
                // bindings; omitted rows retain the same explicit exclusion.
                var pools=phase.Pools.Select(pool=>new LocalRaidRewardVerifiedPool(pool.Identity,pool.Audience,
                    pool.Rows.Select(row=>row.Ordinal).ToImmutableArray())).ToImmutableArray();
                var included=pools.SelectMany(pool=>pool.RowOrdinals).ToHashSet();
                var excluded=Enumerable.Range(0,phase.RawRewards.Length).Where(row=>!included.Contains(row))
                    .ToImmutableDictionary(row=>row,_=>"Excluded by the reviewed SourceRewardV1 base policy");
                directBindings.Add((type,phase.StageIndex),new(phase.StageIndex,source.Source.RuleEntrySha256,
                    phase.SemanticsEvidence,phase.CountScope,pools,excluded));
            }
        }
        var direct=new LocalRaidSourceRewardCatalog(provider,resources,stages,rewardGifts,
            directResets.ToImmutable(),directBindings.ToImmutable(),unlimitedChallenges:true);
        Check.Equal(6,direct.Prepare());
        foreach(byte type in new byte[]{0,1,2,3,6,7})
        {
            var boundedSource=rewards.Get(type);var unlimitedSource=unlimited.Get(type);
            Check.Equal(boundedSource.Identity,unlimitedSource.Identity);
            Check.True(!boundedSource.Reset.UnlimitedChallenges&&unlimitedSource.Reset.UnlimitedChallenges);
            Check.Equal(boundedSource.Reset,unlimitedSource.Reset with {UnlimitedChallenges=false});
            Check.Equal(boundedSource.DailyAccountEntryLimit,unlimitedSource.DailyAccountEntryLimit);
            Check.True(direct.Get(type).Reset.UnlimitedChallenges);
            Check.Equal(unlimitedSource.Reset,direct.Get(type).Reset);
            Check.Equal(unlimitedSource.Identity,direct.Get(type).Identity);
            Check.True(!directResets[type].UnlimitedChallenges);
        }
        Check.True(!rewards.SharedCurrencyPolicy.UnlimitedRewards&&unlimited.SharedCurrencyPolicy.UnlimitedRewards);
        Check.True(rewards.SharedCurrencyPolicy.Identity!=unlimited.SharedCurrencyPolicy.Identity);
        Check.Equal(rewards.SharedCurrencyPolicy,unlimited.SharedCurrencyPolicy with {UnlimitedRewards=false,Identity=rewards.SharedCurrencyPolicy.Identity});
        Check.Equal(unlimited.SharedCurrencyPolicy,direct.SharedCurrencyPolicy);
        var services=new LocalRaidSharedSourceServices(stages,layouts,
            program=>ReferenceEquals(program,siroco)?forms:null,program=>ReferenceEquals(program,siroco)?gates:null,
            ozmaNative:program=>ReferenceEquals(program,ozma)?native:null,
            ozmaPersonal:program=>ReferenceEquals(program,ozma)?personal:null);
        Check.Equal(StageRuntimeKernel.SourceIdentity(siroco),forms.SourceIdentity);
        Check.Equal(forms.SourceIdentity,gates.SourceIdentity);
        Check.Equal(StageRuntimeKernel.SourceIdentity(ozma),native.SourceIdentity);
        Check.Equal(native.SourceIdentity,personal.SourceIdentity);
        Check.True(ReferenceEquals(personal,services.GetPersonalBindings(ozma)));
        Check.True(services.GetPersonalBindings(siroco) is null);
        Check.True(native.Candidates.Select(symbol=>symbol.Key).SequenceEqual(new[]{246,247,248}));
        foreach(var bound in gates.Bindings)
        {
            var source=layouts.Layouts.Single(row=>row.RaidType==6&&row.Stage==0&&row.Dungeon==(uint)bound.Dungeon.Value);
            Check.True(ReferenceEquals(source.PreparedLayout,bound.Prepared.Layout));
            Check.Equal(source.SourceHash,bound.Prepared.SourceHash);
        }
        int supported=0;
        foreach(var row in layouts.Layouts)
        {
            var program=services.GetProgram(row.RaidType);
            Check.True(ReferenceEquals(program,stages.Programs.Single(value=>value.RaidType==row.RaidType)));
            Check.Equal(archive,program.Source.Archive!);
            Check.Equal(resources.Definitions.Single(value=>value.Type==row.RaidType).Dungeons.Single(value=>value.Id==row.Dungeon).Hash,row.EntrySha256);
            var prepared=services.GetDungeon(row.RaidType,row.Stage,row.Dungeon);
            Check.True(ReferenceEquals(row.PreparedLayout,prepared.Layout));
            Check.Equal(row.SourceHash,prepared.SourceHash);Check.Equal(row.CoinLimit,prepared.CoinLimit);
            Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.Enter,program,prepared),$"Actual shared dungeon unsupported: {row.RaidType}/{row.Stage}/{row.Dungeon}");
            if(row.DynamicBoss is {} dynamicBoss)
            {
                Check.True(dynamicBoss.Coordinates.Length>1);
                Check.Equal(dynamicBoss.Coordinates.Length,row.LocalPlacements.Length);
                Check.Equal(dynamicBoss.Coordinates.Length,prepared.Variants.Length);
                Check.Equal(dynamicBoss.Coordinates.Length,prepared.Variants.Select(v=>v.Layout.ResourceHash).Distinct().Count());
                for(int idx=0;idx<dynamicBoss.Coordinates.Length;idx++)
                {
                    var coord=dynamicBoss.Coordinates[idx];
                    var bySeed=services.GetDungeon(row.RaidType,row.Stage,row.Dungeon,(uint)idx);
                    var byWrappedSeed=services.GetDungeon(row.RaidType,row.Stage,row.Dungeon,checked((uint)(idx+dynamicBoss.Coordinates.Length)));
                    Check.Equal(bySeed,byWrappedSeed);
                    Check.Equal(row.LocalPlacements[idx].SourceHash,bySeed.SourceHash);
                    Check.True(ReferenceEquals(row.LocalPlacements[idx].Definition,bySeed.Layout));
                    Check.Equal(coord.RawA,bySeed.Layout.Start.X);Check.Equal(coord.RawB,bySeed.Layout.Start.Y);
                    Check.Equal(coord.RawC,bySeed.Layout.BossX);Check.Equal(coord.RawD,bySeed.Layout.BossY);
                    Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.Enter,program,bySeed));
                }
            }
            else Check.True(prepared.Variants.IsDefaultOrEmpty);
            var other=stages.Programs.First(value=>value.RaidType!=row.RaidType);
            Check.True(!services.Supports(LocalRaidSharedRuntimeEventKind.Enter,other,prepared));
            if(row.RaidType==7&&row.Stage==1&&row.Dungeon is 100000610 or 100000611 or 100000612)
            {
                Check.True(native.Matches(prepared));
                Check.True(!native.Matches(prepared with {SourceHash=new('0',64)}));
            }
            supported++;
        }
        Check.Equal(121,supported);
        var sessions=Enumerable.Range(0,4).Select(_=>new GameSession(4,new ActualSharedSourceIdle())).ToArray();
        try
        {
            var summaries=new List<object>();
            foreach(var program in stages.Programs.OrderBy(value=>value.RaidType))
            {
                byte channel=program.RaidType switch {0=>23,1=>32,2=>45,3=>50,6=>67,_=>76};
                var identities=sessions.Select((session,index)=>new LocalPlayerIdentity(session,"synthetic-resource-member-"+index,
                    session.Id,1,checked((ushort)(23+index)),1,channel,channel,1)).ToImmutableArray();
                var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),program.RaidType,0,1,StageRuntimeKernel.SourceIdentity(program));
                var utc=new DateTimeOffset(2026,11,13,0,0,0,TimeSpan.Zero);
                var initial=LocalRaidInitialization.Prepare(program,scope,identities.Select(value=>value.Uid).ToImmutableArray(),Guid.NewGuid(),100,utc,10,123);
                var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.Activation,program,
                    initial.Before,initial.Mechanics,null,null,null,identities[0],null,initial.Image.EvidenceId,100,utc,10);
                Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.Activation,program,null));
                // Exact production concrete registry, not a coverage-only stub.
                var planner=services.CreatePlanner(context);
                var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,10),
                    [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                var preflight=StageRuntimeKernel.Preflight(program,dependencies);
                Check.True(preflight.Ready,"Actual shared source preflight rejected raid "+program.RaidType+": "+JsonSerializer.Serialize(preflight));
                var plan=new StageRuntimeKernel().Plan(program,initial.Before,
                    new(scope,0,100,context.EvidenceId,initial.Activation(planner)),dependencies);
                Check.True(plan.OrderedRequests.Length>0);
                Check.True(plan.OrderedRequests.All(services.Consumes),"Actual activation contains an unconsumed request");
                var mechanics=planner.Materialize(plan,dependencies);
                var materialized=services.MaterializeExternal(context,plan,mechanics);
                Check.Equal(scope,materialized.Stage.Scope);Check.Equal(LocalRaidSharedRuntimePhase.Running,materialized.Phase);
                Check.True(materialized.Runs.IsEmpty);Check.True(!materialized.Stage.Cleared);
                Check.True(materialized.Mechanics.Members.SequenceEqual(initial.Image.Members));
                Check.Equal(scope,materialized.Mechanics.SharedSource!.Scope);
                Check.True(materialized.Stage.Version>0);
                Check.True(initial.Before.Version==0&&initial.Before.Symbols.IsEmpty&&initial.Before.Timers.IsEmpty);
                var foreign=stages.Programs.First(value=>value.RaidType!=program.RaidType);
                Check.Throws<StageRuntimeException>(()=>services.CreatePlanner(context with
                    {Stage=initial.Before with {Scope=scope with {SourceIdentity=StageRuntimeKernel.SourceIdentity(foreign)}}}));
                if(program.RaidType==7)ActualPersonalVictimProducts(services,personal,program,identities);
                string draw=ActualRewardProductDraw(rewards,resources.Definitions.Single(value=>value.Type==program.RaidType),
                    program,initial.Image,materialized,identities);
                summaries.Add(new {Raid=program.RaidType,Source=scope.SourceIdentity,Layouts=layouts.Layouts.Count(row=>row.RaidType==program.RaidType),
                    Requests=plan.OrderedRequests.Length,Effects=materialized.Effects.Length,Reward=draw});
            }
            Console.WriteLine("Actual shared source product composition (synthetic owner/draw inputs; no gameplay/UI observation): "+JsonSerializer.Serialize(summaries));
        }
        finally {foreach(var session in sessions)await session.DisposeAsync();}
        return layouts;
    }
    private static void ActualPersonalVictimProducts(LocalRaidSharedSourceServices services,LocalRaidSharedOzmaPersonalBindings binding,
        StageProgram program,ImmutableArray<LocalPlayerIdentity> identities)
    {
        var prepared=services.GetDungeon(7,1,100000610);var room=prepared.Layout.Start;
        var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,identities[0],Guid.NewGuid(),prepared,123,402,403,
            LocalDungeonPhase.Ready,room,1,true,false,identities.Select((identity,slot)=>new LocalRaidSharedRunMember(identity,(byte)slot,LocalRaidSharedMemberLife.Ready)).ToImmutableArray(),[],[]);
        var sanity=OzmaSanityDefinition.Freeze(program);
        foreach(var (kind,tag) in new[]{(LocalRaidSharedPersonalSceneKind.NormalEgo,"EGO IN VICTIM MONSTER INDEX"),
            (LocalRaidSharedPersonalSceneKind.SpecialEgo,"SPECIAL EGO IN VICTIM MONSTER INDEX")})
            for(byte slot=0;slot<4;slot++)
            {
                var actual=binding.Get(run,kind,slot);var victim=actual.Victim!;
                Check.True(ReferenceEquals(prepared.Layout,actual.Prepared.Layout));Check.Equal(prepared.SourceHash,actual.Prepared.SourceHash);
                Check.Equal(checked((uint)sanity.Fields[tag][0]),victim.Code);
                Check.True(victim.Level>0&&victim.BlocksRoom&&!victim.Dummy&&victim.AiScriptIndex is null);
                Check.Equal(10000U,victim.NativeSpawnIndex!.Value);
                Check.True(LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(prepared.Layout)).Contains(actual.BaseRoom));
            }
        Check.True(binding.Get(run,LocalRaidSharedPersonalSceneKind.Counter,0).Victim is null);
        Check.Throws<InvalidDataException>(()=>binding.Get(run with {Prepared=prepared with {SourceHash=new('0',64)}},LocalRaidSharedPersonalSceneKind.NormalEgo,0));
    }
    private static string ActualRewardProductDraw(LocalRaidSourceRewardCatalog catalog,LocalRaidResourceCatalog.Definition raidSource,
        StageProgram program,LocalRaidInitializationImage image,LocalRaidSharedSourceMaterialization initialized,
        ImmutableArray<LocalPlayerIdentity> identities)
    {
        var source=catalog.Get(program.RaidType);Check.Equal(program.Source,source.Source);
        Check.True(source.UnavailableReason is null,"The reviewed ordinary source must support actual rewards: "+source.UnavailableReason);
        Check.Equal(raidSource.WeeklyClearCount,source.Reset.WeeklyClearLimit);
        Check.True(source.Phases.Select(phase=>phase.StageIndex).SequenceEqual(program.Stages.Select(phase=>phase.WireIndex)));
        // A draw-only synthetic completion envelope exercises the public source
        // reward consumer; it is never an admission or a source-clear proof.
        var raid=new LocalSharedRaid(image.Scope.RaidId,1,identities[0].ChannelId,identities[0].ChannelType,program.RaidType,
            LocalRaidPhase.Running,[],7,raidSource.Hash,1,identities[0],identities.Select(identity=>new LocalSharedRaidMember(identity,
                "Synthetic",0,1,100,1,0,Guid.Empty,1)).ToImmutableArray());
        var lobby=new LocalRaidLobbyDefinition(program.RaidType,identities[0].ChannelType,100,1,
            new(checked((ushort)raidSource.WaitingTown),1,0,0,5),new(checked((ushort)raidSource.WaitingTown),2,0,0,5),1,1,1,raidSource.MaximumMembers,false,false,raidSource.Hash);
        var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),raid,[],lobby,program,image,initialized.Stage,initialized.Mechanics);
        var marker=new LocalRaidSharedAdmissionReceipt("synthetic-draw-only","synthetic-draw-only",image.Scope,1,image.Identity,
            "not-a-committed-admission",new('A',64),[],"synthetic-draw-only");
        int draws=0;
        foreach(var phase in source.Phases)
        {
            var scope=image.Scope with {StageIndex=phase.StageIndex,PhaseGeneration=phase.StageIndex+1};
            var stage=StageRuntimeKernel.Create(program,scope) with {Version=1,Cleared=true};
            var counts=LocalRaidSharedParticipation.Empty with {PhaseClears=source.Phases.Where(value=>value.StageIndex<=phase.StageIndex)
                .ToImmutableDictionary(value=>value.StageIndex,value=>identities.ToImmutableDictionary(identity=>identity.Uid,_=>checked((uint)Math.Max(1,value.MinimumClears))))};
            var runtime=new LocalRaidSharedRuntime(raid.RaidId,1,2,LocalRaidSharedRuntimePhase.Ended,reservation,stage,
                new(scope,image.Members),new(image.TimestampFrequency,image.ClockTick,image.ActivatedAtUtc,image.OwnerSeed),marker,
                ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,[],[],1)
                {CompletedPhases=ImmutableDictionary<byte,LocalRaidSharedPhaseCompletion>.Empty.Add(phase.StageIndex,
                    new(stage,counts,2,new('B',64),image.ActivatedAtUtc.AddMinutes(1)))};
            var request=new LocalRaidRewardCompletionRequest(runtime,phase.StageIndex);
            var completion=LocalRaidRewardRules.Complete(request,catalog);LocalRaidRewardRules.Validate(completion);
            Check.Equal(identities.Length,completion.Members.Length);
            Check.True(completion.Members.All(member=>member.Eligible==phase.HasRewards));
            if(phase.HasRewards)
            {
                Check.True(completion.Members.All(member=>member.Reward.SourceBoosters.Length==phase.Pools.Length));
                Check.True(completion.Members.All(member=>!member.Reward.Grants.IsEmpty||member.Reward.Wallet!=new LocalWalletChange()));
                draws++;
            }
            else Check.True(completion.Members.All(member=>member.Reward.Grants.IsEmpty&&member.Reward.Wallet==new LocalWalletChange()));
            Check.Equal(completion.Manifest,LocalRaidRewardRules.Complete(request,catalog).Manifest);
        }
        if(source.UnavailableReason is {} reason)return "blocked: "+reason;
        Check.True(draws>0,"Actual source advertised availability without any drawable base reward phase");
        return "drawn "+draws+" source reward phases";
    }
    private sealed class ActualSharedSourceIdle:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("ActualSharedSourceIdle"));
    }
}
