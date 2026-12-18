using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

/// <summary>Inspects the configured PVF without initializing gameplay, storage, listeners or client tools.</summary>
public static class RaidResourceCommand
{
    public static int Run(string[] args)
    {
        if(args.SequenceEqual(new[]{"--raid-resources","--help"},StringComparer.Ordinal))
        {
            Console.WriteLine("--raid-resources [--root <server directory>]  只读检查安徒恩、卢克、超时空漩涡、普雷、希洛克、奥兹玛资源，不启动服务或打开玩家库。");
            return 0;
        }
        string root=Directory.GetCurrentDirectory();bool operation=false,explicitRoot=false;
        for(int i=0;i<args.Length;i++)
        {
            if(args[i]=="--raid-resources"&&!operation){operation=true;continue;}
            if(args[i]=="--root"&&!explicitRoot&&i+1<args.Length&&!args[i+1].StartsWith("--",StringComparison.Ordinal))
            {root=Path.GetFullPath(args[++i]);explicitRoot=true;continue;}
            throw new ArgumentException("Supported arguments: --raid-resources [--root <server directory>]");
        }
        if(!operation)throw new ArgumentException("--raid-resources is required");
        using var config=EffectiveConfiguration.Load(root);
        string sourceHash;
        using(var source=File.OpenRead(config.PvfPath))sourceHash=Convert.ToHexString(SHA256.HashData(source));
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:sourceHash,stableSource:true,
            budgetPolicy:config.ResourceBudget);
        var catalog=new LocalRaidResourceCatalog(resources);catalog.Prepare();
        var stages=new LocalRaidStageCatalog(resources,catalog,new(sourceHash,new FileInfo(config.PvfPath).Length));stages.Prepare();
        var ship=PreyShipDefinition.Freeze(stages.Programs.Single(p=>p.RaidType==3));
        var preyTypes=PreyDungeonTypeBindings.Freeze(stages.Programs.Single(p=>p.RaidType==3));
        var preyAreas=PreyAreaSpawnDefinition.Freeze(stages.Programs.Single(p=>p.RaidType==3),preyTypes);
        var preyAreaPolicy=PreyAreaSpawnPolicy.LocalV1(System.Diagnostics.Stopwatch.Frequency,emptyAreaTypeRaw:0);
        var sanity=OzmaSanityDefinition.Freeze(stages.Programs.Single(p=>p.RaidType==7));
        var siroco=SirocoBossFormSourceAdapter.Prepare(resources,stages.Programs.Single(p=>p.RaidType==6),new(sourceHash,new FileInfo(config.PvfPath).Length));
        var layouts=new LocalRaidDungeonCatalog(resources,catalog,stages);layouts.Prepare();
        var gates=SirocoGateSourceAdapter.Prepare(resources,stages.Programs.Single(p=>p.RaidType==6),
            new(sourceHash,new FileInfo(config.PvfPath).Length),layouts);
        var lobbies=new LocalRaidLobbyCatalog(resources,catalog);lobbies.Prepare();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Outcome="RaidResourcesPrepared",GameplayAvailable=false,ClientUI="NOT_OBSERVED",
            LobbyProjectionPolicy="80px left of resource NPC, same Y, direction5; local policy, not recovered native arrival",
            Lobbies=lobbies.Lobbies,
            SirocoInitialForms=new {siroco.Identity,siroco.DummySource,SourceIdentity=siroco.Bindings.SourceIdentity,
                BindingIdentity=siroco.Bindings.Identity,siroco.Bindings.ProcSource,siroco.Bindings.Slots,siroco.Bindings.Forms,
                siroco.InitialBehaviors,siroco.ProcTextUtf8Sha256,siroco.ConsumedCharacters,
                UnexecutedSuffixCharacters=siroco.UnexecutedProcSuffix.Length,RuntimeAvailable=false},
            SirocoGateSources=new {gates.SourceIdentity,gates.Identity,gates.Revival,GateCount=gates.Bindings.Length,
                ActionCount=gates.Actions.Length,Bindings=gates.Bindings.Select(binding=>new {binding.Dungeon,binding.Kill,binding.ObjectSlot,
                    binding.Map,binding.MonsterOrdinal,binding.MonsterCode,binding.DungeonSource,binding.MapSource,binding.MonsterSource,binding.Actions}),
                ActorAuthority=false,RuntimeAvailable=false},
            PreyDungeonTypes=new {preyTypes.SourceIdentity,preyTypes.Identity,preyTypes.Entries,RuntimeAvailable=false},
            PreyAreaSpawnSources=new {preyAreas.SourceIdentity,preyAreas.Identity,preyAreas.Dungeons,preyAreas.Phase2Areas,
                Policy=preyAreaPolicy,RuntimeAvailable=false},
            PreyShipConfiguration=new {ship.SourceIdentity,ship.Identity,ship.Configuration.MaxHpRaw,
                ship.Configuration.HpDecreaseRaw,ship.Configuration.ArmorLevelHpBoundaryRaw,RuntimeAvailable=false},
            OzmaSanityConfiguration=new {sanity.SourceIdentity,sanity.Identity,sanity.Start,sanity.StartMax,sanity.LimitMax,
                RawFieldCount=sanity.Fields.Count,SourceActionCount=sanity.Actions.Values.Sum(rows=>rows.Length),
                RecoveryRaw=sanity.Fields["SANITY HEAL BUFF"],AlwaysRecoveryRaw=sanity.Fields["SANITY HEAL BUFF ALWAYS"],RuntimeAvailable=false},
            DungeonLayouts=layouts.Layouts.Select(layout=>new
            {
                layout.RaidType,layout.Stage,layout.Dungeon,layout.Path,layout.EntrySha256,layout.SourceHash,
                StaticLayoutAvailable=layout.StaticLayout is not null,StaticLayoutHash=layout.StaticLayout?.ResourceHash,
                BlockingBossCount=layout.StaticLayout?.Rooms.Where(room=>room.X==layout.StaticLayout.BossX&&room.Y==layout.StaticLayout.BossY)
                    .SelectMany(room=>room.Monsters).Count(monster=>monster.Type==3&&monster.BlocksRoom)??0,
                PreparedLayoutAvailable=layouts.TryGetOrdinary(layout.RaidType,layout.Stage,layout.Dungeon,out var ready),
                PreparedLayoutHash=ready?.Layout.ResourceHash,PreparedSourceHash=ready?.SourceHash,
                PreparedBlockingBossCount=ready?.Layout.Rooms.Where(room=>room.X==ready.Layout.BossX&&room.Y==ready.Layout.BossY)
                    .SelectMany(room=>room.Monsters).Count(monster=>monster.Type==3&&monster.BlocksRoom)??0,
                LocalPlacementPolicy=layout.LocalPlacement?.Policy,LocalPlacementRow=layout.LocalPlacement?.CoordinateRow,
                LocalPlacementRaw=layout.LocalPlacement?.Raw,LocalBossMonster=layout.LocalPlacement?.Monster,
                LocalBossEntrySha256=layout.LocalPlacement?.MonsterEntrySha256,
                ExistingType3Count=layout.LocalPlacement?.ExistingType3Count,
                ExistingBlockingType3Count=layout.LocalPlacement?.ExistingBlockingType3Count,
                Blocker=layout.PreparedLayout is null?"DynamicBossLayout":null,
                RandomBossMonster=layout.DynamicBoss?.Monster,RandomCoordinates=layout.DynamicBoss?.Coordinates.Length??0,
                RuntimeAvailable=false
            }),
            StagePrograms=stages.Programs.Select(program=>
            {
                // Source-bound clock conversion is an explicit local policy;
                // this command grants no domain effects or owner authority.
                var clock=LocalRaidClockUnits.LocalSeconds(program,System.Diagnostics.Stopwatch.Frequency);
                var preflight=StageRuntimeKernel.Preflight(program,new(null,clock,[]));
                return new
                {
                program.RaidType,Mode=program.Mode==LocalRaidMode.Normal?"Ordinary":program.Mode.ToString(),program.Source,
                StageCount=program.Stages.Length,DungeonCount=program.Stages.Sum(stage=>stage.Dungeons.Length),
                RuleCount=program.Stages.Sum(stage=>stage.Rules.Length),
                ActionCount=program.Stages.Sum(stage=>stage.Rules.Sum(rule=>rule.OrderedActions.Length)),
                PredicateOnlyRuleCount=program.Stages.Sum(stage=>stage.PurePredicateRuleOrdinals.Length),
                    RequiredMechanics=program.RequiredMechanics.Select(mechanic=>mechanic.ToString()).Order(),
                    ClockUnits=new {clock.SourceIdentity,clock.Identity,clock.TimestampFrequency,
                        Policy=LocalRaidClockUnits.PolicyIdentity,clock.TimerDeclarationCount,clock.DeferredDeclarationCount},
                    ExecutionCoverageReady=preflight.Ready,ExecutionMissing=preflight.Missing,
                    RuntimeAvailable=false
                };
            }),
            Source=new {Path=config.PvfPath,Bytes=new FileInfo(config.PvfPath).Length,Sha256=sourceHash},
            Raids=catalog.Definitions.Select(row=>new
            {
                row.Type,row.Name,row.Path,row.Hash,row.PhaseCount,row.MaximumMembers,row.MinimumMembers,
                row.WaitingTown,row.WaitingArea,row.WaitingNpcs,row.EntryCost,row.SingleEntryCost,row.HardEntryCost,
                row.PhaseSeconds,row.BreakSeconds,row.StartDelaySeconds,row.WeeklyClearCount,
                DungeonReferenceCount=row.DungeonReferences.Length,DungeonCount=row.Dungeons.Length,row.Dungeons
            })
        }));
        return 0;
    }
}
