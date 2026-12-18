using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class Level100CapsuleTests
{
    private static readonly string Hash=new('A',64);
    private const ulong TargetExperience=9_801_000_000UL;
    private static readonly Progression ProgressionCatalog=new();
    private static readonly Skills SkillCatalog=new();
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 capsule U64 exact target retains paid skills branch stage quests and adds only future level SP TP",Rules);
        yield return("Level100 capsule SQLite debit progression replay replacement owner and level100 refusal share one commit",Lifecycle);
        yield return("Level100 capsule qualification cancellation discarded preparation and SQL rollback preserve all prior facts",Rejections);
        yield return("Level100 capsule uncertain COMMIT retires owner and restores only actual persisted growth and source count",UnknownCommit);
        yield return("Level capsule family four U64 targets grant only reached skills SP TP and preserve branch and quests",FamilyTargets);
        yield return("Level capsule family actual source selection quick slot shared cooldown lifetime and old DPL deadline are independent",FamilyLifecycle);
    }

    private static LocalCharacter Character(byte level,byte grow=0x21)=>new(1,0,"CAPSULE",0,level,1,0,
        new(ImmutableDictionary<string,long>.Empty.Add("sentinel",77)),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([new(10,3,8)],new(0,17,3,grow,100,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,2)},true){DuelSkills=new([new(10,1,12)],57,7)}};
    private static Task Rules()
    {
        foreach(byte level in new byte[]{1,85,99})
        {
            var before=Character(level);var after=LocalLevel100CapsuleRules.Use(before,ProgressionCatalog,SkillCatalog);
            Check.Equal((byte)100,after.Level);Check.Equal(TargetExperience,after.Gameplay.Progression.Experience);
            Check.Equal((ushort)(17+(100-level)*2),after.Gameplay.Progression.Sp);
            Check.Equal((ushort)(57+(100-level)*2),after.Gameplay.DuelSkills!.Sp);
            Check.Equal((ushort)(7+Enumerable.Range(level+1,100-level).Count(n=>n>=50)),after.Gameplay.DuelSkills.Tp);
            Check.Equal(new LocalLearnedSkill(10,1,12),after.Gameplay.DuelSkills.Skills.Single(s=>s.Id==10));
            Check.Equal((byte)1,after.Gameplay.DuelSkills.Skills.Single(s=>s.Id==20).Level);
            Check.Equal((ushort)(3+Enumerable.Range(level+1,100-level).Count(n=>n>=50)),after.Gameplay.Progression.Tp);
            Check.Equal((byte)0x21,after.Gameplay.Progression.GrowType);Check.Equal(before.Gameplay.Quests,after.Gameplay.Quests);
            Check.Equal(new LocalLearnedSkill(10,3,8),after.Gameplay.Skills.Single(s=>s.Id==10));
            Check.Equal((byte)1,after.Gameplay.Skills.Single(s=>s.Id==20).Level);Check.Equal(77L,after.Stats.Get("sentinel"));
            Check.Equal(1100L,after.Stats.Get("hp_max"));Check.Equal(before.Gameplay.Progression.Hp,after.Gameplay.Progression.Hp);
            Check.Equal((ulong)0,before.Gameplay.Progression.Experience);Check.Equal(level,before.Level);
        }
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(1,0),ProgressionCatalog,SkillCatalog));
        var novice=Character(1,0);var selected=LocalLevel100CapsuleRules.Use(novice,1,ProgressionCatalog,SkillCatalog);
        Check.Equal((byte)100,selected.Level);Check.Equal((byte)1,selected.Gameplay.Progression.GrowType);
        Check.Equal(novice.Gameplay.Quests,selected.Gameplay.Quests);Check.Equal(TargetExperience,selected.Gameplay.Progression.Experience);
        Check.Equal(new LocalLearnedSkill(10,3,8),selected.Gameplay.Skills.Single(s=>s.Id==10));Check.True(selected.Gameplay.Skills.Any(s=>s.Id==20));
        foreach(uint invalid in new uint[]{0,2,6,uint.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(novice,invalid,ProgressionCatalog,SkillCatalog));
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(85),1,ProgressionCatalog,SkillCatalog));
        foreach(byte job in new byte[]{9,10})
        {
            var special=Character(85,0x20) with {Job=job};var basic=LocalLevel100CapsuleRules.Use(special,ProgressionCatalog,SkillCatalog);
            Check.Equal(job,basic.Job);Check.Equal((byte)100,basic.Level);Check.Equal((byte)0x20,basic.Gameplay.Progression.GrowType);
            Check.Equal(TargetExperience,basic.Gameplay.Progression.Experience);Check.True(basic.Gameplay.Skills.Any(s=>s.Id==20));
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(special,1,ProgressionCatalog,SkillCatalog));
        }
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(100),ProgressionCatalog,SkillCatalog));
        var excess=Character(99);excess=excess with {Gameplay=excess.Gameplay with {Progression=excess.Gameplay.Progression with {Experience=TargetExperience+1}}};
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(excess,ProgressionCatalog,SkillCatalog));
        var overflow=Character(99);overflow=overflow with {Gameplay=overflow.Gameplay with {Progression=overflow.Gameplay.Progression with {Sp=ushort.MaxValue}}};
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(overflow,ProgressionCatalog,SkillCatalog));
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(99),new Progression{InvalidThresholds=true},SkillCatalog));
        return Task.CompletedTask;
    }
    private sealed class Progression:ILocalProgressionCatalog
    {
        public bool InvalidThresholds;
        public long ThresholdForNext(byte level)=>InvalidThresholds?1:checked((long)level*level*1_000_000);
        public ushort SkillPointsAtLevel(byte level)=>2;
        public ushort TraitPointsAtLevel(byte level)=>(ushort)(level>=50?1:0);
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved with {Values=saved.Values.SetItem("hp_max",1000+level)};
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public LocalSkillDefinition? Get(byte job,ushort id)=>(job is 0 or 9 or 10)&&(id is 10 or 20)
            ?new(id,id==10,1,0,[20],[],[],[],[],[20],[],id==20?(byte)1:(byte)0,"SYNTHETIC"):null;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>level==100&&((growType&15)==1||job is 9 or 10)?[new(20,1)]:[];
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>true;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private enum Fault {None,Before,After}
    private sealed class FaultStore(SqliteStateStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals;public IOException Cause {get;}=new("Synthetic uncertain capsule COMMIT");
        public LocalAssetsSnapshot? ReadOverride;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>
            ReadOverride is {} saved?Task.FromResult(saved):actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(fault==Fault.Before)throw owner.Cause;actual.Commit();if(fault==Fault.After)throw owner.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required FaultStore Store;
        public required LocalLevel100CapsuleDefinition Definition;
        public Dictionary<uint,LocalLevel100CapsuleDefinition>? Definitions;
        public long Now=1_000_000;
        public LocalLevel100CapsuleReplay? Replay;
        public LocalLevel100CapsuleCommand Request=>new(LocalItemRules.All(F.Assets)
            .Single(i=>i.Template.TemplateId==LocalLevel100CapsuleRules.TemplateId).Slot,0,0,Definition.NativeAction,0,0,321);
        public ICommandExecutor Executor=>Definitions is {} definitions
            ?new LocalLevel100CapsuleExecutor(Store,id=>definitions.GetValueOrDefault(id),SkillCatalog,ProgressionCatalog,new Towns(),F.Executor(),()=>Now)
            :new LocalLevel100CapsuleExecutor(Store,()=>Definition,SkillCatalog,ProgressionCatalog,new Towns(),F.Executor(),()=>Now);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);return Replay is null?context:context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalLevel100CapsuleReplay),Replay)}};
        }
        public uint SourceCount=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==LocalLevel100CapsuleRules.TemplateId).Aggregate(0u,(n,i)=>n+i.Count);
        public async Task<LocalItemAsset> Grant(LocalLevel100CapsuleDefinition definition)
        {
            Definitions??=new(){{Definition.Template.TemplateId,Definition}};Definitions.Add(definition.Template.TemplateId,definition);
            var grant=LocalGiftBoxRules.Grant(definition.Template,2,DateTimeOffset.FromUnixTimeMilliseconds(Now));
            var next=LocalAssetsRules.PlanGrant(F.Account,F.Assets,grant);
            using(var write=await F.Store.PrepareGameplayChangeAsync(F.Account,F.Assets,F.Account.Selected!,next,default))
            {write.Commit();F.Account=write.ProposedAccount;F.Assets=write.ProposedAssets;}
            return LocalItemRules.All(F.Assets).Single(i=>i.Template.TemplateId==definition.Template.TemplateId);
        }
        public async Task<LocalLevel100CapsuleOutcome> Apply(LocalLevel100CapsuleStatus expected,LocalLevel100CapsuleCommand? request=null)
        {
            var effect=await Executor.ExecuteAsync(request??Request,Context(),default);using var prepared=effect.Prepared;
            var published=prepared is null?effect:prepared.Commit()??prepared.Success;var result=(LocalLevel100CapsuleOutcome)published.Outcome!;
            Check.True(expected==result.Result,$"Expected {expected}, got {result.Result}: {result.Reason}");
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalLevel100CapsuleReplay r:Replay=r;break;}
            return result;
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(assets,await F.Store.ReadAssetsAsync(F.Account,default)));}
        public static async Task<Fixture> Create(Guid? owner=null,byte grow=0x21)
        {
            var f=await QuestCinematicTests.Fixture.Create("capsule",owner);
            var c=f.Account.Selected!;await f.Save(c with {Gameplay=c.Gameplay with {Skills=[new(10,3,8)],DuelSkills=new([new(10,1,12)],57,7),Progression=c.Gameplay.Progression with {GrowType=grow,Sp=17,Tp=3}}});
            var template=new LocalItemTemplate(LocalLevel100CapsuleRules.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,2,new(0,0)));
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return new(){F=f,Store=new(f.Store),Definition=new(template,LocalLevel100CapsuleRules.NativeAction,100,1000,["seria room"])};
        }
    }

    private static Task FamilyTargets()
    {
        foreach(byte target in new byte[]{85,95,96,100})
        foreach(byte level in new byte[]{1,(byte)(target-1)})
        {
            var before=Character(level);var after=LocalLevel100CapsuleRules.Use(before,target,0,ProgressionCatalog,SkillCatalog);
            Check.Equal(target,after.Level);Check.Equal((ulong)(target-1)*(ulong)(target-1)*1_000_000,after.Gameplay.Progression.Experience);
            Check.Equal((ushort)(17+(target-level)*2),after.Gameplay.Progression.Sp);
            Check.Equal((ushort)(57+(target-level)*2),after.Gameplay.DuelSkills!.Sp);
            Check.Equal((ushort)(3+Enumerable.Range(level+1,target-level).Count(n=>n>=50)),after.Gameplay.Progression.Tp);
            Check.Equal(1000L+target,after.Stats.Get("hp_max"));Check.Equal((byte)0x21,after.Gameplay.Progression.GrowType);
            Check.Equal(before.Gameplay.Quests,after.Gameplay.Quests);Check.Equal(new LocalLearnedSkill(10,3,8),after.Gameplay.Skills.Single(s=>s.Id==10));
            Check.Equal(target==100,after.Gameplay.Skills.Any(s=>s.Id==20));
            var novice=LocalLevel100CapsuleRules.Use(Character(level,0),target,1,ProgressionCatalog,SkillCatalog);
            Check.Equal(target,novice.Level);Check.Equal((byte)1,novice.Gameplay.Progression.GrowType);
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(target),target,0,ProgressionCatalog,SkillCatalog));
        }
        foreach(byte target in new byte[]{0,1,101,255})
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(1),target,0,ProgressionCatalog,SkillCatalog));
        return Task.CompletedTask;
    }

    private static async Task FamilyLifecycle()
    {
        var f=await Fixture.Create();var original=f.F.Account.Selected!;
        await f.F.Save(original with {Gameplay=original.Gameplay with {Level100CapsuleCooldownUntilMilliseconds=f.Now+50_000}});
        LocalLevel100CapsuleDefinition Definition(uint id,byte target)=>new(
            new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash){PvfGiftItem=true},193,target,1000,["seria room"])
            {MaximumLevel=(byte)(target-1),CooldownGroup=0};
        var first=await f.Grant(Definition(990001,85));var second=await f.Grant(Definition(990002,95));
        // Acquisition metadata does not prohibit placement in the ordinary quick positions.
        Check.True(LocalItemQuickSlots.Eligible(first.Template));
        var quick=LocalAssetsRules.Plan(f.F.Account,f.F.Assets,ItemQuickSlotsTests.Move(8,first.Slot,first.Template.TemplateId)).Next;
        Check.True(LocalItemRules.Same(first with {Slot=8},LocalItemRules.All(quick).Single(r=>r.InstanceId==first.InstanceId)));
        var use=f.Request with {Slot=first.Slot};await f.Apply(LocalLevel100CapsuleStatus.Used,use);
        Check.Equal((byte)85,f.F.Account.Selected!.Level);Check.Equal(7_056_000_000UL,f.F.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(1u,LocalItemRules.All(f.F.Assets).Single(i=>i.InstanceId==first.InstanceId).Count);Check.Equal(2u,f.SourceCount);
        Check.Equal(1_001_000L,f.F.Account.Selected.Gameplay.PotionCooldowns["group:0"]);
        Check.Equal(1_050_000L,f.F.Account.Selected.Gameplay.Level100CapsuleCooldownUntilMilliseconds);
        string facts=f.F.Facts();var saved=f.F.Assets;var next=f.Request with {Slot=second.Slot,Sequence=322};
        await f.Apply(LocalLevel100CapsuleStatus.Rejected,next);await f.Unchanged(facts,saved);
        f.Now=1_001_000;await f.Apply(LocalLevel100CapsuleStatus.Used,next);Check.Equal((byte)95,f.F.Account.Selected!.Level);
        Check.Equal(8_836_000_000UL,f.F.Account.Selected.Gameplay.Progression.Experience);
        Check.True(!f.F.Account.Selected.Gameplay.Skills.Any(s=>s.Id==20));Check.Equal(original.Gameplay.Quests,f.F.Account.Selected.Gameplay.Quests);
        facts=f.F.Facts();saved=f.F.Assets;await f.Apply(LocalLevel100CapsuleStatus.Replay,next);await f.Unchanged(facts,saved);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;Check.Equal((byte)95,f.F.Account.Selected!.Level);
        Check.Equal(1_002_000L,f.F.Account.Selected.Gameplay.PotionCooldowns["group:0"]);
        Check.Equal(1u,LocalItemRules.All(f.F.Assets).Single(i=>i.InstanceId==second.InstanceId).Count);

        var guarded=await Fixture.Create();guarded.Now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();var deadline=Definition(990003,85) with
            {Template=Definition(990003,85).Template with {RelativeLifetimeSeconds=1296000},CooldownMilliseconds=0};
        long expires=guarded.Now/1000+deadline.Template.RelativeLifetimeSeconds;
        var timed=await guarded.Grant(deadline);var request=guarded.Request with {Slot=timed.Slot};
        Check.Equal(expires,timed.Attributes.ExpiresAt!.Value);
        Check.Equal(checked((int)expires),BinaryPrimitives.ReadInt32LittleEndian(timed.Raw119.AsSpan(56,4)));
        Check.True(LocalItemRules.OrdinaryNew(timed));
        facts=guarded.F.Facts();saved=guarded.F.Assets;
        foreach(var invalid in new[]{timed with {Attributes=timed.Attributes with {ExpiresAt=null}},timed with {Slot=2},timed with {Slot=120}})
        {
            guarded.Store.ReadOverride=LocalItemRules.WithItems(saved,LocalItemRules.All(saved).Select(i=>i.InstanceId==timed.InstanceId?invalid:i))
                with {BagExpansion=0};
            await guarded.Apply(LocalLevel100CapsuleStatus.Rejected,request with {Slot=invalid.Slot});await guarded.Unchanged(facts,saved);
        }
        guarded.Store.ReadOverride=null;guarded.Now=checked(expires*1000);
        await guarded.Apply(LocalLevel100CapsuleStatus.Rejected,request);await guarded.Unchanged(facts,saved);
        guarded.Now=checked(expires*1000-1);await guarded.Apply(LocalLevel100CapsuleStatus.Used,request);
        var remaining=LocalItemRules.All(guarded.F.Assets).Single(i=>i.InstanceId==timed.InstanceId);
        Check.Equal(expires,remaining.Attributes.ExpiresAt!.Value);
        Check.Equal(checked((int)expires),BinaryPrimitives.ReadInt32LittleEndian(remaining.Raw119.AsSpan(56,4)));
        var wrongJob=await Fixture.Create();var restricted=Definition(990004,96) with
            {Template=Definition(990004,96).Template with {MinimumLevel=50,UsableJobs=1<<5}};
        var restrictedSource=await wrongJob.Grant(restricted);
        await wrongJob.F.Save(wrongJob.F.Account.Selected! with {Level=50});facts=wrongJob.F.Facts();saved=wrongJob.F.Assets;
        await wrongJob.Apply(LocalLevel100CapsuleStatus.Rejected,wrongJob.Request with {Slot=restrictedSource.Slot});await wrongJob.Unchanged(facts,saved);
    }

    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var original=f.F.Account.Selected!;long gold=f.F.Assets.Gold;var stale=f.Context();
        await f.Apply(LocalLevel100CapsuleStatus.Used);Check.Equal(1u,f.SourceCount);
        var c=f.F.Account.Selected!;Check.Equal((byte)100,c.Level);Check.Equal(TargetExperience,c.Gameplay.Progression.Experience);
        Check.Equal((ushort)173,c.Gameplay.Progression.Sp);Check.Equal((ushort)54,c.Gameplay.Progression.Tp);
        Check.Equal((ushort)213,c.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)58,c.Gameplay.DuelSkills.Tp);
        Check.Equal(new LocalLearnedSkill(10,1,12),c.Gameplay.DuelSkills.Skills.Single(s=>s.Id==10));
        Check.Equal((byte)0x21,c.Gameplay.Progression.GrowType);Check.Equal(original.Gameplay.Quests,c.Gameplay.Quests);
        Check.Equal(new LocalLearnedSkill(10,3,8),c.Gameplay.Skills.Single(s=>s.Id==10));Check.True(c.Gameplay.Skills.Any(s=>s.Id==20));
        Check.Equal(gold,f.F.Assets.Gold);Check.Equal(1,f.F.Assets.Receipts.Count);Check.Equal(original.Revision+1,c.Revision);
        string committed=f.F.Facts();var assets=f.F.Assets;
        await f.Apply(LocalLevel100CapsuleStatus.Replay);await f.Unchanged(committed,assets);
        await f.Apply(LocalLevel100CapsuleStatus.Rejected,f.Request with {Sequence=322});await f.Unchanged(committed,assets);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        Check.Equal((byte)100,f.F.Account.Selected!.Level);Check.Equal(1u,f.SourceCount);Check.Equal(1,f.F.Assets.Receipts.Count);
        var old=await f.Executor.ExecuteAsync(f.Request,stale,default);Check.Equal(LocalLevel100CapsuleStatus.LeaseLost,((LocalLevel100CapsuleOutcome)old.Outcome!).Result);
        await f.Apply(LocalLevel100CapsuleStatus.Rejected);Check.Equal(1u,f.SourceCount);

        var choice=await Fixture.Create(grow:0);string novice=choice.F.Facts();var noviceAssets=choice.F.Assets;
        foreach(uint invalid in new uint[]{0,2,6,uint.MaxValue})
        {await choice.Apply(LocalLevel100CapsuleStatus.Rejected,choice.Request with {Argument0=invalid});await choice.Unchanged(novice,noviceAssets);}
        var request=choice.Request with {Argument0=1};
        choice.F.Sql("CREATE TRIGGER reject_capsule_choice BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'capsule choice rollback'); END");
        try{await choice.Apply(LocalLevel100CapsuleStatus.PersistenceFailure,request);await choice.Unchanged(novice,noviceAssets);}
        finally{choice.F.Sql("DROP TRIGGER reject_capsule_choice");}
        await choice.Apply(LocalLevel100CapsuleStatus.Used,request);
        Check.Equal((byte)100,choice.F.Account.Selected!.Level);Check.Equal((byte)1,choice.F.Account.Selected.Gameplay.Progression.GrowType);
        Check.Equal(1u,choice.SourceCount);Check.True(choice.F.Account.Selected.Gameplay.Skills.Any(s=>s.Id==20));
        committed=choice.F.Facts();assets=choice.F.Assets;
        await choice.Apply(LocalLevel100CapsuleStatus.Replay,request);await choice.Unchanged(committed,assets);
        await choice.Apply(LocalLevel100CapsuleStatus.Rejected,request with {Argument0=2});await choice.Unchanged(committed,assets);
    }
    private static async Task Rejections()
    {
        var f=await Fixture.Create();string original=f.F.Facts();var assets=f.F.Assets;
        foreach(var request in new[]{f.Request with {Action=1},f.Request with {Slot=66},f.Request with {List=1},f.Request with {Reserved=1},f.Request with {Argument0=1},f.Request with {Argument1=1}})
        {await f.Apply(LocalLevel100CapsuleStatus.Rejected,request);await f.Unchanged(original,assets);}
        var definition=f.Definition;
        foreach(var invalid in new[]{definition with {Template=definition.Template with {ResourceHash=new string('B',64)}},
            definition with {Template=definition.Template with {ResourceExpiration=999}},definition with {UsablePlaces=["village"]},definition with {TargetLevel=99}})
        {f.Definition=invalid;await f.Apply(LocalLevel100CapsuleStatus.Rejected);await f.Unchanged(original,assets);}
        f.Definition=definition;
        var phase=await f.Executor.ExecuteAsync(f.Request,f.Context(f.F.Account with {Phase=LocalEntryPhase.TownLoading}),default);
        Check.Equal(LocalLevel100CapsuleStatus.Rejected,((LocalLevel100CapsuleOutcome)phase.Outcome!).Result);
        foreach(string change in new[]{"'$.Locked',json('true')","'$.ExpiresAt',999"})
        {
            // Seed an existing locked/expired source only in this isolated DB;
            // normal gameplay is correctly unable to forge frozen attributes.
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,"+change+")");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);
            string saved=f.F.Facts();var before=f.F.Assets;await f.Apply(LocalLevel100CapsuleStatus.Rejected);await f.Unchanged(saved,before);
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',NULL)");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);
        }
        original=f.F.Facts();assets=f.F.Assets;
        using(var cancellation=new CancellationTokenSource())
        {cancellation.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(f.Request,f.Context(),cancellation.Token));}
        var discarded=await f.Executor.ExecuteAsync(f.Request,f.Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();await f.Unchanged(original,assets);
        f.F.Sql("CREATE TRIGGER reject_capsule BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'capsule rollback'); END");
        try{await f.Apply(LocalLevel100CapsuleStatus.PersistenceFailure);await f.Unchanged(original,assets);}
        finally{f.F.Sql("DROP TRIGGER reject_capsule");}
        await f.Apply(LocalLevel100CapsuleStatus.Used);Check.Equal(1u,f.SourceCount);
    }
    private sealed record BootOutcome(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticCapsuleBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>
            command is ObserveFrameCommand {Name:"SyntheticCapsuleBoot"}?ValueTask.FromResult(new CommandEffect("SyntheticCapsuleBoot",new BootOutcome(Fixture))):Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.Fixture=f;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticCapsuleBoot"));var before=f.F.Assets;f.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(f.Request);}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal((byte)22,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Level);
            Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);
            await f.F.Reconnect(Guid.NewGuid());bool committed=fault==Fault.After;
            Check.Equal(committed?1u:2u,f.SourceCount);Check.Equal(committed?(byte)100:(byte)22,f.F.Account.Selected!.Level);
            Check.Equal(committed?TargetExperience:0UL,f.F.Account.Selected.Gameplay.Progression.Experience);Check.Equal(committed?1:0,f.F.Assets.Receipts.Count);
            await f.Apply(committed?LocalLevel100CapsuleStatus.Rejected:LocalLevel100CapsuleStatus.Used);Check.Equal(1u,f.SourceCount);
        }
    }
}
