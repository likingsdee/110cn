using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Independent synthetic grammar vectors; these are not captured gameplay or a
// claim of VM execution. Actual PVF integration is verified by RaidResourceTests.
internal static class RaidStageCompilerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var tests = new List<(string Name,Action Body)>();
        const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        const string Symbols = "1\n[flag]\n2\n[hp]\n3\n[damage]\n4\n[pattern]\n";
        string Phase(string name, string trigger = "[IF]\n[flag]\n0", string actions = "[SET]\n[flag]\n1", string extra = "") => $$"""
            [PHASE]
            [PHASE NAME]
            `{{name}}`
            [TITLE IMG]
            `synthetic.img` 1
            {{extra}}
            [DUNGEON INFO]
            [INDEX]
            101
            [HP INFO]
            [hp]
            9999
            [INIT STATE]
            `open`
            [PARTY MAX]
            1
            [/DUNGEON INFO]
            [TRIGGER]
            {{trigger}}
            [/TRIGGER]
            [BEHAVIOR]
            {{actions}}
            [/BEHAVIOR]
            [/PHASE]
            """;
        string Script(string? first = null, string prefix = "") => $$"""
            [PHASE MAX]
            2
            [RAID MEMBER MAX]
            12
            [RAID START MINIMUM MEMBER]
            1
            [WAITING ROOM]
            5 2
            [DISCONN MEMBER WAIT TIME]
            300
            [START DELAY TIME]
            3
            [PHASE TIME OVER]
            1200 900
            [PHASE BREAK TIME]
            300
            [MOVIE END TIME]
            1 2 3 4
            {{prefix}}
            {{first ?? Phase("Alpha")}}
            {{Phase("Beta")}}
            """;
        StageProgram Compile(string? script = null, string? symbols = null, byte raid = 3) => new LocalRaidStageTextCompiler().Compile(raid, "synthetic.etc", script ?? Script(), Hash, symbols ?? Symbols, Hash);
        void Equal<T>(T expected,T actual) => Check.Equal(expected,actual);
        void Reject(string script,string? symbols=null) => Check.Throws<StageCompilationException>(()=>Compile(script,symbols));
        void Add(string name, Action body) => tests.Add((name, body));
        Add("compiles two stages, immutable typed symbol action, nullable metadata", () => {
            var p = Compile(); Equal(2,p.Stages.Length); Equal((byte)0,p.Stages[0].WireIndex); Equal((byte)1,p.Stages[1].WireIndex);
            Equal(null,p.Stages[0].Dungeons[0].TypeRaw); Equal(null,p.Stages[0].Dungeons[0].RateRaw);
            Equal(StageDungeonState.Open,p.Stages[0].Dungeons[0].InitialState);
            var set = (StageSetSymbol)p.Stages[0].Rules[0].OrderedActions[0]; Equal(1, set.Target.Key); Equal(1,((StageConstantOperand)set.Operand).Value);
            Equal(false,p.Stages[0].RewardsAuthorizeGrant); Equal(4,p.Common.MovieEndTimeRaw.Length);
            Equal(Hash,p.Source.RuleEntrySha256); Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Script()))),p.Source.RuleTextUtf8Sha256);
        });
        Add("compiles explicit Prey Guide scopes preserving SINGLE TYPE and mode identity",()=>{
            string single=Phase("SingleA").ReplaceLineEndings("\n").Replace("[PARTY MAX]\n1","[PARTY MAX]\n1\n[SINGLE TYPE]\n1").Replace("[INDEX]\n101","[INDEX]\n291100382")
                .Replace("[PHASE]","[SINGLE RAID PHASE]").Replace("[/PHASE]","[/SINGLE RAID PHASE]");
            string second=Phase("SingleB").ReplaceLineEndings("\n").Replace("[INDEX]\n101","[INDEX]\n291100397")
                .Replace("[PHASE]","[SINGLE RAID PHASE]").Replace("[/PHASE]","[/SINGLE RAID PHASE]");
            string script=Script()+"\n[SINGLE ENTRY COST]\n10309342 1\n[/SINGLE ENTRY COST]\n[SINGLE START DELAY TIME]\n25\n"+single+"\n"+second;
            var p=new LocalRaidStageTextCompiler().Compile(3,"synthetic.etc",script,Hash,Symbols,Hash,LocalRaidMode.Guide);
            Equal(LocalRaidMode.Guide,p.Mode);Equal(291100382,p.Stages[0].Dungeons[0].Id.Value);
            Equal(291100397,p.Stages[1].Dungeons[0].Id.Value);
            Equal(1,p.Stages[0].Dungeons[0].SingleType);Equal(1,p.Common.RaidMemberMax);Equal(25,p.Common.StartDelayTimeRaw);
            Check.True(StageRuntimeKernel.SourceIdentity(p)!=StageRuntimeKernel.SourceIdentity(Compile(script)));
            Check.Throws<StageCompilationException>(()=>new LocalRaidStageTextCompiler().Compile(7,"synthetic.etc",script,Hash,Symbols,Hash,LocalRaidMode.Squad));
        });
        Add("Ozma Guide clear cleanup accepts only source timer-reset tails",()=>{
            string Tail(string actions)=>Script()+"\n[SINGLE ENTRY COST]\n202 1\n[/SINGLE ENTRY COST]\n"
                +Phase("GuideA").ReplaceLineEndings("\n").Replace("[PHASE]","[SINGLE RAID PHASE]").Replace("[/PHASE]","[/SINGLE RAID PHASE]")+"\n"
                +Phase("GuideB",actions:actions).ReplaceLineEndings("\n").Replace("[PHASE]","[SINGLE RAID PHASE]").Replace("[/PHASE]","[/SINGLE RAID PHASE]");
            string valid=Tail("[CLEAR PHASE]\n[RESET TIMER]\n21 101\n[RESET RAID TIMER]\n1 150");
            var compiler=new LocalRaidStageTextCompiler();
            var p=compiler.Compile(7,"synthetic.etc",valid,Hash,Symbols,Hash,LocalRaidMode.Guide);
            Equal(3,p.Stages[1].Rules[0].OrderedActions.Length);
            Check.True(p.Stages[1].Rules[0].OrderedActions[0] is StageClearPhase);
            Check.True(p.Stages[1].Rules[0].OrderedActions.Skip(1).All(action=>action is StageResetTimer));
            Check.Throws<StageCompilationException>(()=>compiler.Compile(3,"synthetic.etc",valid,Hash,Symbols,Hash,LocalRaidMode.Guide));
            Check.Throws<StageCompilationException>(()=>compiler.Compile(7,"synthetic.etc",Tail("[CLEAR PHASE]\n[SET]\n[flag]\n1"),Hash,Symbols,Hash,LocalRaidMode.Guide));
            Check.Throws<StageCompilationException>(()=>compiler.Compile(7,"synthetic.etc",Tail("[CLEAR PHASE]\n[SET TIMER]\n21 101 60"),Hash,Symbols,Hash,LocalRaidMode.Guide));
        });
        Add("source boss death event compiles a monster template independently of dungeon clear",()=>{
            var p=Compile(Script(Phase("Boss","[ON KILL BOSS]\n109010898")));
            Equal((uint)109010898,((StageBossKilledEvent)p.Stages[0].Rules[0].EventFilter!).Monster);
        });
        Add("preserves ordered AND and symbol subtraction", () => {
            var p=Compile(Script(Phase("A","[ON CHANGE SYMBOL]\n[hp]\n[IF]\n[flag]\n[>=]\n0\n[CHECK DUNGEON STATE]\n101 `open`", "[SET]\n[hp]\n[-]\n[damage]")));
            Equal(2,p.Stages[0].Rules[0].AllPredicates.Length); Equal(PredicateCombination.OrderedAndInferred,p.PredicateCombination);
            Equal(3,((StageSymbolOperand)((StageSetSymbol)p.Stages[0].Rules[0].OrderedActions[0]).Operand).Symbol.Key);
        });
        Add("rejects unknown action",()=>Reject(Script(Phase("A",actions:"[FUTURE ACTION]"))));
        Add("rejects unknown predicate",()=>Reject(Script(Phase("A",trigger:"[OR]\n[flag]\n0"))));
        Add("rejects unowned phase payload",()=>Reject(Script(Phase("A",extra:"dangling"))));
        Add("rejects unknown symbol",()=>Reject(Script(Phase("A",actions:"[SET]\n[unknown]\n1"))));
        Add("rejects duplicate symbol name",()=>Reject(Script(),Symbols+"5\n[flag]\n"));
        Add("rejects duplicate symbol key",()=>Reject(Script(),Symbols+"1\n[other]\n"));
        Add("rejects missing HP field",()=>Reject(Script().Replace("[HP INFO]\n[hp]\n9999", "")));
        Add("rejects dangling behavior",()=>Reject(Script().Replace("[TRIGGER]", "[BEHAVIOR]")));
        Add("rejects invalid dungeon reference",()=>Reject(Script(Phase("A",actions:"[SET DUNGEON STATE]\n999 `open`"))));
        Add("rejects invalid state",()=>Reject(Script(Phase("A",actions:"[SET DUNGEON STATE]\n101 `future`"))));
        Add("rejects action after clear",()=>Reject(Script(Phase("A",actions:"[CLEAR PHASE]\n[SET]\n[flag]\n1"))));
        Add("rejects two event filters",()=>Reject(Script(Phase("A",trigger:"[ON CLEAR DUNGEON]\n101\n[ON ENTER MAP]\n77"))));
        Add("rejects partial arity and orphan closing",()=>{ Reject(Script(Phase("A",actions:"[SET TIMER]\n0 101"))); Reject(Script()+"\n[/PHASE]"); });
        Add("excludes Prey ship nested PHASE while preserving it",()=> {
            var ship="[SLENIKON]\n[MAX HP]\n100\n[HP DECREASE]\n2 17\n[DEFENCE FAIL]\n13\n[SINGLE DEFENCE FAIL]\n20\n[ISYS FAIL]\n0\n[ARMOR LEVEL HP BOUNDARY]\n60 20\n[CHANGE ACTION LIST]\n[PHASE]\n2 20 0 1\n[/PHASE]\n[ARMOR]\n3 30 0 1\n[/ARMOR]\n[/CHANGE ACTION LIST]\n[/SLENIKON]";
            var p=Compile(Script(prefix:ship),raid:3); Equal(2,p.Stages.Length); Equal(100,p.Special.PreyShip!.MaxHpRaw);
            Reject(Script(prefix:"[PHASE]\n1 2\n[/PHASE]"));
        });
        Add("shared HP alternates ID before symbol and excludes foreign modes",()=>{
            string excluded="\n[RAID PHASE OF HARDMODE]\n[DUNGEON INFO]\n[INDEX]\n999\n[/DUNGEON INFO]\n[/RAID PHASE OF HARDMODE]";
            var p=Compile(Script(prefix:"[BOSS HP SHARE DUNGEON]\n101\n[damage]\n999\n[hp]\n[/BOSS HP SHARE DUNGEON]")+excluded,raid:6);
            Equal(2,p.Special.SharedHp.Length);Equal(3,p.Special.SharedHp[0].DamageSymbol.Key);
            Equal(true,p.Special.SharedHp[0].IncludedInOrdinaryScope);Equal(false,p.Special.SharedHp[1].IncludedInOrdinaryScope);
        });
        Add("rejects unknown prelude construct",()=>Reject(Script(prefix:"[FUTURE CONFIG]\n1")));
        Add("retains five-field privilege reward without inventing sixth",()=>{
            var p=Compile(Script(Phase("A",extra:"[CLEAR REWARD ITEM]\n[STATE REWARD]\n`privilege_card` -1 100 123 0\n[/CLEAR REWARD ITEM]")));
            Equal(5,p.Stages[0].RewardDefinitionsOpaque[0].Atoms.Length);
        });
        Add("rejects unobserved plus-symbol expression",()=>Reject(Script(Phase("A",actions:"[SET]\n[hp]\n[+]\n[damage]"))));
        Add("rejects trailing unknown construct and interstage residual",()=>{
            Reject(Script()+"\n[FUTURE SUFFIX]\n1");
            Reject(Script().Replace("[/PHASE]\n[PHASE]","[/PHASE]\n[UNKNOWN GAP]\n[PHASE]"));
        });
        Add("rejects negative duration, overflow, malformed strings and unknown field",()=>{
            Reject(Script(Phase("A",actions:"[SET TIMER]\n500 101 -1")));
            Reject(Script(Phase("A",actions:"[SET]\n[hp]\n2147483648")));
            Reject(Script().Replace("`Alpha`","`Alpha"));
            Reject(Script().Replace("[PARTY MAX]","[UNKNOWN FIELD]"));
        });
        Add("timer family and raw keys are separate",()=>{
            var p=Compile(Script(Phase("A",actions:"[SET TIMER]\n500 13 1\n[RAID TIMER]\n500 13 2\n[RESET TIMER]\n500 13\n[RESET RAID TIMER]\n500 13")));
            var a=p.Stages[0].Rules[0].OrderedActions;
            Equal(new StageTimerKey(StageTimerFamily.Ordinary,500,13),((StageSetTimer)a[0]).Key);
            Equal(new StageTimerKey(StageTimerFamily.Raid,500,13),((StageSetTimer)a[1]).Key);
        });
        Add("source span hash normalizes CRLF and preserves lines",()=>{
            var p=Compile();var q=Compile(Script().Replace("\n","\r\n"));
            Equal(p.Stages[0].Source,q.Stages[0].Source);Equal(20,p.Stages[0].Source.StartLine);
        });
        Add("all shared and Prey action operand shapes are typed",()=>{
            string a="[SET]\n[flag]\n1\n[SET]\n[hp]\n[+]\n5\n[SET]\n[hp]\n[-]\n7\n[SET]\n[hp]\n[-]\n[damage]\n[ASSIGN]\n[hp]\n[damage]\n[SUB]\n[hp]\n[damage]\n[SET DUNGEON STATE]\n101 `close`\n[RESERVE DUNGEON STATE]\n101 `hide` 5\n[SET TIMER]\n0 101 100\n[RESET TIMER]\n0 101\n[RAID TIMER]\n0 101 20\n[RESET RAID TIMER]\n0 101\n[KICK OUT DUNGEON]\n101\n[KICK OUT DUNGEON NO PENALTY]\n101\n[KICK OUT DUNGEON CLEAR]\n101\n[RESERVE SPAWN]\n11 20\n[SPAWN]\n11\n[SLENIKON]\n[CLEAR PHASE]";
            var p=Compile(Script(Phase("A",actions:a)));Equal(19,p.Stages[0].Rules[0].OrderedActions.Length);
            Equal(true,p.RequiredMechanics.Contains(StageMechanic.PreySlenikon));
            Equal(StageSetOperation.Add,((StageSetSymbol)p.Stages[0].Rules[0].OrderedActions[1]).Operation);
        });
        Add("all Siroco and Ozma action variants preserve mechanics and four refs",()=>{
            var s=Compile(Script(Phase("A",actions:"[SET BOSS TYPE]\n[CHANGE BOSS TYPE]")),raid:6);
            Equal(true,s.RequiredMechanics.Contains(StageMechanic.SirocoBossType));
            string a="[SUB MAX]\n[hp]\n[pattern]\n[damage]\n[flag]\n[SANITY GAGE RECOVERY ALWAYS]\n[INIT SANITY]\n100\n[SET SANITY MAX]\n130\n[SANITY GAGE RECOVERY]\n[SANITY GAGE FULL RECOVERY]\n[OZMA PATTERN EMBLE ADVENT RANDOM PARTY]\n[OZMA PATTERN COUNTER START TIME]\n[OZMA LAST PATTERN START]";
            var p=Compile(Script(Phase("A",actions:a)),raid:7);Equal(9,p.Stages[0].Rules[0].OrderedActions.Length);
            var sub=(StageSubtractMax)p.Stages[0].Rules[0].OrderedActions[0];Equal(2,sub.MaxHp.Key);Equal(4,sub.PatternHp.Key);Equal(3,sub.FirstDamage.Key);Equal(1,sub.LastDamage.Key);
            Equal(true,p.RequiredMechanics.Contains(StageMechanic.OzmaSubtractMax));Equal(true,p.RequiredMechanics.Contains(StageMechanic.OzmaSanity));Equal(true,p.RequiredMechanics.Contains(StageMechanic.OzmaPatterns));
        });
        Add("all nine event forms and comparison predicates",()=>{
            string[] events={"[ON CHANGE DUNGEON STATE]\n101","[ON CHANGE SYMBOL]\n[hp]","[ON CLEAR DUNGEON]\n101","[ON ENTER DUNGEON]\n101","[ON ENTER MAP]\n999","[ON GIVEUP DUNGEON]\n101","[ON KICK OUT DUNGEON]\n101","[CHECK TIMER END]\n13 500","[CHECK RAID TIMER END]\n13 500"};
            foreach(var e in events) {var p=Compile(Script(Phase("A",trigger:e)));Equal(true,p.Stages[0].Rules[0].EventFilter is not null);}
            var q=Compile(Script(Phase("A",trigger:"[IF]\n[flag]\n1\n[IF]\n[hp]\n[<]\n2\n[IF]\n[hp]\n[<=]\n2\n[IF]\n[hp]\n[>]\n2\n[IF]\n[hp]\n[>=]\n2\n[CHECK DUNGEON TYPE INCOUNT]\n`synthetic type` 1")));
            Equal(6,q.Stages[0].Rules[0].AllPredicates.Length);
        });
        Add("preserves externally supplied archive receipt and definition presence",()=>{
            var receipt=new StageArchiveIdentity(Hash,1234);
            var p=new LocalRaidStageTextCompiler().Compile(3,"synthetic.etc",Script(Phase("A",extra:"[CONDITION FOR RANK]\n[/CONDITION FOR RANK]")),Hash,Symbols,Hash,receipt);
            Equal(receipt,p.Source.Archive);Equal(true,p.Stages[0].RankDefinitionsPresent);Equal(false,p.Stages[0].RewardDefinitionsPresent);
        });
        Add("stage-level dependencies include shared-HP configuration",()=>{
            var p=Compile(Script(prefix:"[BOSS HP SHARE DUNGEON]\n101\n[damage]\n[/BOSS HP SHARE DUNGEON]"),raid:6);
            Equal(true,p.Stages[0].RequiredMechanics.Contains(StageMechanic.SirocoSharedHp));
        });
        Add("rejects undeclared shared HP and mistyped ordinary dungeon",()=>{
            string shared="[BOSS HP SHARE DUNGEON]\n999\n[damage]\n[/BOSS HP SHARE DUNGEON]";
            try { Compile(Script(prefix:shared),raid:6);throw new Exception("accepted undeclared shared HP 999"); } catch(StageCompilationException) { }
            string typo=Script(prefix:shared.Replace("999","100000296",StringComparison.Ordinal)).Replace("[INDEX]\n101","[INDEX]\n100000269",StringComparison.Ordinal);
            try { Compile(typo,raid:6);throw new Exception("accepted mistyped ordinary shared HP 269 -> 296"); } catch(StageCompilationException) { }
        });
        Add("shared HP cannot borrow INDEX outside excluded DungeonInfo",()=>{
            string invalid=Script(prefix:"[BOSS HP SHARE DUNGEON]\n999\n[damage]\n[/BOSS HP SHARE DUNGEON]")+"\n[RAID PHASE OF HARDMODE]\n[INDEX]\n999\n[/RAID PHASE OF HARDMODE]";
            try { Compile(invalid,raid:6);throw new Exception("accepted unowned excluded INDEX"); } catch(StageCompilationException) { }
        });
        Add("duplicate ship PHASE rejects at second opening independent of tail size",()=>{
            string prefix="[SLENIKON]\n[CHANGE ACTION LIST]\n[PHASE]\n1 2 3 4\n[/PHASE]\n";
            foreach(int count in new[]{2,20000})
            {
                string suffix=string.Concat(Enumerable.Repeat("[PHASE]\n1 2 3 4\n[/PHASE]\n",count))+"[/CHANGE ACTION LIST]\n[/SLENIKON]";
                int secondOpeningLine=Script(prefix:prefix+suffix).Split('\n').Select((s,i)=>(s,i)).Where(x=>x.s=="[PHASE]").Skip(1).First().i+1;
                try { Compile(Script(prefix:prefix+suffix));throw new Exception("accepted duplicate animation phases"); }
                catch(StageCompilationException e) { if(!e.Message.StartsWith($"synthetic.etc:{secondOpeningLine}:",StringComparison.Ordinal))throw new Exception("did not reject at the second animation opening: "+e.Message); }
            }
        });
        Add("large nested PHASE input rejects at first nested opening",()=>{
            string prefix="[SLENIKON]\n[CHANGE ACTION LIST]\n"+string.Concat(Enumerable.Repeat("[PHASE]\n",20000))+string.Concat(Enumerable.Repeat("[/PHASE]\n",20000))+"[/CHANGE ACTION LIST]\n[/SLENIKON]";
            Reject(Script(prefix:prefix));
        });
        Add("compiles Anton (0) HP info, timers and open random hatchery",()=>{
            string p1=$$"""
                [PHASE]
                [PHASE NAME]
                `Phase1`
                [TITLE IMG]
                `synthetic.img` 1
                [DUNGEON INFO]
                [INDEX]
                210
                [HP INFO]
                [hp]
                100
                [INIT STATE]
                `open`
                [PARTY MAX]
                1
                [/DUNGEON INFO]
                [TRIGGER]
                [CHECK TIMER END]
                1 210
                [/TRIGGER]
                [BEHAVIOR]
                [SET TIMER]
                1 210 60
                [RESET TIMER]
                1 210
                [OPEN RANDOM HATCHERY]
                [CLEAR PHASE]
                [/BEHAVIOR]
                [/PHASE]
                """;
            var p=Compile(Script(first:p1),raid:0);
            Equal(100,p.Stages[0].Dungeons[0].HpBinding!.InitialValueRaw);
            Check.True(p.RequiredMechanics.Contains(StageMechanic.AntonMechanics));
            var setTimer=(StageSetTimer)p.Stages[0].Rules[0].OrderedActions[0];
            Equal(StageTimerFamily.Ordinary,setTimer.Key.Family);
            Equal(1,setTimer.Key.RawA);
            Equal(210,setTimer.Key.RawB);
            Check.True(p.Stages[0].Rules[0].OrderedActions[2] is StageAntonOpenRandomHatchery);
            Reject(Script(first:p1.Replace("[HP INFO]\n[hp]\n100\n","")),Symbols);
        });
        Add("compiles Luke (1) phase coin limit, lockout, destroy object, fail/end phase, reset sanctum and tail cleanup",()=>{
            string p1=$$"""
                [PHASE]
                [PHASE NAME]
                `Luke1`
                [TITLE IMG]
                `synthetic.img` 1
                [PHASE COIN LIMIT]
                10
                [DUNGEON INFO]
                [INDEX]
                5063
                [HP INFO]
                [hp]
                100
                [INIT STATE]
                `open`
                [PARTY MAX]
                1
                [DESTROY OBJECT INFO]
                [hp]
                [LOCKOUT TYPE]
                1 2
                [/DUNGEON INFO]
                [TRIGGER]
                [PHASE END]
                1
                [/TRIGGER]
                [BEHAVIOR]
                [SET]
                [hp]
                [+]
                5
                [RESET SANCTUM OBJECT]
                5063
                [FAIL PHASE]
                [PHASE END]
                1
                [CLEAR PHASE]
                [RESET TIMER]
                1 1
                [/BEHAVIOR]
                [/PHASE]
                """;
            var p=Compile(Script(first:p1),raid:1);
            Equal(10,p.Stages[0].CoinLimit);
            Check.True(p.RequiredMechanics.Contains(StageMechanic.LukeMechanics));
            Equal(6,p.Stages[0].Rules[0].OrderedActions.Length);
            Check.True(p.Stages[0].Rules[0].EventFilter is null);
            Check.True(p.Stages[0].Rules[0].AllPredicates[0] is StagePhaseEndCondition {ValueRaw:1});
            Check.True(p.Stages[0].Rules[0].OrderedActions[1] is StageLukeResetSanctumObject {Dungeon.Value:5063});
            Check.True(p.Stages[0].Rules[0].OrderedActions[2] is StageLukeFailPhase);
            Check.True(p.Stages[0].Rules[0].OrderedActions[3] is StageLukePhaseEnd {ValueRaw:1});
        });
        Add("compiles Fiendwar (2) 1-phase AREAS, area events, named timers, chess commands and Guide route",()=>{
            string normal=$$"""
                [PHASE MAX]
                1
                [RAID MEMBER MAX]
                8
                [RAID START MINIMUM MEMBER]
                1
                [WAITING ROOM]
                57 2
                [DISCONN MEMBER WAIT TIME]
                300
                [START DELAY TIME]
                3
                [PHASE TIME OVER]
                3600
                [PHASE BREAK TIME]
                0
                [MOVIE END TIME]
                1 2
                [PHASE]
                [PHASE NAME]
                `FW`
                [TITLE IMG]
                `synthetic.img` 1
                [AREA INFO]
                [AREA INDEX]
                2
                [WORLDMAP INDEX]
                10
                [DUNGEON INDEX]
                291100350
                [INIT STATE]
                [2 AREA STATE]
                `open`
                [MEMBER MAX]
                4
                [MOVE AVAILABLE MAP]
                3
                [/MOVE AVAILABLE MAP]
                [ALLY AREA]
                [/AREA INFO]
                [AREA INFO]
                [AREA INDEX]
                3
                [WORLDMAP INDEX]
                11
                [DUNGEON INDEX]
                291100351
                [INIT STATE]
                [3 AREA STATE]
                `enemy`
                [MEMBER MAX]
                4
                [MOVE AVAILABLE MAP]
                2
                [/MOVE AVAILABLE MAP]
                [/AREA INFO]
                [DUNGEON INFO]
                [INDEX]
                291100364
                [INIT STATE]
                `open`
                [PARTY MAX]
                1
                [/DUNGEON INFO]
                [TRIGGER]
                [ON CHANGE AREA STATE]
                2
                [CHECK AREA STATE]
                3 `enemy`
                [/TRIGGER]
                [BEHAVIOR]
                [CREATE ENEMY]
                3
                [CREATE MONSTERS]
                [CREATE MERCHANT]
                [MOVE ENEMY]
                3 2
                [WARNING ENEMY]
                2
                [BOSS PATTERN INIT]
                [FAIL FIENDWAR]
                [DELETE ALL ENEMY]
                [DELETE MONSTER]
                1
                [SET TIMER]
                `fw_line` 7 30
                [RESET TIMER]
                `fw_line` 7
                [/BEHAVIOR]
                [/PHASE]
                """;
            string fwSymbols=Symbols+"102\n[2 AREA STATE]\n103\n[3 AREA STATE]\n133\n[33 AREA STATE]\n";
            var fn=Compile(normal,symbols:fwSymbols,raid:2);
            Equal(1,fn.Stages.Length);Equal(2,fn.Stages[0].Areas.Length);
            Equal(null,fn.Stages[0].Dungeons[0].HpBinding);
            Check.True(fn.RequiredMechanics.Contains(StageMechanic.FiendwarMechanics));
            Check.True(fn.Symbols.ContainsKey("2 AREA STATE"));
            Check.True(fn.Symbols.ContainsKey("3 AREA STATE"));
            Equal(11,fn.Stages[0].Rules[0].OrderedActions.Length);
            Check.True(fn.Stages[0].Rules[0].OrderedActions[0] is StageFiendwarCreateEnemy {AreaIndex:3});
            Check.True(fn.Stages[0].Rules[0].OrderedActions[3] is StageFiendwarMoveEnemy {FromArea:3,ToArea:2});
            var namedTimer=(StageSetTimer)fn.Stages[0].Rules[0].OrderedActions[9];
            Equal(StageTimerFamily.Named,namedTimer.Key.Family);
            Equal("fw_line",namedTimer.Key.Name);
            Equal(7,namedTimer.Key.RawA);

            string guide=normal+"\n"+$$"""
                [SINGLE ENTRY COST]
                10309054 1
                [/SINGLE ENTRY COST]
                [SINGLE WAITING ROOM]
                57 33
                [SINGLE RAID TIME OVER]
                1800
                [SINGLE RAID PHASE]
                [PHASE NAME]
                `FW_G`
                [TITLE IMG]
                `synthetic.img` 1
                [AREA INFO]
                [AREA INDEX]
                33
                [WORLDMAP INDEX]
                10
                [DUNGEON INDEX]
                5356
                [INIT STATE]
                [33 AREA STATE]
                `open`
                [MEMBER MAX]
                1
                [MOVE AVAILABLE MAP]
                34
                [/MOVE AVAILABLE MAP]
                [ALLY AREA]
                [/AREA INFO]
                [TRIGGER]
                [IF]
                [flag]
                0
                [/TRIGGER]
                [BEHAVIOR]
                [SINGLE CREATE ENEMY]
                33 1
                [SINGLE CREATE MONSTER]
                33 2
                [/BEHAVIOR]
                [/SINGLE RAID PHASE]
                """;
            var fg=new LocalRaidStageTextCompiler().Compile(2,"synthetic.etc",guide,Hash,fwSymbols,Hash,LocalRaidMode.Guide);
            Equal(LocalRaidMode.Guide,fg.Mode);
            Equal(1,fg.Stages[0].Areas.Length);
            Equal(2,fg.Stages[0].Rules[0].OrderedActions.Length);
            Check.True(fg.Stages[0].Rules[0].OrderedActions[0] is StageFiendwarSingleCreateEnemy {AreaIndex:33,EnemyTypeRaw:1});
            Check.True(fg.Stages[0].Rules[0].OrderedActions[1] is StageFiendwarSingleCreateMonster {AreaIndex:33,EnemyTypeRaw:2});
        });
        foreach(var (name,body) in tests)
            yield return (name,()=>{body();return Task.CompletedTask;});
    }
}
