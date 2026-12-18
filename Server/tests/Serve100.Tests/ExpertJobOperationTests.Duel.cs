using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class ExpertJobOperationTests
{
    private static Task GiveUpDuelPage()
    {
        foreach(byte job in new byte[]{1,2,3,4})
        {
            var (account,assets,catalog)=Fixture(job);
            ushort own=LocalExpertJobSkills.SkillId(job),other=LocalExpertJobSkills.SkillId((byte)(job%4+1));
            var locks=Enumerable.Range(0,LocalSkillCommandLocks.Length).Select(index=>(byte)(index%251)).ToImmutableArray();
            var profile=account.Selected!.Gameplay with
            {
                Skills=[new(10,2,4),new(own,1,117),new(other,1,119)],CommandLocks=locks,
                SkillStyles=new(1,new([new(11,3,8),new(own,1,120),new(other,1,124)],17,2))
            };
            var entered=LocalSkillBuilds.InitializeDuel(profile);
            Check.True(entered.DuelSkills!.Skills.SequenceEqual(profile.Skills));
            Check.True(ReferenceEquals(entered,LocalSkillBuilds.InitializeDuel(entered)));
            profile=entered with {DuelSkills=entered.DuelSkills with
                {Skills=[new(12,4,6),new(own,1,135),new(other,1,140)],Sp=83,Tp=7}};
            var character=account.Selected with {Gameplay=profile};account=account with {Selected=character,Characters=[character]};
            catalog.Definition=catalog.Definition with {GiveUpCosts=[0],GiveUpClearQuests=[2702,2708,2710,2712]};
            var plan=Plan(account,assets,catalog,new(31,LocalExpertJobOperation.GiveUp));
            var result=plan.Character.Gameplay;
            Check.True(result.ExpertJob is null);
            Check.True(profile.DuelSkills!.Skills.Where(row=>row.Id!=own).SequenceEqual(result.DuelSkills!.Skills),
                "Giving up must remove the retired profession from the independently saved duel page");
            Check.Equal(profile.DuelSkills.Sp,result.DuelSkills.Sp);Check.Equal(profile.DuelSkills.Tp,result.DuelSkills.Tp);
            Check.Bytes(locks.ToArray(),result.DuelSkills.CommandLocks!.Value.ToArray());
            Check.Bytes(locks.ToArray(),result.CommandLocks!.Value.ToArray());
            foreach(byte page in new byte[]{0,1})
            {
                var before=LocalSkillStyles.Page(profile,page);var after=LocalSkillStyles.Page(result,page);
                Check.True(before.Skills.Where(row=>row.Id!=own).SequenceEqual(after.Skills));
                Check.Equal(before.Sp,after.Sp);Check.Equal(before.Tp,after.Tp);
            }
            LocalExpertJobOperations.ValidatePlan(account,assets,plan);
            var absent=profile with {DuelSkills=null};
            var noDuel=character with {Gameplay=absent};
            Check.True(Plan(account with {Selected=noDuel,Characters=[noDuel]},assets,catalog,new(32,LocalExpertJobOperation.GiveUp))
                .Character.Gameplay.DuelSkills is null);
            var existing=profile.DuelSkills with {Skills=profile.DuelSkills.Skills.Where(row=>row.Id!=own).ToImmutableArray()};
            var noGrant=character with {Gameplay=profile with {DuelSkills=existing}};
            Check.True(ReferenceEquals(existing,Plan(account with {Selected=noGrant,Characters=[noGrant]},assets,catalog,
                new(33,LocalExpertJobOperation.GiveUp)).Character.Gameplay.DuelSkills));
        }
        return Task.CompletedTask;
    }
}
