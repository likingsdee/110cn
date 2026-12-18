using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSkillStyleStateTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SkillStyle821 native C260 and independent N19 byte vectors",Wire);
        yield return("SkillStyle821 all actor notifications agree on durable unlock state",ActorOwnership);
        yield return("SkillStyle821 synthetic existing pages preserve independent builds",Pages);
        yield return("SkillStyle821 existing pages receive independent growth advancement and replacement",SharedGrowth);
        yield return("SkillStyle821 quest discounts and maximum refunds use every page paid ranks",QuestRefunds);
        yield return("SkillStyle821 ordinary command locks remain shared across page switches and duel independent",CommandLocks);
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is 10 or 20 or 30 or 40 or 41 or 50 or 70
            ?new LocalSkillDefinition(id,true,1,0,[10],[],[],[],[],id==10?[10,20,30]:id==30?[0]:id==70?[7]:[50],[],id==10?(byte)1:(byte)0,"SYNTHETIC-STYLE",id!=30)
                {TpCosts=id==30?[2,3]:[],QuestDiscount=id==20?new(400,[5,10]):null,
                    ThirdAwakeningRequirements=id==70?ImmutableDictionary<int,bool>.Empty.Add(2,true):ImmutableDictionary<int,bool>.Empty}:null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(10,1,0)];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow is 1 or 2;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)
        {
            var grants=ImmutableArray.CreateBuilder<LocalSkillRequirement>();
            if((growType&15)==1)grants.Add(new(40,1));
            if((growType&15)==2)grants.Add(new(41,1));
            if((growType>>4)>0)grants.Add(new(50,1));
            return grants.ToImmutable();
        }
    }
    private static LocalGameplayProfile Profile()=>new([new(10,3,9),new(20,2,1),new(30,2,2)],
        new(0,17,11,0,156,156,0,100,80),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(400,1)},true);
    private static LocalCharacter Character(LocalGameplayProfile? profile=null)=>new(1,0,"style",0,22,0,0,
        new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile??Profile()};
    // Handwritten synthetic state only. These balances and free-looking ranks
    // are test vectors, never a policy for the first purchase's second page.
    private static LocalGameplayProfile TwoPages(LocalGameplayProfile? profile=null)
        =>(profile??Profile()) with {SkillStyles=new(0,new([new(10,1,0)],152,16))};
    private static Task Wire()
    {
        var dto=LocalSkillStylePackets.ReadSwitch(Convert.FromHexString("0178563412"));
        Check.Equal((byte)1,dto.Current);Check.Equal(0x12345678u,dto.Checksum);
        Check.Bytes([1,0],LocalSkillStylePackets.Accepted(0));Check.Bytes([1,1],LocalSkillStylePackets.Accepted(1));
        Check.Bytes([0,19,0],LocalSkillsPackets.Rejected(19));
        Check.Throws<ProtocolException>(()=>LocalSkillStylePackets.Accepted(2));
        foreach(byte[] bad in new byte[][]{[],[0],[2,0,0,0,0],[1,0,0,0],[1,0,0,0,0,0]})
            Check.Throws<ProtocolException>(()=>LocalSkillStylePackets.ReadSwitch(bad));
        // Independent protobuf vector: page0 SP1/TP2, skill10 rank1 slot0;
        // page1 SP3/TP4, skill20 rank2 slot1. Both trees are length delimited.
        Check.Bytes(Convert.FromHexString("1E0000000813120C080110021A060800100A1801120C080310041A06080110141802"),
            LocalSkillsPackets.Skills(1,2,[new(0,10,1)],3,4,[new(1,20,2)]));
        Check.Throws<ProtocolException>(()=>LocalSkillsPackets.Skills(1,2,[new(0,10,1)],3,4,[new(1,20,2),new(1,30,1)]));
        return Task.CompletedTask;
    }
    private static Task Pages()
    {
        var skills=new Skills();var original=Profile();
        var character=Character(original);string before=JsonSerializer.Serialize(original);
        SkillError(1,()=>LocalSkillStyles.Switch(character.Gameplay,0));
        Check.Equal(before,JsonSerializer.Serialize(character.Gameplay));
        Check.True(ReferenceEquals(original,character.Gameplay));Check.True(character.Gameplay.SkillStyles is null);
        var pages=TwoPages(original);
        Check.True(original.Skills==pages.Skills);Check.Equal(original.Progression,pages.Progression);
        Check.Equal((byte)0,pages.SkillStyles!.Active);Check.Equal((ushort)152,pages.SkillStyles!.Other.Sp);
        Check.Equal((ushort)16,pages.SkillStyles!.Other.Tp);
        Check.True(pages.SkillStyles!.Other.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,1,0)}));
        Check.Equal((byte)255,LocalSkillStyles.NativeIndex(original));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidateTransition(original,pages));
        var switched=LocalSkillStyles.Switch(pages,0);
        Check.Equal((byte)1,switched.SkillStyles!.Active);Check.Equal((ushort)152,switched.Progression.Sp);
        Check.True(LocalItemRules.SameProfile(pages,LocalSkillStyles.Switch(switched,1)));
        LocalSkillStyles.ValidateTransition(pages,switched);
        SkillError(19,()=>LocalSkillStyles.Switch(switched,0));
        SkillError(1,()=>LocalSkillStyles.Switch(original,0));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,22,switched,new(0,0,[new(20,1,false)]),skills));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillResetRules.Reset(0,22,switched,0,skills));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.SwapSlots(0,switched,0,0,4,skills));
        var learned=LocalSkillsRules.Train(0,22,switched,new(1,0,[new(20,1,false)]),skills);
        var trained=switched with {Skills=learned.Skills,Progression=switched.Progression with {Sp=learned.Sp,Tp=learned.Tp}};
        Check.Equal((ushort)107,trained.Progression.Sp);Check.Equal((ushort)17,trained.SkillStyles!.Other.Sp);
        var moved=trained with {Skills=LocalSkillsRules.SwapSlots(0,trained,1,0,4,skills)};
        Check.Equal((ushort)4,moved.Skills.Single(s=>s.Id==10).Slot);
        Check.Equal((ushort)9,moved.SkillStyles!.Other.Skills.Single(s=>s.Id==10).Slot);
        var reset=LocalSkillResetRules.Reset(0,22,moved,1,skills);
        Check.Equal((ushort)152,reset.Sp);Check.Equal((ushort)16,reset.Tp);
        var page0=LocalSkillStyles.Page(moved,0);var page1=LocalSkillStyles.Page(moved,1);
        Check.Equal((ushort)17,page0.Sp);Check.Equal((ushort)107,page1.Sp);
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidateTransition(pages,pages with
            {SkillStyles=pages.SkillStyles! with {Other=pages.SkillStyles!.Other with {Sp=153}}}));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidateTransition(pages,switched with
            {Progression=switched.Progression with {Sp=153}}));
        var roundtrip=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(moved))!;
        Check.True(LocalItemRules.SameProfile(moved,roundtrip));
        return Task.CompletedTask;
    }
    private static Task ActorOwnership()
    {
        // Empty equipment gives independently bounded offsets: mode0's final
        // U16 / style U8 / flag U8 / U32, mode1 style at144, mode3 at133.
        // AF044 mode0 RVA03750B55 calls0374AC00 and treats 0 as unlocked;
        // later mode1/3 FF cannot undo that flag. Test the complete trio.
        var view=new LocalCharacterView(3,"style",0,22,0,1,new byte[92],true);
        foreach(byte style in new byte[]{255,0,1})
        {
            var current=view with {SkillStyle=style,SecondSkills=style==255?null:Array.Empty<LocalActorSkillView>()};
            var summary=LocalEntryPackets.Mode0(current);
            Check.Bytes(new byte[]{0,0,style,0,0,0,0,0},summary[^8..]);
            Check.Equal(style,LocalEntryPackets.Mode1(current)[145]);
            Check.Equal(style,LocalEntryPackets.Mode3(current)[134]);
        }
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(view with {SkillStyle=2}));
        return Task.CompletedTask;
    }
    private static Task SharedGrowth()
    {
        var skills=new Skills();var pages=LocalSkillBuilds.InitializeDuel(TwoPages());
        var switched=LocalSkillStyles.Switch(pages,0);
        var learned=LocalSkillsRules.Train(0,22,switched,new(1,0,[new(20,1,false)]),skills);
        var trained=switched with {Skills=learned.Skills,Progression=switched.Progression with {Sp=learned.Sp,Tp=learned.Tp}};
        var grown=LocalSkillBuilds.ApplyProgression(trained,trained.Progression with {Sp=127,Tp=17});
        Check.Equal((ushort)37,grown.SkillStyles!.Other.Sp);Check.Equal((ushort)12,grown.SkillStyles!.Other.Tp);
        Check.Equal((ushort)37,grown.DuelSkills!.Sp);Check.Equal((ushort)12,grown.DuelSkills!.Tp);
        LocalSkillStyles.ValidateTransition(trained,grown);
        var advanced=LocalSkillsRules.Advance(0,22,grown,1,skills);
        Check.True(advanced.Skills.Any(s=>s.Id==40));Check.True(advanced.SkillStyles!.Other.Skills.Any(s=>s.Id==40));
        Check.True(advanced.DuelSkills!.Skills.Any(s=>s.Id==40));
        var awakened=LocalSkillsRules.Advance(0,22,advanced,0x11,skills);
        Check.True(awakened.Skills.Any(s=>s.Id==50));Check.True(awakened.SkillStyles!.Other.Skills.Any(s=>s.Id==50));
        Check.True(awakened.DuelSkills!.Skills.Any(s=>s.Id==50));
        Check.True(LocalSkillBuilds.ForDuel(awakened).SkillStyles is null);
        var replacement=LocalClassReplacementSkills.Replace(0,22,advanced,2,skills);
        Check.Equal((ushort)172,replacement.Progression.Sp);Check.Equal((ushort)172,replacement.SkillStyles!.Other.Sp);
        Check.Equal((ushort)172,replacement.DuelSkills!.Sp);Check.Equal((ushort)17,replacement.Progression.Tp);
        Check.Equal((ushort)17,replacement.SkillStyles!.Other.Tp);Check.Equal((ushort)17,replacement.DuelSkills!.Tp);
        foreach(var page in new[]{LocalSkillStyles.Page(replacement,0),LocalSkillStyles.Page(replacement,1),replacement.DuelSkills!})
        {Check.True(page.Skills.Any(s=>s.Id==41));Check.True(page.Skills.All(s=>s.Id!=40));}
        var overflow=pages with {SkillStyles=pages.SkillStyles! with {Other=pages.SkillStyles!.Other with {Sp=ushort.MaxValue}}};
        Check.Throws<OverflowException>(()=>LocalSkillBuilds.ApplyProgression(overflow,overflow.Progression with {Sp=18}));
        return Task.CompletedTask;
    }
    private static Task QuestRefunds()
    {
        var skills=new Skills();var before=Profile() with {Quests=LocalQuestState.Empty};
        // Two distinct purchases of skill20: page0 paid50+50, page1 paid50.
        // Newly earned discounts refund15 and5 respectively, preserving each
        // handwritten page's independent saved balance.
        before=before with {SkillStyles=new(0,new([new(10,1,0),new(20,1,1)],117,16))};
        before=LocalSkillBuilds.InitializeDuel(before);
        var after=before with {Quests=Profile().Quests};
        var discounted=LocalSkillsRules.ApplyQuestEffects(0,22,before,after,[new(0,20,true,false)],skills);
        Check.Equal((ushort)32,discounted.Progression.Sp);Check.Equal((ushort)122,discounted.SkillStyles!.Other.Sp);
        Check.Equal((ushort)32,discounted.DuelSkills!.Sp);
        var capped=before with {Skills=[new(10,1,0),new(70,3,1)],Progression=before.Progression with {Sp=10},
            SkillStyles=new(0,new([new(10,1,0),new(70,2,1)],20,16)),DuelSkills=new([new(10,1,0),new(70,1,1)],30,11)};
        var refunded=LocalSkillsRules.ApplyQuestEffects(0,22,capped,capped,[new(0,70,false,true)],skills);
        Check.Equal((ushort)31,refunded.Progression.Sp);Check.Equal((ushort)34,refunded.SkillStyles!.Other.Sp);
        Check.Equal((ushort)37,refunded.DuelSkills!.Sp);
        Check.True(refunded.Skills.All(s=>s.Id!=70));Check.True(refunded.SkillStyles!.Other.Skills.All(s=>s.Id!=70));
        Check.True(refunded.DuelSkills!.Skills.All(s=>s.Id!=70));
        return Task.CompletedTask;
    }
    private static Task CommandLocks()
    {
        var first=Enumerable.Range(0,512).Select(i=>(byte)(i*13)).ToImmutableArray();
        var second=Enumerable.Range(0,512).Select(i=>(byte)(i*17+1)).ToImmutableArray();
        var pages=LocalSkillBuilds.InitializeDuel(TwoPages(Profile() with {CommandLocks=first}));
        Check.True(pages.SkillStyles!.Other.CommandLocks is null);
        var switched=LocalSkillStyles.Switch(pages,0);
        Check.Bytes(first.ToArray(),switched.CommandLocks!.Value.ToArray());
        var saved=LocalSkillCommandLocks.Save(switched,second);
        LocalSkillStyles.ValidateTransition(switched,saved);
        var restored=LocalSkillStyles.Switch(saved,1);
        Check.Bytes(second.ToArray(),restored.CommandLocks!.Value.ToArray());
        Check.Bytes(first.ToArray(),restored.DuelSkills!.CommandLocks!.Value.ToArray());
        Check.True(restored.SkillStyles!.Other.CommandLocks is null);
        var advanced=LocalSkillsRules.Advance(0,22,restored,1,new Skills());
        Check.True(advanced.SkillStyles!.Other.CommandLocks is null);
        Check.Bytes(second.ToArray(),LocalSkillStyles.Switch(advanced,0).CommandLocks!.Value.ToArray());
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.Validate(restored with
            {SkillStyles=restored.SkillStyles! with {Other=restored.SkillStyles!.Other with {CommandLocks=first}}}));
        return Task.CompletedTask;
    }
    private static void SkillError(ushort code,Action action)
    {
        try{action();}
        catch(LocalSkillRuleException ex){Check.Equal(code,ex.Code);return;}
        throw new InvalidOperationException("Expected a skill rule rejection");
    }
}
