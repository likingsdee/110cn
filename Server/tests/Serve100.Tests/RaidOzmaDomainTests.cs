using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidOzmaDomainTests
{
    // All source metadata, UIDs, registered runs, clocks and eligibility below
    // are synthetic vectors. These cases prove no real roster, admission,
    // battle damage, actor effect, SQL transaction or actual-resource coverage.
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var at=new StageSourceSpan("ozma.etc",200,200,new('A',64));
        StageProgram Fixture()
        {
            var syms=new[]{new StageSymbol(303,"OZMA PATTERN MAX HP"),new(302,"OZMA PATTERN HP"),
                new(234,"THRONECHAOS1 DAMAGE"),new(235,"THRONECHAOS2 DAMAGE"),new(236,"THRONECHAOS3 DAMAGE"),
                new(249,"OZMA PATTERN EMBLEM START"),new(50,"HP"),new(240,"OZMA 2PHASE"),
                new(246,"OZMA PATTERN BWHALL START"),new(247,"OZMA PATTERN 5CHAIN START"),new(248,"OZMA PATTERN ALONE START")}.ToImmutableDictionary(s=>s.Name);
            var acts=ImmutableArray.Create<StageAction>(new StageSubtractMax(syms["OZMA PATTERN MAX HP"],
                syms["OZMA PATTERN HP"],syms["THRONECHAOS1 DAMAGE"],syms["THRONECHAOS3 DAMAGE"],at),
                new StageOzmaEmblemAdventRandomParty(at),new StageOzmaPatternCounterStartTime(at),new StageOzmaLastPatternStart(at));
            StageDungeonDefinition Dungeon(int n)=>new(new(n),null,new(syms["HP"],1),StageDungeonState.Open,1,null,null,null,null,at);
            var stage=new StageDefinition(1,"p1",new("x",0),null,[Dungeon(610),Dungeon(611)],[],[],
                [new(0,null,[],acts,at)],[0],[],[],new("ozma.etc",101,1000,new('A',64)));
            StageRawRow Row(string tag,params int[] nums)=>new(tag,
                nums.Select(n=>(StageRawAtom)new StageRawInteger(n,n.ToString(),1)).ToImmutableArray(),
                new("ozma.etc",1,2,new('A',64)));
            return new(7,new("ozma.etc",new('B',64),new('C',64),"ozma.symbol",new('D',64),new('E',64))
                {Archive=new(new('F',64),1234)},syms,new(2,[3600,3600],3600,0,0,[0,0,0,0],null,12,3,1,[1,2],0,[]),
                new(null,[],[],[],[Row("CHECK ENTER DUNGEON",610,1000),Row("/CHECK ENTER DUNGEON")],
                    [Row("CHECK MOVE MAP",1000,0),Row("/CHECK MOVE MAP")]),
                [stage with {WireIndex=0,Rules=[],Dungeons=[],Source=new("ozma.etc",3,100,new('A',64))},stage],[]);
        }
        var program=Fixture();var policy=OzmaDomainPolicy.LocalV1(10);
        var evidence=Guid.Parse("33333333-3333-3333-3333-333333333333");
        StageExecutionScope Scope(StageProgram p)=>new(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,
            Guid.Parse("22222222-2222-2222-2222-222222222222"),7,1,2,StageRuntimeKernel.SourceIdentity(p));
        OzmaDomainFrame Frame(StageProgram p)=>new(Scope(p),0,0,evidence,new(100,1000),[23,24],
            [new(Guid.Parse("44444444-4444-4444-4444-444444444444"),Guid.Parse("55555555-5555-5555-5555-555555555555"),0,new(610),[23],true),
                new(Guid.Parse("66666666-6666-6666-6666-666666666666"),Guid.Parse("77777777-7777-7777-7777-777777777777"),0,new(611),[24],true)],
            new Dictionary<int,int>{{303,10000},{302,10000},{234,1000},{235,2000},{236,3000},{249,0}}.ToImmutableDictionary());
        StageAction Act(int n)=>program.Stages[1].Rules[0].OrderedActions[n];
        OzmaDomainInput Input(OzmaDomainSnapshot before,int action,OzmaDomainFrame? frame=null,Guid? operation=null,long? version=null)
            =>new(before.Scope,version??before.Version,operation??Guid.NewGuid(),evidence,before.OwnerSeed,Act(action),frame??Frame(program));
        void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void Reject(string code,Action action)
        {
            try{action();}
            catch(OzmaDomainException error){Eq(code,error.Code);return;}
            Check.True(false,"Expected OzmaDomainException: "+code);
        }
        var tests=new List<(string,Action)>();
        void Add(string name,Action action)=>tests.Add((name,action));

        Add("Raid Ozma domain synthetic typed source freezes admission declarations without granting entry",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);
            Eq(4,definition.Actions.Length);Eq(1,definition.Enter.Length);Eq(0,definition.Move[0].RawGate);Eq(2,definition.EnterRaw.Length);
        });
        Add("Raid Ozma domain local three damage sum only writes pattern HP",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            var plan=OzmaDomainPlanner.Plan(definition,before,Input(before,0),policy);
            Eq(4000,plan.Changes.Single().After);Eq(302,plan.Changes.Single().Symbol.Key);Eq(1,plan.Effects.Length);Eq(false,plan.RuntimeReady);
            var frame=Frame(program) with {VmSymbols=Frame(program).VmSymbols.SetItem(234,int.MaxValue).SetItem(235,int.MaxValue).SetItem(236,int.MaxValue)};
            Eq(0,OzmaDomainPlanner.Plan(definition,before,Input(before,0,frame),policy).Changes.Single().After);
            Reject("InvalidDamage",()=>OzmaDomainPlanner.Plan(definition,before,Input(before,0,
                frame with {VmSymbols=frame.VmSymbols.SetItem(234,-1)}),policy));
        });
        Add("Raid Ozma domain emblem chooses a supplied synthetic run deterministically and arms source249",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            var input=Input(before,1);var first=OzmaDomainPlanner.Plan(definition,before,input,policy);
            var same=OzmaDomainPlanner.Plan(definition,before,input,policy);
            Eq(first.Effects.Single().Targets.Single().RunId,same.Effects.Single().Targets.Single().RunId);
            // Compare against the exact input frame, including its immutable
            // member arrays; reconstructing records is not value equality.
            Eq(true,input.Frame.Runs.Any(run=>run==first.Effects.Single().Targets.Single()));
            Eq(249,first.Changes.Single().Symbol.Key);Eq(1,first.Changes.Single().After);Eq(1UL,first.After.DrawCounter);
            var active=Frame(program) with {VmSymbols=Frame(program).VmSymbols.SetItem(249,1)};
            Reject("AlreadyActive",()=>OzmaDomainPlanner.Plan(definition,first.After,Input(first.After,1,active),policy));
            Reject("AlreadyActive",()=>OzmaDomainPlanner.Plan(definition,first.After,Input(first.After,1),policy));
            var next=OzmaDomainPlanner.Plan(definition,first.After,Input(first.After,1,Frame(program) with {StageVersion=1}),policy);
            Eq(2UL,next.After.DrawCounter);
        });
        Add("Raid Ozma domain counter clock and last pattern bind supplied runs and once phase lifecycle",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            var counter=OzmaDomainPlanner.Plan(definition,before,Input(before,2),policy);
            Eq(new OzmaDomainMoment(100,1000),counter.After.CounterStartedAt!.Value);Eq(2,counter.Effects.Single().Targets.Length);
            var last=OzmaDomainPlanner.Plan(definition,counter.After,Input(counter.After,3),policy);
            Eq(true,last.After.LastPatternStarted);Eq(2,last.Effects.Single().Targets.Length);
            Reject("LastAlreadyStarted",()=>OzmaDomainPlanner.Plan(definition,last.After,Input(last.After,3),policy));
        });
        Add("Raid Ozma shared native emblem writes the selected actual roster group and exact replay cannot retarget",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var native=OzmaDomainPolicy.SharedNativeV1(10);
            foreach(byte selected in new byte[]{2,3})
            {
                var frame=Frame(program);frame=frame with {Runs=frame.Runs.SetItem(0,frame.Runs[0] with {NativePartyIndex=1,EligibleForBossPattern=false})
                    .SetItem(1,frame.Runs[1] with {NativePartyIndex=selected})};
                var before=OzmaDomainPlanner.Create(definition,frame,123,native);var input=Input(before,1,frame);
                var plan=OzmaDomainPlanner.Plan(definition,before,input,native);
                Eq((int)selected,plan.Changes.Single().After);Eq(frame.Runs[1].RunId,plan.Effects.Single().Targets.Single().RunId);
                var replay=OzmaDomainPlanner.Plan(definition,plan.After,input,native);Eq(true,replay.Replay);Eq(0,replay.Changes.Length);
                Reject("AlreadyActive",()=>OzmaDomainPlanner.Plan(definition,plan.After,Input(plan.After,1,frame with
                    {StageVersion=1,VmSymbols=frame.VmSymbols.SetItem(249,selected)}),native));
                var changed=frame with {Runs=frame.Runs.SetItem(1,frame.Runs[1] with {NativePartyIndex=selected==2?(byte)3:(byte)2})};
                Reject("PresenceConflict",()=>OzmaDomainPlanner.Plan(definition,before,Input(before,1,changed),native));
            }
        });
        Add("Raid Ozma shared native emblem rejects absent duplicate and out of range roster group indices",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var native=OzmaDomainPolicy.SharedNativeV1(10);var frame=Frame(program);
            Reject("InvalidOwnerFrame",()=>OzmaDomainPlanner.Create(definition,frame,123,native));
            foreach(byte second in new byte[]{0,1,4})
            {
                var invalid=frame with {Runs=frame.Runs.SetItem(0,frame.Runs[0] with {NativePartyIndex=1})
                    .SetItem(1,frame.Runs[1] with {NativePartyIndex=second})};
                Reject("InvalidOwnerFrame",()=>OzmaDomainPlanner.Create(definition,invalid,123,native));
            }
        });
        Add("Raid Ozma SharedNativeLastPatternV1 freezes one known native source flag without HP writes and replays the selection",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var native=OzmaDomainPolicy.SharedNativeLastPatternV1(10);var frame=Frame(program);
            frame=frame with {Runs=frame.Runs.SetItem(0,frame.Runs[0] with {NativePartyIndex=1}).SetItem(1,frame.Runs[1] with {NativePartyIndex=3}),
                VmSymbols=frame.VmSymbols.SetItem(240,1).SetItem(302,8000)};
            var before=OzmaDomainPlanner.Create(definition,frame,123,native);var input=Input(before,3,frame);
            var plan=OzmaDomainPlanner.Plan(definition,before,input,native);var same=OzmaDomainPlanner.Plan(definition,before,input,native);
            var change=plan.Changes.Single();Eq(true,change.Symbol.Key is 246 or 247 or 248);Eq(1,change.After);Eq(0,change.Before);
            Eq((int?)change.Symbol.Key,plan.After.LastNativePatternKey);Eq(plan.After.LastNativePatternKey,plan.Effects.Single().NativePatternKey);
            Eq(same.After.LastNativePatternKey,plan.After.LastNativePatternKey);Eq(2,plan.Effects.Single().Targets.Length);
            var replay=OzmaDomainPlanner.Plan(definition,plan.After,input,native);Eq(true,replay.Replay);Eq(0,replay.Changes.Length);
            Eq(plan.After.LastNativePatternKey,replay.After.LastNativePatternKey);
            Reject("LastAlreadyStarted",()=>OzmaDomainPlanner.Plan(definition,plan.After,Input(plan.After,3,frame),native));
        });
        Add("Raid Ozma native Last refuses wrong phase below source threshold active pattern and missing consumer binding",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var native=OzmaDomainPolicy.SharedNativeLastPatternV1(10);var frame=Frame(program);
            frame=frame with {Runs=frame.Runs.SetItem(0,frame.Runs[0] with {NativePartyIndex=1}).SetItem(1,frame.Runs[1] with {NativePartyIndex=2}),
                VmSymbols=frame.VmSymbols.SetItem(240,1).SetItem(302,8000)};
            var before=OzmaDomainPlanner.Create(definition,frame,123,native);
            foreach(var symbols in new[]{frame.VmSymbols.SetItem(240,0),frame.VmSymbols.SetItem(302,5999),frame.VmSymbols.SetItem(247,1)})
                Reject("PatternConflict",()=>OzmaDomainPlanner.Plan(definition,before,Input(before,3,frame with {VmSymbols=symbols}),native));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.Freeze(program,[],[]));
            Eq(false,before.LastPatternStarted);Eq(0,before.Receipts.Count);
        });
        Add("Raid Ozma domain operation replay never rerolls and changed payload conflicts",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            var input=Input(before,1);var plan=OzmaDomainPlanner.Plan(definition,before,input,policy);
            var replay=OzmaDomainPlanner.Plan(definition,plan.After,input,policy);
            Eq(true,replay.Replay);Eq(0,replay.Effects.Length);Eq(0,replay.Changes.Length);Eq(plan.After,replay.After);
            Reject("OperationConflict",()=>OzmaDomainPlanner.Plan(definition,plan.After,
                Input(before,1,Frame(program) with {Moment=new(101,1001)},input.OperationId),policy));
        });
        Add("Raid Ozma domain synthetic roster run scope and eligibility bounds reject invalid owner frames",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);
            foreach(var frame in new[]{Frame(program) with {Members=[ushort.MaxValue]},
                Frame(program) with {Runs=Frame(program).Runs.SetItem(0,Frame(program).Runs[0] with {Members=[25]})},
                Frame(program) with {Runs=Frame(program).Runs.SetItem(0,Frame(program).Runs[0] with {RunId=Guid.Empty})}})
                Reject("InvalidOwnerFrame",()=>OzmaDomainPlanner.Create(definition,frame,123,policy));
            var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            Reject("NoEligibleRun",()=>OzmaDomainPlanner.Plan(definition,before,
                Input(before,1,Frame(program) with {Runs=[],PresenceVersion=1}),policy));
        });
        Add("Raid Ozma domain source action span and exact operand bindings reject foreign action",()=>
        {
            var action=(StageSubtractMax)Act(0);
            var foreign=new StageSubtractMax(action.MaxHp,action.PatternHp,action.FirstDamage,action.LastDamage,
                new("foreign",200,200,new('A',64)));
            var changed=program with {Stages=program.Stages.SetItem(1,program.Stages[1] with
                {Rules=[new(0,null,[],[foreign,Act(1),Act(2),Act(3)],at)]})};
            Reject("InvalidSource",()=>OzmaDomainDefinition.Freeze(changed));
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            Reject("UnsupportedAction",()=>OzmaDomainPlanner.Plan(definition,before,
                new(before.Scope,0,Guid.NewGuid(),evidence,123,foreign,Frame(program)),policy));
        });
        Add("Raid Ozma domain scope evidence version policy and current source bind operation",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            Reject("ScopeMismatch",()=>OzmaDomainPlanner.Plan(definition,before,
                new(before.Scope with {PhaseGeneration=3},0,Guid.NewGuid(),evidence,123,Act(0),Frame(program)),policy));
            Reject("VersionMismatch",()=>OzmaDomainPlanner.Plan(definition,before,Input(before,0,version:1),policy));
            Reject("PolicyMismatch",()=>OzmaDomainPlanner.Plan(definition,before,Input(before,0),OzmaDomainPolicy.LocalV1(11)));
            Reject("InvalidOwnerFrame",()=>OzmaDomainPlanner.Plan(definition,before,
                Input(before,0,Frame(program) with {EvidenceId=Guid.NewGuid()}),policy));
        });
        Add("Raid Ozma domain regressed paired clock and same revision presence mutation reject",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            Reject("ClockRegression",()=>OzmaDomainPlanner.Plan(definition,before,
                Input(before,0,Frame(program) with {Moment=new(99,1000)}),policy));
            Reject("PresenceConflict",()=>OzmaDomainPlanner.Plan(definition,before,
                Input(before,0,Frame(program) with {Runs=Frame(program).Runs.RemoveAt(1)}),policy));
        });
        Add("Raid Ozma domain cancel overflow and history cap return no partial effects",()=>
        {
            var definition=OzmaDomainDefinition.Freeze(program);var before=OzmaDomainPlanner.Create(definition,Frame(program),123,policy);
            using var stop=new CancellationTokenSource();stop.Cancel();
            Check.Throws<OperationCanceledException>(()=>OzmaDomainPlanner.Plan(definition,before,Input(before,1),policy,stop.Token));
            Reject("ArithmeticOverflow",()=>OzmaDomainPlanner.Plan(definition,before with {DrawCounter=ulong.MaxValue},Input(before,1),policy));
            var small=OzmaDomainPolicy.LocalV1(10,1);var start=OzmaDomainPlanner.Create(definition,Frame(program),123,small);
            var plan=OzmaDomainPlanner.Plan(definition,start,Input(start,2),small);
            Reject("OperationLimit",()=>OzmaDomainPlanner.Plan(definition,plan.After,Input(plan.After,2),small));
            Eq(0,before.Receipts.Count);
        });
        foreach(var (name,body) in tests)
            yield return(name,()=>{body();return Task.CompletedTask;});
    }
}
