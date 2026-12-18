using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

// Independent synthetic vectors exercise the selected Guide dialect. They do
// not certify actual resource reads, a real admitted roster or native UI.
internal static class LocalRaidOzmaGuideTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>LocalRaidSharedPartyTests.OzmaGuideCases();
}

internal static partial class LocalRaidSharedPartyTests
{
    internal static StageProgram OzmaGuideProgram()
    {
        var ordinary=PersonalProgram();var at=ordinary.Stages[0].Source;
        StageRawRow Raw(string tag,params int[] values)=>new(tag,values.Select(value=>(StageRawAtom)new StageRawInteger(value,value.ToString(),1)).ToImmutableArray(),at);
        var start=ordinary.Stages[0] with {Rules=[new(0,null,[],[new StageOzmaInitSanity(100,at),new StageOzmaSetSanityMax(30,at),
            new StageOzmaSanityRecovery(at),new StageOzmaSanityRecoveryAlways(at),new StageOzmaSanityFullRecovery(at)],at)]};
        var finale=ordinary.Stages[1] with
        {
            Dungeons=ordinary.Stages[1].Dungeons.Select((row,index)=>index==0?row with {Id=new(400001555)}:row).ToImmutableArray(),
            Rules=ordinary.Stages[1].Rules.Select(rule=>rule with {OrderedActions=rule.OrderedActions
                .Where(action=>action is not (StageOzmaEmblemAdventRandomParty or StageOzmaLastPatternStart))
                .Select(action=>action is StageSubtractMax subtract?subtract with {LastDamage=subtract.FirstDamage}:action).ToImmutableArray()}).ToImmutableArray()
        };
        return ordinary with {Mode=LocalRaidMode.Guide,ModeEntryCosts=[new(490021190,1)],Stages=[start,finale],
            Common=ordinary.Common with {RaidMemberMax=1,RaidPartyMax=1,PreludeOpaque=[Raw("REVIVAL TIME",20,20),Raw("SINGLE EGO IN CHAOS MAP GRID",0,2,573,149,1,2,330,200)]},
            Special=ordinary.Special with {OzmaCheckMoveMapRaw=[Raw("CHECK MOVE MAP",100002915,2,100002918,3),Raw("/CHECK MOVE MAP")]}};
    }
    internal static IEnumerable<(string,Func<Task>)> OzmaGuideCases()
    {
        yield return("Ozma Guide source-declared dummy report requires exact static actor complete body and Ready room",()=>
        {
            var program=OzmaGuideProgram();var at=program.Stages[0].Source;
            var phase=program.Stages[0] with {Dungeons=[program.Stages[0].Dungeons[0] with {Id=new(400001551)}],
                Rules=[new(0,new StageBossKilledEvent(109012551,at),[],[new StageSetSymbol(program.Symbols["fixture HP"],StageSetOperation.AssignConstant,new StageConstantOperand(1),at)],at)]};
            program=program with {Stages=program.Stages.SetItem(0,phase)};
            var room=new LocalDungeonRoom(1,1,400004344,[new(109012551,135,3){Dummy=true}]);
            var layout=new LocalDungeonDefinition(400001551,100,0,4,0,room){Rooms=[room],ResourceHash=new('8',64)};
            var prepared=new LocalRaidDungeonDefinition(7,0,400001551,new('9',64),layout,null){Mode=LocalRaidMode.Guide};
            var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),prepared,1,402,410,LocalDungeonPhase.Ready,room,1,true,false,
                [new(null!,0,LocalRaidSharedMemberLife.Ready)],[],ImmutableHashSet.Create(((byte)1,(byte)1)));
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,402);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),77);
            var report=new LocalRaidSharedDeathReport(77,body.ToImmutableArray());
            Check.True(LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,402,report));
            foreach(var bad in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {Cleared=true},run with {Entered=false},
                run with {GroupNumber=2},run with {DeadActors=run.DeadActors.Add(402)},
                run with {Prepared=prepared with {Mode=LocalRaidMode.Normal}},run with {Room=room with {MapId=400004343}}})
                Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,bad,402,report));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,403,report));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,402,null));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,402,report with {Owner=78}));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,402,new(77,body[..6].ToImmutableArray())));
            var alias=body.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(alias,402+65536);
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,402,new(77,alias.ToImmutableArray())));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program with {Stages=program.Stages.SetItem(0,phase with {Rules=[]})},run,402,report));
            return Task.CompletedTask;
        });
        yield return("Ozma Guide Astaroth source Last destroys only its own room actor without a boss-killed declaration",()=>
        {
            var p=OzmaGuideProgram();var room=new LocalDungeonRoom(3,0,400004369,[new(109012564,135,3){Dummy=true}]);
            var layout=new LocalDungeonDefinition(400001555,100,0,4,0,room){Rooms=[room],ResourceHash=new('8',64)};
            var prepared=new LocalRaidDungeonDefinition(7,1,400001555,new('9',64),layout,null){Mode=LocalRaidMode.Guide};
            var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),prepared,1,402,410,LocalDungeonPhase.Ready,room,1,true,false,[new(null!,0,LocalRaidSharedMemberLife.Ready)],[],[]);
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,402);var report=new LocalRaidSharedDeathReport(0,body.ToImmutableArray());
            Check.True(LocalRaidOzmaModeRules.IsDeclaredGuideRoomTerminalDeath(p,run,402,report));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(p,run,402,report));Check.True(!run.Cleared);Check.True(run.DeadActors.IsEmpty);
            foreach(var bad in new[]{run with {Prepared=prepared with {Mode=LocalRaidMode.Normal}},run with {Phase=LocalDungeonPhase.Loading},run with {Room=room with {MapId=400004368}},run with {DeadActors=run.DeadActors.Add(402)}})
                Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideRoomTerminalDeath(p,bad,402,report));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideRoomTerminalDeath(p,run,403,report));
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideRoomTerminalDeath(p,run,402,null));return Task.CompletedTask;
        });
        yield return("Ozma Guide P1 dummy supplies source reports but never its boss-killed terminal",()=>
        {
            var program=OzmaGuideProgram();var room=new LocalDungeonRoom(2,0,400004368,[new(109010898,135,3){Dummy=true}]);
            var layout=new LocalDungeonDefinition(400001555,100,0,4,0,room){Rooms=[room],ResourceHash=new('8',64)};
            var prepared=new LocalRaidDungeonDefinition(7,1,400001555,new('9',64),layout,null){Mode=LocalRaidMode.Guide};
            var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),prepared,1,402,410,LocalDungeonPhase.Ready,room,1,true,false,
                [new(null!,0,LocalRaidSharedMemberLife.Ready)],[],[]);
            Check.True(LocalRaidOzmaModeRules.IsBossDungeon(prepared));Check.True(LocalRaidOzmaModeRules.IsBossRun(run));
            Check.True(LocalRaidOzmaModeRules.IsBossAlive(run));Check.Equal((ushort)402,LocalRaidOzmaModeRules.TrySourceBoss(run)!.Value.Actor);
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,402);
            Check.True(!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(program,run,402,new(0,body.ToImmutableArray())));
            Check.True(LocalRaidOzmaModeRules.TrySourceBoss(run with {Prepared=prepared with {Mode=LocalRaidMode.Normal}}) is null);
            Check.True(!LocalRaidOzmaModeRules.IsBossAlive(run with {DeadActors=run.DeadActors.Add(402)}));
            return Task.CompletedTask;
        });
        yield return("Ozma Guide sanity selects exact ten second recovery and exclusive 1800 second window",()=>
        {
            var program=OzmaGuideProgram();var definition=OzmaSanityDefinition.Freeze(program);var policy=OzmaSanityPolicy.LocalSeconds();
            var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),7,0,1,StageRuntimeKernel.SourceIdentity(program));
            var planner=new OzmaSanityPlanner();var before=OzmaSanityPlanner.Create(definition,scope,[23],0,policy);
            var actions=program.Stages[0].Rules[0].OrderedActions;
            var first=planner.Plan(definition,before,new(scope,0,Guid.NewGuid(),0,[23],actions.Where(action=>action is StageOzmaSetSanityMax or StageOzmaSanityRecovery or StageOzmaSanityRecoveryAlways).ToImmutableArray()),policy).After;
            Check.Equal(1800L,first.RecoveryUntilTick);Check.Equal(10L,first.NextRecoveryTick);Check.Equal(10L,first.NextAlwaysTick);
            var atNine=planner.Plan(definition,first,new(scope,first.Version,Guid.NewGuid(),9,[23],[]),policy).After;
            Check.Equal(100,atNine.Members[23].Current);
            var ten=planner.Plan(definition,atNine,new(scope,atNine.Version,Guid.NewGuid(),10,[23],[]),policy);
            Check.Equal(110,ten.After.Members[23].Current);Check.Equal(1L,ten.TemporaryPulses);Check.Equal(1L,ten.AlwaysPulses);
            var end=planner.Plan(definition,first,new(scope,first.Version,Guid.NewGuid(),1800,[23],[]),policy);
            Check.Equal(179L,end.TemporaryPulses);Check.Equal(180L,end.AlwaysPulses);Check.True(end.After.RecoveryUntilTick is null);
            Check.Throws<OzmaSanityException>(()=>OzmaSanityPlanner.Create(definition,scope,[23,24],0,policy));
            return Task.CompletedTask;
        });
        yield return("Ozma Guide domain uses the source single group damage range without Normal-only actions",()=>
        {
            var program=OzmaGuideProgram();var definition=OzmaDomainDefinition.Freeze(program);
            Check.Equal(2,definition.Actions.Length);var action=definition.Actions.OfType<StageSubtractMax>().Single();
            Check.Equal(234,action.FirstDamage.Key);Check.Equal(234,action.LastDamage.Key);
            var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),7,1,1,StageRuntimeKernel.SourceIdentity(program));
            var evidence=Guid.NewGuid();var run=new OzmaRegisteredRun(Guid.NewGuid(),Guid.NewGuid(),0,new(400001555),[23],true){NativePartyIndex=1};
            var symbols=new Dictionary<int,int>{{303,10000},{302,10000},{234,2000},{235,9000},{236,9000},{249,0}}.ToImmutableDictionary();
            var frame=new OzmaDomainFrame(scope,0,0,evidence,new(100,1000),[23],[run],symbols);
            var policy=OzmaDomainPolicy.LocalV1(10);var before=OzmaDomainPlanner.Create(definition,frame,7,policy);
            var plan=OzmaDomainPlanner.Plan(definition,before,new(scope,0,Guid.NewGuid(),evidence,7,action,frame),policy);
            Check.Equal(8000,plan.Changes.Single().After);Check.Equal(302,plan.Changes.Single().Symbol.Key);
            return Task.CompletedTask;
        });
        yield return("Ozma Guide personal scene binds two single grid tuples to actual raw gate roles",()=>
        {
            var program=OzmaGuideProgram();var start=new LocalDungeonRoom(4,0,400004370,[new(109010898,100,3)]);
            var layout=new LocalDungeonDefinition(400001555,100,0,4,0,start)
                {Rooms=[start,new(0,2,100002915,[]),new(1,2,100002918,[])],ResourceHash=new('8',64)};
            var prepared=new LocalRaidDungeonDefinition(7,1,400001555,new('9',64),layout,null){Mode=LocalRaidMode.Guide};
            var binding=LocalRaidSharedOzmaPersonalBindings.Freeze(program,[prepared],
                [new(new(107002246,100,0){NativeSpawnIndex=10000},new('A',64)),new(new(107002258,100,0){NativeSpawnIndex=10000},new('B',64))]);
            var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),prepared,1,402,420,LocalDungeonPhase.Ready,start,1,true,false,[],[],[]);
            var normal=binding.Get(run,LocalRaidSharedPersonalSceneKind.NormalEgo,0);var special=binding.Get(run,LocalRaidSharedPersonalSceneKind.SpecialEgo,0);
            Check.Equal(100002915u,normal.BaseRoom.MapId);Check.Equal(573,normal.SpawnX);Check.Equal(149,normal.SpawnY);
            Check.Equal(100002918u,special.BaseRoom.MapId);Check.Equal(330,special.SpawnX);Check.Equal(200,special.SpawnY);
            Check.Equal(32,binding.NormalSeconds);Check.Equal(30,binding.SpecialSeconds);Check.Equal(50,binding.ClearSanity);Check.Equal(5000,binding.MercyMilliseconds);
            Check.Throws<InvalidDataException>(()=>binding.Get(run,LocalRaidSharedPersonalSceneKind.NormalEgo,1));
            return Task.CompletedTask;
        });
    }
}
