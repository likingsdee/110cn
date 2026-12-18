using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeiyangPartyResources(ILocalWeiyangDungeonCatalog Dungeons,ILocalWeiyangRuntimeCatalog Runtime,
    ILocalWeiyangOddCatalog Odd,ILocalWeiyangAssetCatalog Templates);

public sealed record LocalWeiyangPartyProof(Guid Generation,ushort Leader,ImmutableArray<ushort> Characters,ImmutableArray<byte> Slots)
{
    public static LocalWeiyangPartyProof From(LocalPartyRoster roster)=>new(roster.Generation,
        roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Identity.Character,
        roster.Members.Select(m=>m.Identity.Character).ToImmutableArray(),roster.Members.Select(m=>m.Slot).ToImmutableArray());

    internal bool Same(LocalWeiyangPartyProof? other)=>other is not null&&Generation==other.Generation&&Leader==other.Leader
        &&!Characters.IsDefault&&!other.Characters.IsDefault&&Characters.SequenceEqual(other.Characters)
        &&!Slots.IsDefault&&!other.Slots.IsDefault&&Slots.SequenceEqual(other.Slots);

    internal static bool Matches(LocalWeiyangPartyProof? saved,LocalWeiyangPartyProof? admission,LocalDungeonState run,ushort character)
    {
        if(saved is null)return admission is null&&run.SharedPartyGeneration==Guid.Empty&&run.PartyMemberCount==1;
        return saved.Same(admission)&&saved.Generation!=Guid.Empty&&saved.Generation==run.SharedPartyGeneration
            &&saved.Characters.Length is >=2 and <=4&&saved.Characters.Length==run.PartyMemberCount
            &&saved.Characters.Contains(character)&&saved.Characters.Contains(saved.Leader)
            &&!run.PartyCombatMembers.IsDefault&&run.PartyCombatMembers.SequenceEqual(saved.Characters)
            &&!run.PartyCombatSlots.IsDefault&&run.PartyCombatSlots.SequenceEqual(saved.Slots);
    }
}

public sealed record LocalWeiyangPartyMemberEntry(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,LocalWeiyangAdmissionPlan Plan);

public static class LocalWeiyangPartyEntryRules
{
    internal static void RequireRequest(LocalWeiyangDungeonCommand command)
    {
        if(command.Operation!=2||command.Body.IsDefault||command.Body.Length!=18||command.Body[13]!=2
            ||BinaryPrimitives.ReadInt32LittleEndian(command.Body.AsSpan(14,4))!=command.CompassSlot)
            throw new InvalidDataException("Weiyang party entry requires its complete compass confirmation");
    }

    internal static void RequirePartyTicket(LocalWeiyangRunPlan run,int memberCount)
    {
        if(run.Compass.UpgradeValues.Length!=7||run.Compass.UpgradeValues[2]!=1
            ||memberCount is <2 or >4||run.Resources.Dungeon.PartyLimit is {} limit&&limit<memberCount)
            throw new InvalidDataException("A party compass and a dungeon admitting the entire roster are required");
    }

    public static void Validate(LocalPartyRoster roster,LocalWeiyangDungeonCommand command,
        ImmutableArray<LocalWeiyangPartyMemberEntry> members,LocalWeiyangPartyResources resources)
    {
        RequireRequest(command);
        if(members.IsDefault||members.Length is <2 or >4||roster.Members.IsDefault||members.Length!=roster.Members.Length
            ||roster.Members.Count(m=>m.Identity.Session.Id==roster.Leader)!=1
            ||roster.Members.Select(m=>m.Identity.Character).Distinct().Count()!=members.Length
            ||roster.Members.Select(m=>m.Slot).Distinct().Count()!=members.Length||roster.Members.Any(m=>m.Slot>3)
            ||roster.Generation==Guid.Empty||!members.Select(m=>m.Expected.OwnerGuid).SequenceEqual(roster.Members.Select(m=>m.Identity.Session.Id))
            ||!members.Select(m=>m.Expected.Selected?.Id).SequenceEqual(roster.Members.Select(m=>(ushort?)m.Identity.Character)))
            throw new InvalidDataException("Weiyang admission requires every frozen party member in roster order");
        var leader=members.Single(m=>m.Expected.OwnerGuid==roster.Leader);
        var compass=LocalWeiyangEntryRules.Compass(leader.Expected,leader.Before,command.CompassSlot,resources.Templates);
        var run=LocalWeiyangRunPlanner.Validate(leader.Plan.Entry.RunPlan,resources.Dungeons,
            resources.Runtime.GetStaticProjection,resources.Runtime.IsKnownMonster,compass.Attributes.WeiyangCompass);
        var party=LocalWeiyangPartyProof.From(roster);
        RequirePartyTicket(run,members.Length);
        long fundingSum=0;
        for(int i=0;i<members.Length;i++)
        {
            var member=members[i];
            var identity=roster.Members[i].Identity;
            var account=member.Expected;
            var entry=member.Plan.Entry;
            fundingSum=checked(fundingSum+entry.FundingGoldDelta);
            if(identity.Account!=account.Account||identity.Owner!=account.OwnerGuid||identity.Epoch!=account.Epoch
                ||!identity.IsCurrent(false)||identity.Channel!=roster.Members[0].Identity.Channel
                ||identity.RaidChannel!=roster.Members[0].Identity.RaidChannel
                ||identity.RaidChannel is not (0 or 69)||identity.SemiRaidType!=0||identity.EvildomChallenge
                ||(identity.RaidChannel==69)!=(entry.ChannelEntrance is not null)
                ||identity.RaidChannel==69&&entry.ChannelEntrance!=identity.Session.Snapshot.Get<LocalChannelState>()?.Position)
                throw new InvalidDataException("Weiyang admission lost a member's original account, channel or entrance");
            if(member.Plan.PlannedAt!=leader.Plan.PlannedAt||!party.Same(entry.Party)||entry.RunPlan.Hash!=run.Hash
                ||!LocalItemRules.Same(compass,entry.Compass)||!member.Plan.Body.AsSpan().SequenceEqual(command.Body.AsSpan()))
                throw new InvalidDataException("Weiyang party members must share the leader's exact ticket and frozen run");
            if(!ReferenceEquals(entry.RunPlan,leader.Plan.Entry.RunPlan))LocalWeiyangRunPlanner.RequireFrozenSignature(entry.RunPlan);
            VerifyMember(member.Expected,member.Before,member.Plan,resources,party);
        }
        if(fundingSum!=0)
            throw new InvalidDataException("Weiyang party compass funding gold deltas must sum to zero");
    }

    public static void VerifyMember(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangAdmissionPlan plan,
        LocalWeiyangPartyResources resources,LocalWeiyangPartyProof party)
    {
        var source=plan.Entry.Compass;
        if(account.Selected?.Id==party.Leader&&!LocalItemRules.Same(source,
            LocalWeiyangEntryRules.Compass(account,before,source.Slot,resources.Templates)))
            throw new InvalidDataException("The party leader's original compass changed before commitment");
        var expected=LocalWeiyangEntryRules.Freeze(account,before,source,plan.Body,plan.Entry.RunPlan,
            resources.Dungeons,resources.Odd,plan.PlannedAt,plan.Entry.ChannelEntrance,party,plan.Entry.RelaxedClient110Admission,plan.Entry.FundingGoldDelta);
        LocalWeiyangEntryRules.RequireSamePlan(account,expected,plan);
    }
}
