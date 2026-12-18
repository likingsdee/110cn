using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class DuelTrainingSkillsTests
{
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Duel training skill reset learning and shortcuts preserve ordinary paid ranks and point balances",ProjectionRules);
        yield return("Duel training skill projection binds the owner resource and unique acceptance through stage0 completion",Ownership);
        yield return("Duel training static skill admission stays exclusive while high ranks use the actual character level",CharacterLevelAndStaticGate);
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>job==0?[new(1,1,0)]:[];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>
            job==0&&growType==1&&level>=20?level>=80?[new(2,1),new(6,1),new(7,1),new(8,2)]:[new(2,1),new(6,1),new(7,1)]:[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is >=1 and <=8?
            new(id,true,id switch{4=>40,6=>35,7=>50,_=>1},id==3?2:0,id==3?[100]:[10],[],[],[],[],[10],[],id is 1 or 2?(byte)1:(byte)0,Hash)
            {OrdinarySp=id!=5,TpCosts=id==5?[1]:[],Costs=id==5?[0]:[10]}:null;
    }
    private static LocalQuestDefinition Quest(ushort id=2672)=>LocalQuestCatalog.Parse(id,LocalGameplayRulesTests.MeetNpc) with
    {Kind=LocalQuestKind.DuelTraining,Subtype=-1,Data=[1,1,1,id==2672?0:1],Hash=Hash,MinimumLevel=50,MaximumLevel=100,Required=[],UnsupportedReason=null};
    private static LocalCharacter Character(ushort id=2672)
    {
        var active=new LocalActiveQuest(Hash,[1,1,1],ImmutableHashSet.Create("duel-accept:"+Guid.NewGuid().ToString("N")));
        return new(1,0,"SYNTHETIC",0,100,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,Hash)
        {Gameplay=new([new(1,4,8),new(2,3,102)],new(123,77,9,1,100,156,0,100,100),
            LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,active)},true)};
    }
    private static Task ProjectionRules()
    {
        var catalog=new Skills();var character=Character();var ordinary=character.Gameplay;
        var basic=LocalDuelTrainingSkillRules.Reset(character,2672,catalog);
        Check.Equal((ushort)10770,basic.Progression.Sp);Check.Equal((ushort)0,basic.Progression.Tp);
        Check.Equal((byte)1,basic.Skills.Single(s=>s.Id==1).Level);Check.Equal((byte)1,basic.Skills.Single(s=>s.Id==2).Level);
        var learned=LocalDuelTrainingSkillRules.Train(0,character.Level,2672,basic,0,new(0,3,[new(3,2,false)]),catalog);
        Check.Equal((byte)3,learned.Mode);Check.Equal((ushort)10750,learned.Sp);Check.Equal((ushort)0,learned.Tp);
        Check.Equal((byte)2,learned.Skills.Single(s=>s.Id==3).Level);
        Check.Throws<LocalSkillRuleException>(()=>LocalDuelTrainingSkillRules.Train(0,character.Level,2672,basic,0,new(0,3,[new(4,1,false)]),catalog));
        var advanced=LocalDuelTrainingSkillRules.Reset(character,2674,catalog);
        Check.Equal((byte)1,LocalDuelTrainingSkillRules.Train(0,character.Level,2674,advanced,0,new(0,3,[new(4,1,false)]),catalog).Skills.Single(s=>s.Id==4).Level);
        foreach(var request in new[]{new LocalSkillTrainingRequest(1,3,[new(3,1,false)]),new(0,2,[new(3,1,false)]),new(0,3,[new(5,1,false)]),new(0,3,[])})
            Check.Throws<LocalSkillRuleException>(()=>LocalDuelTrainingSkillRules.Train(0,character.Level,2672,basic,0,request,catalog));
        var moved=LocalDuelTrainingSkillRules.Swap(0,basic,0,new(0,0,1,-1,2),catalog);
        Check.Equal((ushort)1,moved.Skills.Single(s=>s.Id==1).Slot);Check.Equal((ushort)0,basic.Skills.Single(s=>s.Id==1).Slot);
        foreach(var command in new[]{new LocalSkillSlotCommand(1,0,1,-1,2),new(0,0,1,0,2),new(0,0,1,-1,0)})
            Check.Throws<LocalSkillRuleException>(()=>LocalDuelTrainingSkillRules.Swap(0,basic,0,command,catalog));
        Check.True(ReferenceEquals(ordinary,character.Gameplay));Check.Equal((ushort)77,ordinary.Progression.Sp);Check.Equal((ushort)9,ordinary.Progression.Tp);
        Check.Equal(new LocalLearnedSkill(1,4,8),ordinary.Skills.Single(s=>s.Id==1));
        Check.Throws<InvalidDataException>(()=>LocalDuelTrainingSkillRules.Reset(character,2673,catalog));
        return Task.CompletedTask;
    }
    private static Task CharacterLevelAndStaticGate()
    {
        var catalog=new Skills();var character=Character();var basic=LocalDuelTrainingSkillRules.Reset(character,2672,catalog);
        Check.True(!basic.Skills.Any(row=>row.Id is 6 or 7));Check.Equal((byte)2,basic.Skills.Single(row=>row.Id==8).Level);
        var highRank=LocalDuelTrainingSkillRules.Train(0,100,2672,basic,0,new(0,3,[new(3,50,false)]),catalog);
        Check.Equal((byte)50,highRank.Skills.Single(row=>row.Id==3).Level);Check.Equal((ushort)10270,highRank.Sp);
        Check.Throws<LocalSkillRuleException>(()=>LocalDuelTrainingSkillRules.Train(0,50,2672,basic,0,new(0,3,[new(3,50,false)]),catalog));
        Check.Throws<LocalSkillRuleException>(()=>LocalDuelTrainingSkillRules.Train(0,100,2672,basic,0,new(0,3,[new(6,1,false)]),catalog));
        var advanced=LocalDuelTrainingSkillRules.Reset(character,2674,catalog);
        Check.True(advanced.Skills.Any(row=>row.Id==6)&&!advanced.Skills.Any(row=>row.Id==7));
        Check.Equal((byte)2,LocalDuelTrainingSkillRules.Train(0,100,2674,advanced,0,new(0,3,[new(6,1,false)]),catalog).Skills.Single(row=>row.Id==6).Level);
        Check.Throws<LocalSkillRuleException>(()=>LocalDuelTrainingSkillRules.Train(0,100,2674,advanced,0,new(0,3,[new(7,1,false)]),catalog));
        Check.Equal((byte)2,advanced.Skills.Single(row=>row.Id==8).Level);
        return Task.CompletedTask;
    }
    private static Task Ownership()
    {
        var character=Character();var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,3,LocalEntryPhase.Selected,[character],character);
        var active=character.Gameplay.Quests.Active[2672];var quests=new LocalGameplayRulesTests.QuestCatalog(Quest());
        var state=new LocalDuelTrainingSkills(owner,3,character.Id,2672,Hash,LocalQuestDuelTraining.AcceptanceKey(active),
            LocalDuelTrainingSkillRules.Reset(character,2672,new Skills()));
        Check.True(state.Current(account)&&state.Current(account,quests));
        Check.True(!state.Current(account with {OwnerGuid=Guid.NewGuid()})&&!state.Current(account with {Epoch=4}));
        Check.True(!state.Current(account with {Phase=LocalEntryPhase.TownReady})&&!state.Current(account with {Selected=character with {Id=2}}));
        Check.True(!state.Current(account,new LocalGameplayRulesTests.QuestCatalog(Quest() with {Hash=new string('B',64)})));
        var progressed=LocalQuestDuelTraining.Advance(character,Quest(),0);
        Check.True(state.Current(account with {Selected=progressed},quests));
        Check.True(ReferenceEquals(progressed,LocalQuestDuelTraining.Advance(progressed,Quest(),0)));
        var replacement=active with {Receipts=ImmutableHashSet.Create("duel-accept:"+Guid.NewGuid().ToString("N"))};
        var changed=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=character.Gameplay.Quests.Active.SetItem(2672,replacement)}}};
        Check.True(!state.Current(account with {Selected=changed}));
        changed=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}};
        Check.True(!state.Current(account with {Selected=changed}));
        Check.True(!(state with {Tree=2}).Current(account));
        return Task.CompletedTask;
    }
}
