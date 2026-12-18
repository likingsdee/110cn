using System.Collections.Immutable;
using Serve100.Game;



namespace Serve100.Tests;

internal static class RaidPreyReturnOwnerSources
{
    internal static StageProgram Program(bool zeroTail=false,bool externalClock=false,bool zeroCycle=false,bool returnPhase=false,bool returnCycle=false)
    {
        var p=PreyProgram();var at=Span();
        var rules=ImmutableArray.Create<StageRule>(
            new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,new(4988),at),[],[new StagePreyReserveSpawn(4993,180,at),new StagePreyReserveSpawn(4994,180,at),new StageSetTimer(new(StageTimerFamily.Ordinary,500,777),1,at)],at),
            new StageRule(1,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,4993),at),[],[new StagePreySpawn(4993,at)],at),
            new StageRule(2,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,4994),at),[],[new StagePreySpawn(4994,at)],at),
            new StageRule(3,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,777),at),[],[new StageSetSymbol(p.Symbols["SLENIKON INVINCIBILITY"],StageSetOperation.AssignConstant,new StageConstantOperand(1),at)],at),
            new StageRule(4,new StageSymbolChangedEvent(p.Symbols["HP_4988"],at),[new StageSymbolComparison(p.Symbols["HP_4988"],StageComparison.Equal,0,at)],[new StageSetTimer(new(StageTimerFamily.Ordinary,500,888),99,at)],at),
            new StageRule(5,new StageDungeonEvent(StageDungeonEventKind.StateChanged,new(4988),at),[new StageDungeonStateEquals(new(4988),StageDungeonState.Cleared,at)],[new StageSetTimer(new(StageTimerFamily.Ordinary,500,889),99,at)],at),
            new StageRule(6,new StageDungeonEvent(StageDungeonEventKind.Cleared,new(4988),at),[],[new StageSetDungeonState(new(4988),StageDungeonState.Closed,at)],at));
        var position=p.Symbols["4993 MAGIC TOWER SPAWN POSITION"];var deadline=p.Symbols["4993 MAGIC TOWER SPAWN TIME"];
        rules=rules.Add(new StageRule(7,new StageDungeonEvent(StageDungeonEventKind.GaveUp,new(4988),at),[],[
            new StageSetSymbol(position,StageSetOperation.AssignConstant,new StageConstantOperand(0),at),
            new StageSetSymbol(deadline,StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StagePreyReserveSpawn(4993,360,at)],at));
        if(zeroTail)rules=rules.SetItem(7,rules[7] with {OrderedActions=rules[7].OrderedActions.Add(new StageReserveDungeonState(new(4991),StageDungeonState.Hidden,0,at))});
        if(returnPhase)rules=rules.SetItem(7,rules[7] with {OrderedActions=rules[7].OrderedActions.Add(new StageClearPhase(at))});
        if(returnCycle)
        {
            var cycle=new StageTimerKey(StageTimerFamily.Ordinary,500,999);
            rules=rules.SetItem(7,rules[7] with {OrderedActions=rules[7].OrderedActions.Add(new StageSetTimer(cycle,0,at))});
            rules=rules.Add(new StageRule(8,new StageTimerEndedEvent(cycle,at),[],[new StageSetTimer(cycle,0,at)],at));
        }
        if(zeroTail)rules=rules.SetItem(6,rules[6] with {OrderedActions=rules[6].OrderedActions.Add(new StageReserveDungeonState(new(4991),StageDungeonState.Hidden,0,at))});
        if(externalClock)rules=rules.SetItem(3,rules[3] with {OrderedActions=rules[3].OrderedActions.Add(new StageClearPhase(at))});
        if(zeroCycle)rules=rules.SetItem(3,rules[3] with {OrderedActions=rules[3].OrderedActions.Add(new StageSetTimer(new(StageTimerFamily.Ordinary,500,777),0,at))});
        return p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=rules,PurePredicateRuleOrdinals=[]})};
    }
    internal static StageSourceSpan Span(string path="initialization-fixture.etc",int first=1,int last=10000)
        =>new(path,first,last,new('A',64));
    internal static StageProgram Fixture(byte type=6,int count=2,int nameLength=0)
    {
        var at=Span();var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol Symbol(int key,string name){var value=new StageSymbol(key,name);symbols.Add(name,value);return value;}
        var dungeons=Enumerable.Range(0,count).Select(n=>new StageDungeonDefinition(new(1000+n),null,
            new(Symbol(100+n,"HP_"+n+new string('x',nameLength)),n+5),n%2==0?StageDungeonState.Open:StageDungeonState.Closed,
            1,null,null,null,null,at)).ToImmutableArray();
        var secondHp=Symbol(900,"PHASE2_HP");
        var first=new StageDefinition(0,"phase0",new("fixture.img",0),null,dungeons,[],[],[],[],[],[],at);
        var second=new StageDefinition(1,"phase1",new("fixture.img",0),null,[new(new(9000),null,new(secondHp,7),StageDungeonState.Hidden,1,null,null,null,null,Span(first:10001,last:20000))],[],[],[],[],[],[],Span(first:10001,last:20000));
        return new(type,new(at.ResourcePath,new('B',64),new('C',64),at.ResourcePath+".symbol",new('D',64),new('E',64)){Archive=new(new('F',64),1000)},symbols.ToImmutable(),
            new(2,[3600,3600],3600,0,15,[0,0,0,0],null,12,3,1,[59,2],300,[]),new(null,[],[],[],[],[]),[first,second],[]);
    }
    internal static StageProgram PreyProgram()
    {
        var at=Span();var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol Sym(int key,string name){var value=new StageSymbol(key,name);symbols.Add(name,value);return value;}
        foreach(var (key,name) in new (int,string)[]{(201,"SLENIKON HP"),(202,"SLENIKON SPEED"),(203,"SLENIKON FROM AREA"),(204,"SLENIKON TO AREA"),(205,"SLENIKON ARRIVAL TIME"),(206,"SLENIKON INVINCIBILITY"),(207,"SLENIKON ARMOR LEVEL"),(220,"4993 MAGIC TOWER SPAWN POSITION"),(221,"4993 MAGIC TOWER SPAWN TIME"),(222,"4994 MAGIC TOWER SPAWN POSITION"),(223,"4994 MAGIC TOWER SPAWN TIME")})Sym(key,name);
        for(int n=1;n<=20;n++){Sym(300+n,$"AREA_{n}");Sym(400+n,$"AREA_{n}_DGN_TYPE");}
        var first=ImmutableArray.CreateBuilder<StageDungeonDefinition>();int hp=50;
        foreach(var (id,type,rate) in new (int,string,int?)[]{(4988,"slenikon defence",200),(4989,"slenikon defence",200),(4990,"slenikon defence",100),(4991,"garden",null),(4992,"garden",null),(4993,"magic tower",null),(4994,"magic tower",null),(4995,"sanctuary",null),(4996,"sanctuary",null),(4997,"sanctuary",null),(4998,"sanctuary",null)})first.Add(new(new(id),type,new(Sym(hp++,$"HP_{id}"),type=="slenikon defence"?9999:1),StageDungeonState.Open,1,rate,null,null,null,at));
        var second=ImmutableArray.CreateBuilder<StageDungeonDefinition>();
        foreach(var (id,type,state) in new (int,string?,StageDungeonState)[]{(4999,null,StageDungeonState.Closed),(5001,null,StageDungeonState.Closed),(5002,"big garden",StageDungeonState.Open),(5003,"boss",StageDungeonState.Open)})second.Add(new(new(id),type,new(Sym(hp++,$"HP_{id}"),9999),state,1,null,null,null,null,at));
        StageRule Rule(params StageAction[] actions)=>new(0,null,[],actions.ToImmutableArray(),at);
        var p=Fixture(3);
        var p0=new StageDefinition(0,"phase0",new("fixture.img",0),null,first.ToImmutable(),[],[],[Rule(new StagePreyReserveSpawn(4993,180,at),new StagePreyReserveSpawn(4994,180,at),new StagePreySpawn(4993,at),new StagePreySpawn(4994,at))],[0],[],[StageMechanic.PreySpawn,StageMechanic.PreySlenikon],at);
        var actions=new[]{(317,5002),(318,4999),(319,5001),(320,5003)}.Select(pair=>(StageAction)new StageSetSymbol(symbols[$"AREA_{pair.Item1-300}"],StageSetOperation.AssignConstant,new StageConstantOperand(pair.Item2),at)).ToArray();
        p0=p0 with {Rules=[Rule(new StagePreyReserveSpawn(4993,180,at),new StagePreyReserveSpawn(4994,180,at),new StagePreySpawn(4993,at),new StagePreySpawn(4994,at),new StageSetSymbol(symbols["4993 MAGIC TOWER SPAWN POSITION"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StageSetSymbol(symbols["4993 MAGIC TOWER SPAWN TIME"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StageSetSymbol(symbols["4994 MAGIC TOWER SPAWN POSITION"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StageSetSymbol(symbols["4994 MAGIC TOWER SPAWN TIME"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StagePreyReserveSpawn(4993,360,at),new StagePreyReserveSpawn(4994,360,at))]};
        var p1=new StageDefinition(1,"phase1",new("fixture.img",0),null,second.ToImmutable(),[],[],[Rule(actions)],[0],[],[],at);
        return p with {Symbols=symbols.ToImmutable(),Special=p.Special with {PreyShip=new(10000,[2,17],1300,2000,0,[6000,2000],[],at)},Stages=[p0,p1],RequiredMechanics=[StageMechanic.PreySpawn,StageMechanic.PreySlenikon]};
    }
}
