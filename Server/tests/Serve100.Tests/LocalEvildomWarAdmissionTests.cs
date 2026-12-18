using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEvildomWarAdmissionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Evildom admission debits thirty fatigue once and independently stores all five modes against shared 5428",Admission);
        yield return("Evildom admission rejects changed identities resources member counts fatigue and unrelated plan mutations",Refusals);
        yield return("Evildom admission retains complete canonical receipts and refuses missing tampered or orphan facts",Ledger);
        yield return("Evildom admission adopts day06 Thursday06 high water periods and never reopens allowance on clock rollback",Periods);
        yield return("Evildom unlimited admission exceeds byte counters preserves history and still charges fatigue",Unlimited);
        foreach(var test in ResetCases())yield return test;
    }
    private static Task Unlimited()
    {
        foreach(ushort id in new ushort[]{0,1,2,4,6})
        {
            var (account,assets)=Source();var mode=Mode(id);
            var prior=Commit(account,assets,LocalEvildomWarAdmissionRules.Plan(account,assets,Context(account,mode),mode,Now));
            account=prior.Account;assets=WithReset(prior.Assets,ResetReceipt(prior.Assets,Guid.NewGuid()));
            var revised=account.Selected! with {Revision=assets.Revision};account=account with {Selected=revised,Characters=[revised]};
            var history=assets.Receipts;
            var flag=typeof(LocalEvildomWarRules).GetProperty("UnlimitedChallenges");
            Check.True(flag is not null,"Evildom immutable rules must carry explicit unlimited challenge policy");flag!.SetValue(mode.Rules,true);
            for(int i=0;i<260;i++)
            {
                var player=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Fatigue=100}}};
                account=account with {Selected=player,Characters=[player]};var context=Context(account,mode);
                var planned=LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now);
                Check.Equal((ushort)70,planned.Character.Gameplay.Progression.Fatigue);
                var saved=Commit(account,assets,planned);account=saved.Account;assets=saved.Assets;
                LocalEvildomWarAdmissionRules.ValidateCommitted(account,assets,context,mode);
                Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now));
            }
            Check.True(history.All(row=>assets.Receipts[row.Key]==row.Value));
            Check.Equal((byte)1,LocalEvildomWarAdmissionRules.Read(assets,Now).DailyUsed);
        }
        return Task.CompletedTask;
    }
    internal static readonly DateTimeOffset Now=new(2026,11,13,12,0,0,TimeSpan.FromHours(8));
    private static Task Admission()
    {
        foreach(ushort id in new ushort[]{0,1,2,4,6})
        {
            var (account,assets)=Source();var mode=Mode(id);var context=Context(account,mode);
            var plan=LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now);
            Check.Equal((ushort)70,plan.Character.Gameplay.Progression.Fatigue);Check.Equal(3,plan.Assets.Receipts.Count);
            Check.Equal((byte)0,plan.Counts.DailyRemaining);Check.Equal((byte)0,plan.Counts.WeeklyRemaining);
            Check.Equal((uint)5428,plan.Receipt.IncountDungeonId);Check.Equal(account.Selected!.Revision,plan.Receipt.SourceRevision);
            LocalEvildomWarAdmissionRules.ValidatePlan(account,assets,context,mode,plan);
            var saved=Commit(account,assets,plan);
            Check.Equal(JsonSerializer.Serialize(plan.Receipt),JsonSerializer.Serialize(LocalEvildomWarAdmissionRules.ValidateCommitted(saved.Account,saved.Assets,context,mode)));
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(saved.Account,saved.Assets,context,mode,Now));
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(saved.Account,saved.Assets,Context(saved.Account,Mode(6)),Mode(6),Now));
            Check.Equal((byte)0,LocalEvildomWarAdmissionRules.Read(saved.Assets,Now).DailyRemaining);
            Check.Equal(0,saved.Assets.OculusGuideBindings.Length);
        }
        return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        var (account,assets)=Source();var mode=Mode(0);var context=Context(account,mode);
        foreach(var changed in new[]{context with {ChallengeId=Guid.Empty},context with {PartyGeneration=Guid.Empty},
            context with {PartyVersion=0},context with {SelectionGeneration=0},context with {Mode=2},
            context with {ResourceHash=new('D',64)},context with {Members=context.Members.RemoveAt(3)},
            context with {Members=context.Members.SetItem(3,context.Members[0])},
            context with {Members=context.Members.SetItem(0,context.Members[0] with {Epoch=2})}})
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(account,assets,changed,mode,Now));
        foreach(var character in new[]{account.Selected! with {Level=94},account.Selected! with {Gameplay=account.Selected.Gameplay with {Initialized=false}},
            account.Selected! with {Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=0}}},
            account.Selected! with {Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Fatigue=29}}}})
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(account with {Selected=character,Characters=[character]},assets,context,mode,Now));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(account with {Phase=LocalEntryPhase.TownReady},assets,context,mode,Now));
        var plan=LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now);
        foreach(var changed in new[]{plan with {Assets=plan.Assets with {Gold=1}},plan with {Assets=plan.Assets with {Owner=Guid.NewGuid()}},
            plan with {Assets=plan.Assets with {Epoch=2}},plan with {Assets=plan.Assets with {CharacterId=2}},
            plan with {Assets=plan.Assets with {Revision=plan.Assets.Revision+1}},plan with {Character=plan.Character with {Level=99}},
            plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {Progression=plan.Character.Gameplay.Progression with {Fatigue=71}}}},
            plan with {Receipt=plan.Receipt with {Seed=1234}},plan with {Counts=plan.Counts with {DailyRemaining=1}}})
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.ValidatePlan(account,assets,context,mode,changed));
        var saved=Commit(account,assets,plan);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.ValidateCommitted(saved.Account,saved.Assets,context with {Seed=123},mode));
        return Task.CompletedTask;
    }
    private static Task Ledger()
    {
        var (account,assets)=Source();var mode=Mode(2);var context=Context(account,mode);
        var plan=LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now);var saved=Commit(account,assets,plan);
        foreach(var pair in saved.Assets.Receipts)
        {
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(saved.Assets with {Receipts=saved.Assets.Receipts.Remove(pair.Key)},Now));
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(saved.Assets with {Receipts=saved.Assets.Receipts.SetItem(pair.Key,pair.Value with {Input=pair.Value.Input+" "})},Now));
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(saved.Assets with {Receipts=saved.Assets.Receipts.SetItem(pair.Key,pair.Value with {Revision=pair.Value.Revision+1})},Now));
        }
        foreach(var changed in new[]{plan.Receipt with {DailyOrdinal=2},plan.Receipt with {WeeklyOrdinal=2},plan.Receipt with {SourceRevision=8},
            plan.Receipt with {FatigueAfter=71},plan.Receipt with {PartyVersion=0},plan.Receipt with {Day=20261112}})
        {
            string input=JsonSerializer.Serialize(changed);
            var forged=saved.Assets with {Receipts=saved.Assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value with {Input=input})};
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Read(forged,Now));
        }
        return Task.CompletedTask;
    }
    private static Task Periods()
    {
        foreach(var (instant,day,week) in new (DateTimeOffset,long,long)[]{
            (new(2026,11,12,5,59,0,TimeSpan.FromHours(8)),20261111,20261105),
            (new(2026,11,12,6,0,0,TimeSpan.FromHours(8)),20261112,20261112),
            (new(2026,11,13,5,59,0,TimeSpan.FromHours(8)),20261112,20261112),
            (new(2026,11,13,6,0,0,TimeSpan.FromHours(8)),20261113,20261112)})
        {var actual=LocalEvildomWarAdmissionRules.Read(Source().Assets,instant);Check.Equal(day,actual.Day);Check.Equal(week,actual.Week);Check.Equal((byte)1,actual.DailyRemaining);}
        var (account,assets)=Source();var mode=Mode(6);var context=Context(account,mode);
        var saved=Commit(account,assets,LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now));
        var rollback=LocalEvildomWarAdmissionRules.Read(saved.Assets,Now.AddDays(-2));
        Check.Equal(20261113L,rollback.Day);Check.Equal(20261112L,rollback.Week);Check.Equal((byte)0,rollback.WeeklyRemaining);
        var tomorrow=LocalEvildomWarAdmissionRules.Read(saved.Assets,Now.AddDays(1));
        Check.Equal((byte)1,tomorrow.DailyRemaining);Check.Equal((byte)0,tomorrow.WeeklyRemaining);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(saved.Account,saved.Assets,Context(saved.Account,mode),mode,Now.AddDays(1)));
        var next=LocalEvildomWarAdmissionRules.Plan(saved.Account,saved.Assets,Context(saved.Account,mode),mode,Now.AddDays(7));
        var second=Commit(saved.Account,saved.Assets,next);Check.Equal(6,second.Assets.Receipts.Count);
        Check.Equal((byte)0,LocalEvildomWarAdmissionRules.Read(second.Assets,Now).DailyRemaining);
        return Task.CompletedTask;
    }
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Source(ushort id=1)
    {
        var character=new LocalCharacter(id,0,"Admission"+id,0,100,1,7,new(ImmutableDictionary<string,long>.Empty),1,1,0,0,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Fatigue=100,FatigueDay=20261113,Hp=100,Mp=100}}};
        var account=new LocalAccountSnapshot("cloud:"+id,Guid.NewGuid(),1,LocalEntryPhase.Selected,[character],character);
        return(account,new(account.OwnerGuid,account.Epoch,id,7,[]));
    }
    internal static LocalEvildomWarAdmissionContext Context(LocalAccountSnapshot account,LocalEvildomWarModeDefinition mode,
        ImmutableArray<LocalEvildomWarAdmissionPartyMember> members=default)
    {
        if(members.IsDefault)members=Enumerable.Range(1,mode.MemberCount).Select(i=>i==1?
            new LocalEvildomWarAdmissionPartyMember(account.Account,account.OwnerGuid,account.Epoch,account.Selected!.Id,3):
            new("cloud:"+(i+100),Guid.NewGuid(),1,(ushort)(i+100),3)).ToImmutableArray();
        return new(Guid.NewGuid(),1,Guid.NewGuid(),1,3,mode.Mode,42,members,mode.SourceHash);
    }
    internal static LocalEvildomWarModeDefinition Mode(ushort id)
    {
        var rules=new LocalEvildomWarRules {LimitTimeSeconds=3000,NeedFatigue=30,DailyEntryLimit=1,WeeklyEntryLimit=1,
            MovieTime=74,DisconnectWaitTime=300,DisconnectRetryItemId=10310974,IncountDungeonId=5428,
            RecruitingArea=new(67,1,891,291),WaitingArea=new(67,2,468,208),SwordDungeonBuffRate=15,
            ShieldDungeonBuffRate=15,ChallengeSwordDungeonBuffRate=30,ChallengeShieldDungeonBuffRate=30,SourceText="Synthetic",SourceHash=new('A',64)};
        LocalEvildomWarDungeonDefinition Dungeon(uint dungeon,int flag)
        {var room=new LocalDungeonRoom(0,0,dungeon,[]);return new(dungeon,flag,new(dungeon,95,0,0,0,room){Rooms=[room],ResourceHash=new('B',64)}){SourceText="Synthetic",SourceHash=new('B',64)};}
        return new(id,(byte)(id==4?100:95),(byte)(id is 0 or 1?4:1),Enumerable.Range(5416,5).Select(d=>Dungeon((uint)d,d==5416?1:0)).ToImmutableArray(),Dungeon(5421,0),rules,new('C',64));
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Commit(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEvildomWarAdmissionPlan plan)
    {
        long revision=before.Revision+1;
        var assets=plan.Assets with {Revision=revision,Receipts=plan.Assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
        return(LocalAssetsRules.ProposedGameplayAccount(account,before,plan.Character,assets),assets);
    }
}
