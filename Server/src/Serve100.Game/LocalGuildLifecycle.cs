using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalGuildLifecycleOperation {Join,Leave,Kick,Grade,Delegate,Dissolve,Approve}
public sealed record LocalGuildLifecyclePlan(LocalGuildSnapshot Guild,ushort Actor,ushort Target,
    LocalGuildLifecycleOperation Operation,byte Grade,ImmutableArray<LocalSocialParticipant> Participants)
{public Guid Application {get;init;}}
public interface IPreparedLocalGuildLifecycleWrite:IDisposable
{
    ImmutableArray<LocalSocialParticipant> ProposedParticipants {get;}
    LocalGuildSnapshot? Guild {get;}
    void Commit();
}
public interface ILocalGuildLifecycleStore:ILocalGuildStore,ILocalGuildApplicationStore
{
    ValueTask<IPreparedLocalGuildLifecycleWrite> PrepareGuildLifecycleAsync(LocalGuildLifecyclePlan plan,CancellationToken token);
}
// A single recipient session owns one bounded invitation. Epoch and selected
// character fencing makes reconnect/reselection invalidate an outstanding offer.
public sealed record LocalGuildInvitation(Guid Inviter,long InviterEpoch,ushort InviterCharacter,
    Guid Recipient,long RecipientEpoch,ushort RecipientCharacter,uint Guild,long Expires):IModuleState;
public static class LocalGuildLifecycleRules
{
    public static ImmutableDictionary<ushort,LocalGuildMembership?> Changes(LocalGuildLifecyclePlan plan)
    {
        var guild=plan.Guild;
        LocalGuildGrowthRules.Validate(guild.Progress);
        if(guild.Id is 0 or uint.MaxValue||guild.Members.Length<1||guild.Members.Length>guild.Progress.MemberCapacity||guild.Members.Count(m=>m.Grade==1)!=1
            ||guild.Members.Select(m=>m.Id).Distinct().Count()!=guild.Members.Length
            ||plan.Participants.Select(p=>p.Account.Account).Distinct(StringComparer.Ordinal).Count()!=plan.Participants.Length)
            throw new InvalidDataException("Guild lifecycle requires one complete current guild and distinct account owners");
        var actor=Character(plan,plan.Actor);var target=Character(plan,plan.Target);
        var actorAccount=plan.Participants.Single(p=>p.Account.Characters.Any(c=>c.Id==plan.Actor)).Account;
        LocalEquipmentCraftRules.RequireTown(actorAccount);
        if(actorAccount.Selected?.Id!=actor.Id||actor.Gameplay.Guild?.Id!=guild.Id)
            throw new InvalidDataException("Guild actor must be its current ready selected member");
        foreach(var member in guild.Members)
        {
            var known=plan.Participants.SelectMany(p=>p.Account.Characters).SingleOrDefault(c=>c.Id==member.Id);
            if(known is not null&&known.Gameplay.Guild!=new LocalGuildMembership(guild.Id,guild.Name,member.Grade,guild.Mark))
                throw new InvalidDataException("Guild member projection differs from the authorized roster");
        }
        byte actorGrade=guild.Members.Single(m=>m.Id==actor.Id).Grade;
        var changes=ImmutableDictionary.CreateBuilder<ushort,LocalGuildMembership?>();
        LocalGuildMembership Membership(byte grade)=>new(guild.Id,guild.Name,grade,guild.Mark);
        bool same=actor.Id==target.Id;
        switch(plan.Operation)
        {
            case LocalGuildLifecycleOperation.Join:
            case LocalGuildLifecycleOperation.Approve:
                var recipient=plan.Participants.Single(p=>p.Account.Characters.Any(c=>c.Id==target.Id));
                if(plan.Operation==LocalGuildLifecycleOperation.Join)
                {
                    LocalEquipmentCraftRules.RequireTown(recipient.Account);
                    if(recipient.Account.Selected?.Id!=target.Id)throw new InvalidDataException("Invitation requires the selected recipient");
                }
                else if(plan.Application==Guid.Empty)throw new InvalidDataException("Guild approval requires the current application");
                if(actorGrade is not (1 or 2)||same||target.Gameplay.Guild is not null
                    ||guild.Members.Any(m=>m.Id==target.Id)||guild.Members.Length>=guild.Progress.MemberCapacity)
                    throw new InvalidDataException("Guild invitation is no longer eligible or guild is full");
                changes.Add(target.Id,Membership(4));break;
            case LocalGuildLifecycleOperation.Leave:
                if(!same||actorGrade==1)throw new InvalidDataException("Guild master must delegate or dissolve before leaving");
                changes.Add(actor.Id,null);break;
            case LocalGuildLifecycleOperation.Kick:
                var kicked=guild.Members.SingleOrDefault(m=>m.Id==target.Id);
                if(same||actorGrade is not (1 or 2)||kicked is null||kicked.Grade<=actorGrade)
                    throw new InvalidDataException("Guild expulsion target or permission is invalid");
                changes.Add(target.Id,null);break;
            case LocalGuildLifecycleOperation.Grade:
                if(same||actorGrade!=1||plan.Grade is <2 or >5||!guild.Members.Any(m=>m.Id==target.Id&&m.Grade!=1)
                    ||plan.Grade==2&&guild.Members.Count(m=>m.Grade==2&&m.Id!=target.Id)>=5)
                    throw new InvalidDataException("Guild appointment target grade or permission is invalid");
                changes.Add(target.Id,Membership(plan.Grade));break;
            case LocalGuildLifecycleOperation.Delegate:
                if(same||actorGrade!=1||!guild.Members.Any(m=>m.Id==target.Id&&m.Grade==2))
                    throw new InvalidDataException("Guild delegation requires the current master and a vice master");
                changes.Add(actor.Id,Membership(2));changes.Add(target.Id,Membership(1));break;
            case LocalGuildLifecycleOperation.Dissolve:
                if(!same||actorGrade!=1)throw new InvalidDataException("Only the guild master can dissolve a guild");
                foreach(var member in guild.Members){_=Character(plan,member.Id);changes.Add(member.Id,null);}break;
            default:throw new InvalidDataException("Unknown guild lifecycle operation");
        }
        return changes.ToImmutable();
    }
    public static LocalCharacter Character(LocalGuildLifecyclePlan plan,ushort id)
        =>plan.Participants.SelectMany(p=>p.Account.Characters).SingleOrDefault(c=>c.Id==id)
            ??throw new InvalidDataException("Guild participant character is absent");
    public static bool SameGuild(LocalGuildSnapshot a,LocalGuildSnapshot b)
        =>a.Id==b.Id&&a.Name==b.Name&&a.Mark==b.Mark&&a.Members.SequenceEqual(b.Members);
}
