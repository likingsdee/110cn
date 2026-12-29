using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic prepared metadata and complete synthetic bodies. These do not claim native observation or a committed admission.
internal static partial class RaidMechanicsTests
{
    public static IEnumerable<(string,Func<Task>)> TrustedTerminalCases()
    {
        yield return("Normal Siroco coffin accepts current 9999 offset and death in either order before timer",async()=>
        {
            await using var fixture=new TerminalFixture(LocalRaidMode.Normal);var input=fixture.Input(0x12345678,7777);
            var run=fixture.Run;var context=fixture.Context;var binding=fixture.Bindings;
            var form=binding.Forms.Single(f=>f.TypeValue==context.Stage.Symbols[221]);
            var qualifiedRun=new SirocoSharedHpRun(run.PartyId,run.RunId,run.RoomGeneration,run.Leader.Uid,
                [run.Leader.Uid],new((int)run.Prepared.Dungeon),0,0,form.TypeValue,binding.Identity,true){
                NativeController=new(run.ActorFirst,LocalRaidSirocoModeSource.Controller(LocalRaidMode.Normal),
                    run.Prepared.SourceHash,run.Prepared.Layout.ResourceHash,binding.ProcSource,form)};
            LocalRaidSharedPlanningContext WithDamage(int damage,SirocoSharedHpRun source,int aggregate=10000)
            {
                var symbols=context.Stage.Symbols.SetItem(226,aggregate).SetItem(227,damage);
                var hp=new SirocoSharedHpSnapshot(context.Stage.Scope,"synthetic","synthetic",2,[run.Leader.Uid],symbols,
                    ImmutableDictionary<int,SirocoSharedHpStream>.Empty.Add(227,new(0,source,1,damage)),1,new(0,0),
                    ImmutableDictionary<Guid,SirocoSharedHpReceipt>.Empty);
                return context with {Stage=context.Stage with {Symbols=symbols},Mechanics=context.Mechanics with {SirocoSharedHp=hp}};
            }
            var early=WithDamage(9998,qualifiedRun);
            fixture.Services.PreQualifyPendingSirocoTerminal(early,input);
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(early,input));
            var ready=WithDamage(9999,qualifiedRun);
            var proof=fixture.Services.QualifySirocoTerminal(ready,input);
            Check.Equal(LocalRaidSharedSirocoTerminalWitness.Policy,proof.PolicyIdentity);
            Check.Equal(10000,ready.Stage.Symbols[226]);
            Check.True(run.DeadActors.IsEmpty);
            _=fixture.Services.QualifySirocoTerminal(WithDamage(5999,qualifiedRun,6000),input);
            foreach(var stale in new[]{qualifiedRun with {RunId=Guid.NewGuid()},qualifiedRun with {RunVersion=run.RoomGeneration+1},
                qualifiedRun with {NativeController=null},qualifiedRun with {Active=false}})
                Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(WithDamage(9999,stale),input));
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(ready with {
                Stage=ready.Stage with {Symbols=ready.Stage.Symbols.SetItem(227,9998)}},input));
        });
        yield return("Hard Siroco native terminal follows its source clear rule and requires depleted or covered shared HP",async()=>
        {
            await using var fixture=new TerminalFixture(LocalRaidMode.Hard);var input=fixture.Input(0x12345678,7777);
            var run=fixture.Run;var context=fixture.Context;var binding=fixture.Bindings;
            var form=binding.Forms.Single(f=>f.TypeValue==context.Stage.Symbols[221]);
            // Zero-damage / missing shared HP window must be rejected (no full-HP fake clear).
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(context,input));
            var qualifiedRun=new SirocoSharedHpRun(run.PartyId,run.RunId,run.RoomGeneration,run.Leader.Uid,
                [run.Leader.Uid],new((int)run.Prepared.Dungeon),0,0,form.TypeValue,binding.Identity,true){
                NativeController=new(run.ActorFirst,LocalRaidSirocoModeSource.Controller(LocalRaidMode.Hard),
                    run.Prepared.SourceHash,run.Prepared.Layout.ResourceHash,binding.ProcSource,form)};
            LocalRaidSharedPlanningContext WithDamage(int damage,SirocoSharedHpRun source,int aggregate=10000)
            {
                var symbols=context.Stage.Symbols.SetItem(226,aggregate).SetItem(227,damage);
                var hp=new SirocoSharedHpSnapshot(context.Stage.Scope,"synthetic","synthetic",2,[run.Leader.Uid],symbols,
                    ImmutableDictionary<int,SirocoSharedHpStream>.Empty.Add(227,new(0,source,1,damage)),1,new(0,0),
                    ImmutableDictionary<Guid,SirocoSharedHpReceipt>.Empty);
                return context with {Stage=context.Stage with {Symbols=symbols},Mechanics=context.Mechanics with {SirocoSharedHp=hp}};
            }
            // Partial damage below remaining HP is rejected; pre-qualify accepts pending terminal.
            var partial=WithDamage(3000,qualifiedRun);
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(partial,input));
            fixture.Services.PreQualifyPendingSirocoTerminal(partial,input);
            // Full damage covering remaining HP qualifies with SourceDeclaredSirocoModeTerminalV1.
            var covered=WithDamage(10000,qualifiedRun);
            var proof=fixture.Services.QualifySirocoTerminal(covered,input);
            Check.Equal("SourceDeclaredSirocoModeTerminalV1",proof.PolicyIdentity);
            Check.Equal(LocalRaidSirocoModeSource.Controller(LocalRaidMode.Hard),fixture.Run.Room.Monsters.Single().Code);
            Check.True(fixture.Run.DeadActors.IsEmpty);Check.Equal(10000,covered.Stage.Symbols[226]);
            foreach(var bad in new[]{covered with {BeforeRun=fixture.Run with {Prepared=fixture.Run.Prepared with {Mode=LocalRaidMode.Normal}}},
                covered with {BeforeRun=fixture.Run with {Room=fixture.Run.Room with {MapId=100000862}}},
                covered with {BeforeRun=fixture.Run with {Room=fixture.Run.Room with {Monsters=[new(109011200,100,3)]}}}})
                Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(bad,input));
        });
        yield return("Guide Siroco terminal requires exhausted damage from the current form and room",async()=>
        {
            await using var fixture=new TerminalFixture(LocalRaidMode.Guide);
            var run=fixture.Run;
            var controller=fixture.Input(run.ActorFirst,run.Leader.Uid);
            var context=fixture.Context;
            var binding=fixture.Bindings;
            var form=binding.Forms.Single(f=>f.TypeValue==context.Stage.Symbols[221]);
            var qualifiedRun=new SirocoSharedHpRun(run.PartyId,run.RunId,run.RoomGeneration,run.Leader.Uid,
                [run.Leader.Uid],new((int)run.Prepared.Dungeon),0,0,form.TypeValue,binding.Identity,true){
                NativeController=new(run.ActorFirst,LocalRaidSirocoModeSource.Controller(LocalRaidMode.Guide),
                    run.Prepared.SourceHash,run.Prepared.Layout.ResourceHash,binding.ProcSource,form)};
            LocalRaidSharedPlanningContext WithDamage(int damage,SirocoSharedHpRun source,int aggregate=10000)
            {
                var symbols=context.Stage.Symbols.SetItem(226,aggregate).SetItem(227,damage);
                var hp=new SirocoSharedHpSnapshot(context.Stage.Scope,"synthetic","synthetic",1,[run.Leader.Uid],symbols,
                    ImmutableDictionary<int,SirocoSharedHpStream>.Empty.Add(227,new(0,source,1,damage)),1,new(0,0),
                    ImmutableDictionary<Guid,SirocoSharedHpReceipt>.Empty);
                return context with {Stage=context.Stage with {Symbols=symbols},Mechanics=context.Mechanics with {SirocoSharedHp=hp}};
            }
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(context,controller));
            var idle=WithDamage(0,qualifiedRun);
            var initialHp=idle.Mechanics.SirocoSharedHp!;
            idle=idle with {Mechanics=idle.Mechanics with {SirocoSharedHp=initialHp with {
                Streams=initialHp.Streams.SetItem(227,new(0))}}};
            fixture.Services.PreQualifyPendingSirocoTerminal(idle,controller);
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(idle,controller));
            Check.Throws<InvalidDataException>(()=>fixture.Services.PreQualifyPendingSirocoTerminal(idle,fixture.Input(0x12345678,run.Leader.Uid)));
            var pending=new LocalRaidSharedPendingSirocoTerminal(controller.Fence,run.Leader,controller,
                idle.Mechanics.SirocoForms!.Version,0);
            Check.True(pending.MatchesWindow(LocalRaidMode.Guide,idle.Mechanics));
            Check.True(!pending.MatchesWindow(LocalRaidMode.Guide,idle.Mechanics with {SirocoForms=idle.Mechanics.SirocoForms with {
                Version=idle.Mechanics.SirocoForms.Version+1}}));
            Check.True(!pending.MatchesWindow(LocalRaidMode.Guide,idle.Mechanics with {SirocoSharedHp=initialHp with {
                Streams=initialHp.Streams.SetItem(227,new(1))}}));
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(WithDamage(2000,qualifiedRun),controller));
            foreach(var stale in new[]{qualifiedRun with {RunVersion=run.RoomGeneration+1},qualifiedRun with {RunId=Guid.NewGuid()},
                qualifiedRun with {FormType=(form.TypeValue+1)%3},qualifiedRun with {NativeController=qualifiedRun.NativeController! with {ActorKey=777}}})
                Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(WithDamage(10000,stale),controller));
            var completed=WithDamage(10000,qualifiedRun);
            Check.True(pending.MatchesWindow(LocalRaidMode.Guide,completed.Mechanics));
            Check.Equal(form.MonsterIndex,fixture.Services.QualifySirocoTerminal(completed,pending.Input).SourceSelectedForm.MonsterIndex);
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(completed,fixture.Input(0x12345678,run.Leader.Uid)));
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(completed with {
                Stage=completed.Stage with {Symbols=completed.Stage.Symbols.SetItem(227,123)}},controller));
            Check.Equal(form.MonsterIndex,fixture.Services.QualifySirocoTerminal(completed,controller).SourceSelectedForm.MonsterIndex);
            var laterAttempt=WithDamage(6500,qualifiedRun,aggregate:6500);
            Check.Equal(form.MonsterIndex,fixture.Services.QualifySirocoTerminal(laterAttempt,controller).SourceSelectedForm.MonsterIndex);
        });
        yield return("Trusted Siroco terminal preserves original uint identity attribution and source form without a fake actor or HP0 fact",async()=>
        {
            await using var fixture=new TerminalFixture();var input=fixture.Input(0x12345678U,7777);
            var proof=fixture.Services.QualifySirocoTerminal(fixture.Context,input);
            Check.Equal(0x12345678U,proof.NativeIdentity);Check.Equal((ushort)7777,proof.Report.Owner);
            Check.Equal((ushort)402,proof.SourceControllerActor);Check.Equal(input.Report,proof.Report);
            Check.Equal(fixture.Bindings.Forms.Single(form=>form.TypeValue==fixture.Context.Stage.Symbols[221]),proof.SourceSelectedForm);
            var cleared=fixture.Run with {Cleared=true,SourceQualifiedTerminal=proof};
            var facts=fixture.Services.Facts(fixture.Context with {Kind=LocalRaidSharedRuntimeEventKind.SirocoTerminal,ProposedRun=cleared,SirocoTerminal=proof});
            Check.Equal(2,facts.Length);Check.True(facts.All(fact=>fact is StageOwnerDungeonState or StageOwnerDungeonOccurrence));
            Check.True(facts.OfType<StageOwnerDungeonOccurrence>().Single().Kind==StageDungeonEventKind.Cleared);
            Check.Equal(1,fixture.Context.Stage.Symbols[226]);Check.True(cleared.DeadActors.IsEmpty);Check.Equal(109011200U,cleared.Room.Monsters.Single().Code);
        });
        yield return("Trusted Siroco terminal refuses wrong aggregate form phase source fence body and loaded member",async()=>
        {
            await using var fixture=new TerminalFixture();var input=fixture.Input(0x12345678U,7777);
            foreach(var context in new[]{fixture.Context with {Stage=fixture.Context.Stage with {Symbols=fixture.Context.Stage.Symbols.SetItem(226,2)}},
                fixture.Context with {Tick=2,Utc=DateTimeOffset.UnixEpoch.AddSeconds(2),Mechanics=fixture.Context.Mechanics with
                    {SharedSource=new(fixture.Context.Stage.Scope,0,0,1,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty)}},
                fixture.Context with {Stage=fixture.Context.Stage with {Scope=fixture.Context.Stage.Scope with {StageIndex=0}}},
                fixture.Context with {Mechanics=fixture.Context.Mechanics with {SirocoForms=fixture.Context.Mechanics.SirocoForms! with
                    {SymbolValues=fixture.Context.Mechanics.SirocoForms.SymbolValues.SetItem(221,(fixture.Context.Stage.Symbols[221]+1)%3)}}},
                fixture.Context with {BeforeRun=fixture.Run with {Members=fixture.Run.Members.SetItem(0,fixture.Run.Members[0] with {Life=LocalRaidSharedMemberLife.Loading})}}})
                Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(context,input));
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(fixture.Context,input with {NativeIdentity=7}));
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(fixture.Context,input with {Fence=input.Fence with {RoomGeneration=2}}));
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(fixture.Context,input with {Report=input.Report with {CompleteBody=[]}}));
        });
        yield return("Pre-qualifying pending Siroco terminal accepts HP above 1 while enforcing every other source and report guard",async()=>
        {
            await using var fixture=new TerminalFixture();var input=fixture.Input(0x12345678U,7777);
            var aboveLowerBound=fixture.Context with {Stage=fixture.Context.Stage with {Symbols=fixture.Context.Stage.Symbols.SetItem(226,500)}};
            Check.Throws<InvalidDataException>(()=>fixture.Services.QualifySirocoTerminal(aboveLowerBound,input));
            fixture.Services.PreQualifyPendingSirocoTerminal(aboveLowerBound,input);
            fixture.Services.PreQualifyPendingSirocoTerminal(fixture.Context,input);
            foreach(var badContext in new[]{
                aboveLowerBound with {Stage=aboveLowerBound.Stage with {Symbols=aboveLowerBound.Stage.Symbols.SetItem(226,0)}},
                aboveLowerBound with {Stage=aboveLowerBound.Stage with {Symbols=aboveLowerBound.Stage.Symbols.Remove(226)}},
                aboveLowerBound with {Stage=aboveLowerBound.Stage with {Scope=aboveLowerBound.Stage.Scope with {StageIndex=0}}},
                aboveLowerBound with {Mechanics=aboveLowerBound.Mechanics with {SirocoForms=aboveLowerBound.Mechanics.SirocoForms! with
                    {SymbolValues=aboveLowerBound.Mechanics.SirocoForms.SymbolValues.SetItem(221,(aboveLowerBound.Stage.Symbols[221]+1)%3)}}},
                aboveLowerBound with {BeforeRun=fixture.Run with {Members=fixture.Run.Members.SetItem(0,fixture.Run.Members[0] with {Life=LocalRaidSharedMemberLife.Loading})}}})
                Check.Throws<InvalidDataException>(()=>fixture.Services.PreQualifyPendingSirocoTerminal(badContext,input));
            Check.Throws<InvalidDataException>(()=>fixture.Services.PreQualifyPendingSirocoTerminal(aboveLowerBound,input with {NativeIdentity=7}));
            Check.Throws<InvalidDataException>(()=>fixture.Services.PreQualifyPendingSirocoTerminal(aboveLowerBound,input with {Fence=input.Fence with {RoomGeneration=2}}));
            Check.Throws<InvalidDataException>(()=>fixture.Services.PreQualifyPendingSirocoTerminal(aboveLowerBound,input with {Report=input.Report with {CompleteBody=[]}}));
        });
    }
    private sealed class TerminalIdle:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Idle"));}
    private sealed class TerminalCatalog(StageProgram program,LocalRaidDungeonDefinition dungeon):ILocalRaidStageCatalog,ILocalRaidDungeonCatalog
    {
        public bool TryGetOrdinary(byte type,out StageProgram result){result=program;return type==6;}
        public bool TryGetOrdinary(byte type,byte stage,uint id,out LocalRaidDungeonDefinition result){result=dungeon;return type==6&&stage==1&&id==100000269;}
    }
    private sealed class TerminalFixture:IAsyncDisposable
    {
        private readonly GameSession session=new(8,new TerminalIdle());
        public readonly SirocoBossFormSourceBindings Bindings;
        public readonly LocalRaidSharedRun Run;
        public readonly LocalRaidSharedPlanningContext Context;
        public readonly LocalRaidSharedSourceServices Services;
        public TerminalFixture(LocalRaidMode mode=LocalRaidMode.Normal)
        {
            var fixture=SirocoFixture();
            if(mode!=LocalRaidMode.Normal){
                int first=mode==LocalRaidMode.Guide?100000411:100000367;int count=mode==LocalRaidMode.Guide?1:3;
                var p=fixture.Program;var slots=fixture.Bindings.Slots.Take(count).Select((s,i)=>s with {Dungeon=new(first+i)}).ToImmutableArray();
                var later=p.Stages[1];var dgns=later.Dungeons.Take(count).Select((d,i)=>d with {Id=new(first+i)}).ToImmutableArray();
                var clear=new StageRule(1,new StageDungeonEvent(StageDungeonEventKind.Cleared,new(first),later.Source),[],
                    [new StageSetSymbol(p.Symbols["SIROCO HP"],StageSetOperation.AssignConstant,new StageConstantOperand(0),later.Source)],later.Source);
                p=p with {Mode=mode,Stages=p.Stages.SetItem(1,later with {Dungeons=dgns,Rules=later.Rules.Add(clear)}),
                    Special=p.Special with {SharedHp=p.Special.SharedHp.Take(count).Select((s,i)=>s with {Dungeon=new(first+i)}).ToImmutableArray()}};
                var bindings=SirocoBossFormSourceBindings.Freeze(p,fixture.Bindings.ProcSource,slots,fixture.Bindings.Forms);
                var scope=fixture.Stage.Scope with {SourceIdentity=StageRuntimeKernel.SourceIdentity(p)};
                var selected=SirocoBossFormPlanner.Create(bindings,scope,12345,SirocoBossFormPolicy.ForMode(mode));
                fixture=(p,StageRuntimeKernel.Create(p,scope),new(scope,[23]){SirocoForms=selected},bindings);
            }
            Bindings=fixture.Bindings;
            var choice=new SirocoBossFormPlanner().Plan(Bindings,fixture.Mechanics.SirocoForms!,new(fixture.Stage.Scope,0,Guid.NewGuid(),12345,
                fixture.Program.Stages[1].Rules[0].OrderedActions[0]),SirocoBossFormPolicy.ForMode(mode));
            var stage=fixture.Stage with {Symbols=choice.After.SymbolValues.SetItem(226,mode==LocalRaidMode.Normal?1:10000)};
            var mechanics=fixture.Mechanics with {SirocoForms=choice.After};
            uint id=(uint)Bindings.Slots[0].Dungeon.Value;
            var room=new LocalDungeonRoom(0,0,LocalRaidSirocoModeSource.BossMap(mode,id),[new(LocalRaidSirocoModeSource.Controller(mode),100,3)]);
            var dungeon=new LocalRaidDungeonDefinition(6,1,id,new('9',64),new(id,95,0,0,0,room){Rooms=[room],ResourceHash=new('8',64),
                UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0},null){Mode=mode};
            var identity=new LocalPlayerIdentity(session,"synthetic:23",session.Id,1,23,1,67,67,1);
            var raid=new LocalSharedRaid(stage.Scope.RaidId,1,67,67,6,LocalRaidPhase.Running,[],7,new('7',64),1,identity,[]);
            var lobby=new LocalRaidLobbyDefinition(6,67,95,8935,new(83,1,820,200,5),new(83,2,900,260,5),1,2,1,16,false,false,new('7',64)){MaximumParties=8};
            var image=new LocalRaidInitializationImage("synthetic",new('6',64),fixture.Program.Source,stage.Scope,Guid.NewGuid(),0,DateTimeOffset.UnixEpoch,1,12345,[23],[],[],[],mechanics);
            var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),raid,[],lobby,fixture.Program,image,stage,mechanics);
            Run=new(Guid.NewGuid(),1,1,identity,Guid.NewGuid(),dungeon,1,402,403,LocalDungeonPhase.Ready,room,1,true,false,[new(identity,0,LocalRaidSharedMemberLife.Ready)],[],[]);
            var runtime=new LocalRaidSharedRuntime(raid.RaidId,1,1,LocalRaidSharedRuntimePhase.Running,reservation,stage,mechanics,new(1,0,DateTimeOffset.UnixEpoch,12345),null,
                ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty.Add(Run.PartyId,Run),[],[],1);
            Context=new(LocalRaidSharedRuntimeEventKind.SirocoTerminal,fixture.Program,stage,mechanics,runtime,Run,Run,identity,null,Guid.NewGuid(),0,DateTimeOffset.UnixEpoch,1);
            var catalog=new TerminalCatalog(fixture.Program,dungeon);Services=new(catalog,catalog,_=>Bindings,_=>null);
        }
        public LocalRaidSharedSirocoTerminalInput Input(uint identity,ushort owner)
        {
            var body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,identity);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            return new(new(Context.Stage.Scope.RaidId,1,Context.Stage.Scope.PhaseGeneration,Run.PartyId,Run.RunId,1,Context.Stage.Scope.SourceIdentity,Run.Prepared.Layout.ResourceHash),identity,new(owner,body.ToImmutableArray()),1);
        }
        public ValueTask DisposeAsync()=>session.DisposeAsync();
    }
}
internal static class RaidSirocoTerminalTests
{public static IEnumerable<(string,Func<Task>)> Cases()=>RaidMechanicsTests.TrustedTerminalCases();}
