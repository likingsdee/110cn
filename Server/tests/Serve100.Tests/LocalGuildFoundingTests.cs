using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGuildFoundingTests
{
    private sealed class Write(LocalGuildFoundingResult result):IPreparedLocalGuildFoundingWrite
    {
        public LocalSocialParticipant ProposedCreator=>result.Creator;
        public LocalSocialParticipant ProposedWitness=>result.Witness;
        public LocalGuildSnapshot Guild=>result.Guild;
        public void Commit(){}
        public void Dispose(){}
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Guild founding requires two complete owners and proposes master and witness membership with exact creator-only gold",Rules);}
    internal static LocalGuildFoundingPlan Fixture()
    {
        LocalSocialParticipant Person(string account,ushort id)
        {
            var actor=new LocalCharacter(id,0,"Actor"+id,0,100,1,0,new(ImmutableDictionary<string,long>.Empty),8,2,1,1,1,0,new('A',64))
                {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Progression=LocalProgressionState.Empty with{Hp=100}}};
            var owner=new LocalAccountSnapshot(account,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[actor],actor);
            var move=new LocalAssetMove(1,0,65,110,1,0,66,0,0,uint.MaxValue,0,0);
            return new(owner,new(owner.OwnerGuid,1,id,0,[],new(move,new(0,65,1,0,66),0)){Gold=1000000});
        }
        return new(Person("cloud:1",2),Person("cloud:2",3),"Founding","介绍\r\n欢迎认证",new(300000,new('A',64)));
    }
    private static Task Rules()
    {
        var plan=Fixture();LocalGuildFoundingRules.RequirePair(plan);
        var result=LocalGuildFoundingRules.Propose(plan,7);
        Check.Equal(700000L,result.Creator.Assets!.Gold);Check.Equal(1000000L,result.Witness.Assets!.Gold);
        Check.Equal(new LocalGuildMembership(7,plan.Name,1,1),result.Creator.Account.Selected!.Gameplay.Guild);
        Check.Equal(new LocalGuildMembership(7,plan.Name,5,1),result.Witness.Account.Selected!.Gameplay.Guild);
        Check.Equal(2,result.Guild.Members.Length);Check.Equal(plan.Introduction,result.Guild.Notice);
        Check.Equal<LocalAssetMoveReceipt?>(null,result.Creator.Assets.LastMove);Check.Equal(plan.Witness.Assets!.LastMove,result.Witness.Assets.LastMove);
        Check.Equal(1L,result.Creator.Account.Selected.Revision);Check.Equal(1L,result.Witness.Account.Selected.Revision);
        Check.True(LocalItemRules.SameAssets(plan.Creator.Assets!,result.Creator.Assets with{Gold=plan.Creator.Assets!.Gold}));
        Check.True(LocalItemRules.SameAssets(plan.Witness.Assets,result.Witness.Assets));
        foreach(string introduction in new[]{"\t",new string('A',81),"\u0000","\uFFFD","\uD800"})
            Check.Throws<InvalidDataException>(()=>LocalGuildFoundingRules.RequirePair(plan with{Introduction=introduction}));
        Check.True(LocalGuildFoundingRules.ValidIntroduction(new string('中',80)));
        foreach(var changed in new[]{plan with{Witness=plan.Creator},plan with{Creator=plan.Creator with{Assets=plan.Creator.Assets! with{Gold=299999}}},
            plan with{Witness=plan.Witness with{Assets=null}},plan with{Witness=plan.Witness with{Account=plan.Witness.Account with{Phase=LocalEntryPhase.TownLoading}}}})
            Check.Throws<InvalidDataException>(()=>LocalGuildFoundingRules.RequirePair(changed));
        foreach(uint id in new uint[]{0,uint.MaxValue})Check.Throws<InvalidDataException>(()=>LocalGuildFoundingRules.Propose(plan,id));
        using(var write=new Write(result))LocalGuildFoundingRules.ValidatePrepared(plan,write);
        LocalSocialParticipant Actor(LocalSocialParticipant person,Func<LocalCharacter,LocalCharacter> change)
        {
            var next=change(person.Account.Selected!);
            return person with{Account=person.Account with{Selected=next,Characters=person.Account.Characters.Select(actor=>actor.Id==next.Id?next:actor).ToImmutableArray()}};
        }
        var borrowedOwner=plan.Witness with{Account=plan.Witness.Account with{OwnerGuid=plan.Creator.Account.OwnerGuid},
            Assets=plan.Witness.Assets with{Owner=plan.Creator.Account.OwnerGuid}};
        Check.Throws<InvalidDataException>(()=>LocalGuildFoundingRules.RequirePair(plan with{Witness=borrowedOwner}));
        foreach(var changed in new[]{
            result with{Witness=result.Witness with{Assets=result.Witness.Assets with{Gold=result.Witness.Assets.Gold-1}}},
            result with{Creator=result.Creator with{Assets=result.Creator.Assets with{Cera=result.Creator.Assets.Cera+1}}},
            result with{Witness=result.Witness with{Assets=result.Witness.Assets with{Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add("fake",new("fake","i","r"))}}},
            result with{Witness=Actor(result.Witness,actor=>actor with{Stats=new(actor.Stats.Values.Add("unexpected",1))})},
            result with{Creator=Actor(result.Creator,actor=>actor with{Level=99})},
            result with{Guild=result.Guild with{Notice="changed"}},result with{Guild=result.Guild with{Progress=result.Guild.Progress with{GuildPoints=1}}},
            result with{Witness=result.Witness with{Assets=result.Witness.Assets with{LastMove=null}}}})
        {using var forged=new Write(changed);Check.Throws<InvalidDataException>(()=>LocalGuildFoundingRules.ValidatePrepared(plan,forged));}
        return Task.CompletedTask;
    }
}
