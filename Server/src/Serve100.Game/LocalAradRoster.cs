using System.Collections.Immutable;

namespace Serve100.Game;

public readonly record struct LocalAradMember(uint Server,uint Character,uint Mercenary);
public sealed record LocalAradUnit(LocalAradMember Member,string Name,byte Grade,byte Job,byte Grow,uint Level,
    uint Experience,uint Power,uint RewardLevel,uint ReadyAt);

public sealed record LocalAradRoster(ImmutableArray<LocalAradUnit> Characters,ImmutableArray<LocalAradUnit> Mercenaries)
{
    public LocalAradUnit Require(LocalAradMember member)
    {
        if(member==default||(member.Character==0)==(member.Mercenary==0))
            throw new InvalidDataException("Invalid Arad member identity");
        var rows=member.Character!=0?Characters:Mercenaries;
        return rows.SingleOrDefault(row=>row.Member==member)
            ??throw new InvalidDataException("Arad member does not belong to this account and server");
    }

    public void ValidateMembers(IEnumerable<LocalAradMember> members)
    {
        var seen=new HashSet<LocalAradMember>();
        foreach(var member in members)
        {
            if(member==default)continue;
            Require(member);
            if(!seen.Add(member))throw new InvalidDataException("Arad party contains a repeated member");
        }
    }
}
