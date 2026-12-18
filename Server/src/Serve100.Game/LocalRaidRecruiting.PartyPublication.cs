using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    // Pure immutable-state validation. Retirement may remove a disconnected exact binding;
    // it must still preserve these structural and transition invariants at publication.
    private bool ValidPartyPublication(LocalRaidRecruitingState before,LocalRaidRecruitingState next)
    {
        if(before.Version==long.MaxValue||next.Version!=before.Version+1||next.Memberships.Count>_maximumParticipants
            ||next.Raids.Count>_maximumParticipants)return false;
        var assigned=new Dictionary<LocalPlayerIdentity,(LocalSharedRaid Raid,LocalSharedRaidMember Member)>();
        var actual=new HashSet<LocalPlayerIdentity>();var groups=new HashSet<(Guid,byte)>();var indices=new HashSet<(int,ushort)>();
        foreach(var (key,raid) in next.Raids)
        {
            if(raid is null||key==Guid.Empty||key!=raid.RaidId||raid.Index==0||raid.Version is <=0||raid.Version>next.Version
                ||!LocalRaidModeRules.Supported(raid.RaidType,raid.Mode)
                ||raid.Members.IsDefaultOrEmpty||!SourceIdentity(raid.SourceHash)
                ||LocalRaidLobbyRules.ForChannel(_catalog,raid.RaidType,raid.ChannelType) is not {} rules||!LocalRaidLobbyRules.Valid(rules)
                ||LocalRaidLobbyRules.IsGuideChannel(raid.ChannelType)&&raid.Mode!=LocalRaidMode.Guide
                ||raid.Members.Length>(raid.Mode==LocalRaidMode.Guide?1:rules.MaximumMembers)
                ||raid.Members.Select(row=>row.Identity).Distinct().Count()!=raid.Members.Length
                ||raid.Members.Select(row=>row.Identity.Uid).Distinct().Count()!=raid.Members.Length
                ||raid.Members.Select(row=>row.Identity.Account).Distinct(StringComparer.Ordinal).Count()!=raid.Members.Length
                ||!raid.Members.Any(row=>row.Identity==raid.Leader))return false;
            if(before.Raids.TryGetValue(key,out var previousRaid))
            {
                bool validLeaderChange=raid.Phase==LocalRaidPhase.Running
                    &&next.Runtimes.TryGetValue(key,out var activeRuntime)&&activeRuntime.Phase==LocalRaidSharedRuntimePhase.Running
                    &&(previousRaid.Leader.Account==raid.Leader.Account&&previousRaid.Leader.Uid==raid.Leader.Uid
                        ||before.Runtimes.TryGetValue(key,out var beforeRuntime)
                            &&beforeRuntime.Phase==LocalRaidSharedRuntimePhase.Running
                            &&!beforeRuntime.RetiredBindings.Contains(previousRaid.Leader)
                            &&!activeRuntime.DisconnectedMembers.ContainsKey(previousRaid.Leader.Account)
                            &&activeRuntime.RetiredBindings.Contains(previousRaid.Leader)
                            &&!raid.Members.Any(m=>m.Identity.Account==previousRaid.Leader.Account)
                            &&previousRaid.Members.Any(m=>m.Identity==raid.Leader)
                            &&!activeRuntime.DisconnectedMembers.ContainsKey(raid.Leader.Account)
                            &&!activeRuntime.RetiredBindings.Contains(raid.Leader));
                if(previousRaid.SourceHash!=raid.SourceHash||previousRaid.Index!=raid.Index
                    ||previousRaid.ChannelId!=raid.ChannelId||previousRaid.ChannelType!=raid.ChannelType||previousRaid.RaidType!=raid.RaidType
                    ||previousRaid.Mode!=raid.Mode||previousRaid.Leader!=raid.Leader&&!validLeaderChange)return false;
            }
            byte maxParties=EffectiveMaximumParties(rules,raid.Mode);
            next.Runtimes.TryGetValue(raid.RaidId,out var raidRuntime);
            bool sideParties=raid is {RaidType:3,Mode:LocalRaidMode.Normal};
            if(sideParties&&!ValidPreyMarks(raid,maxParties,false))return false;
            foreach(var row in raid.Members)
            {
                var identity=row.Identity;
                bool isDisconnected=raid.Phase==LocalRaidPhase.Running&&raidRuntime is {Phase:LocalRaidSharedRuntimePhase.Running}
                    &&raidRuntime.DisconnectedMembers.TryGetValue(identity.Account,out var discSlot)
                    &&discSlot.LastIdentity==identity&&discSlot.Uid==identity.Uid;
                bool hasValidMembership=next.Memberships.TryGetValue(identity.Account,out var membership)
                    &&membership.Identity==identity&&membership.RaidId==raid.RaidId;
                if(!StructuralIdentity(identity)||identity.ChannelId!=raid.ChannelId||identity.ChannelType!=raid.ChannelType
                    ||(isDisconnected?hasValidMembership:!hasValidMembership)
                    ||row.GroupNumber>maxParties||row.GroupNumber==0&&row.PreySlotCode!=0
                    ||raid.RaidType!=3&&row.PreySlotCode!=0)return false;
                if(!sideParties&&row.GroupNumber!=0&&!assigned.TryAdd(identity,(raid,row)))return false;
            }
        }
        int disconnectedSlots=next.Runtimes.Values.Where(r=>r.Phase==LocalRaidSharedRuntimePhase.Running&&next.Raids.ContainsKey(r.RaidId))
            .Sum(r=>r.DisconnectedMembers.Count);
        if(next.Memberships.Count+disconnectedSlots!=next.Raids.Values.Sum(raid=>raid.Members.Length))return false;
        var boarded=new HashSet<LocalPlayerIdentity>();
        foreach(var (key,party) in next.Parties)
        {
            if(party is null||key==Guid.Empty||key!=party.PartyId||party.Index==0||party.GroupNumber==0
                ||party.Version is <=0||party.Version>next.Version||party.Members.IsDefaultOrEmpty||party.Members.Length>4
                ||!next.Raids.TryGetValue(party.RaidId,out var raid)||party.ChannelId!=raid.ChannelId||party.SourceHash!=raid.SourceHash
                ||raid.Mode==LocalRaidMode.Guide&&(party.GroupNumber!=1||party.Members.Length!=1||party.Members[0].Slot!=0)
                ||!groups.Add((party.RaidId,party.GroupNumber))||!indices.Add((party.ChannelId,party.Index))
                ||party.Members.Select(member=>member.Slot).Distinct().Count()!=party.Members.Length
                ||party.Members.Any(member=>member.Slot>3)||party.TitleBytes.IsDefault
                ||party.DungeonIndex!=(party.PreyBoardingSide!=0?uint.MaxValue:raid.RaidType==3?0:uint.MaxValue)
                ||party.Difficulty!=(party.PreyBoardingSide!=0?2:raid.RaidType==3?0:5)
                ||!party.TitleBytes.AsSpan().SequenceEqual((raid.RaidType==3?ImmutableArray<byte>.Empty:PartyTitle(party.GroupNumber)).AsSpan()))return false;
            if(raid is {RaidType:3,Mode:LocalRaidMode.Normal})
            {
                if(raid.Phase!=LocalRaidPhase.Running||party.PreyBoardingSide is not (4 or 5)||party.Members.Length<2
                    ||party.Leader!=party.Members[0].Identity||party.Members.Any(member=>!boarded.Add(member.Identity)
                        ||!next.Memberships.TryGetValue(member.Identity.Account,out var binding)
                        ||binding.RaidId!=raid.RaidId||binding.Identity!=member.Identity))return false;
                continue;
            }
            if(party.PreyBoardingSide!=0)return false;
            foreach(var member in party.Members)
                if(!assigned.TryGetValue(member.Identity,out var assignment)||assignment.Raid.RaidId!=party.RaidId
                    ||assignment.Member.GroupNumber!=party.GroupNumber||!actual.Add(member.Identity)
                    ||raid.RaidType==3&&assignment.Member.PreySlotCode!=party.GroupNumber*10+member.Slot+1)return false;
            if(party.Leader!=raid.Members.First(row=>row.GroupNumber==party.GroupNumber).Identity)return false;
        }
        if(!actual.SetEquals(assigned.Keys))return false;

        // A channel high-water mark advances exactly once for every newly allocated party.
        // Removed IDs retain their consumed indices, including when all raids on a channel retire.
        var newParties=next.Parties.Values.Where(party=>!before.Parties.ContainsKey(party.PartyId)).ToArray();
        foreach(int channel in before.ChannelPartyIndices.Keys.Union(next.ChannelPartyIndices.Keys).Union(next.Parties.Values.Select(party=>party.ChannelId)))
        {
            int previous=before.ChannelPartyIndices.GetValueOrDefault(channel);
            var added=newParties.Where(party=>party.ChannelId==channel).ToArray();
            if(!next.ChannelPartyIndices.TryGetValue(channel,out var high)||high!=previous+added.Length
                ||added.Any(party=>party.Index<=previous||party.Index>high)
                ||next.Parties.Values.Any(party=>party.ChannelId==channel&&party.Index>high))return false;
        }
        foreach(var party in next.Parties.Values)
        {
            if(!before.Parties.TryGetValue(party.PartyId,out var old))
            {if(party.Version!=next.Version)return false;continue;}
            if(old.PreyBoardingSide!=party.PreyBoardingSide||old.Index!=party.Index||old.RaidId!=party.RaidId||old.ChannelId!=party.ChannelId||old.GroupNumber!=party.GroupNumber
                ||old.SourceHash!=party.SourceHash||old.DungeonIndex!=party.DungeonIndex||old.Difficulty!=party.Difficulty
                ||!old.TitleBytes.AsSpan().SequenceEqual(party.TitleBytes.AsSpan()))return false;
            bool changed=old.Leader!=party.Leader||!old.Members.AsSpan().SequenceEqual(party.Members.AsSpan());
            if(party.Version!=(changed?next.Version:old.Version))return false;
            foreach(var survivor in old.Members)
            {
                var current=party.Members.SingleOrDefault(member=>member.Identity.Account==survivor.Identity.Account&&member.Identity.Uid==survivor.Identity.Uid);
                if(current is null||current.Slot==survivor.Slot)continue;
                var oldRaid=before.Raids[old.RaidId];var nextRaid=next.Raids[party.RaidId];
                var oldRow=oldRaid.Members.Single(row=>row.Identity==survivor.Identity);
                var nextRow=nextRaid.Members.Single(row=>row.Identity==current.Identity);
                // Only an explicit Prey position change can move a same-party survivor's physical slot.
                if(party.PreyBoardingSide==0&&(nextRaid.RaidType!=3||oldRow.PreySlotCode==nextRow.PreySlotCode))return false;
            }
        }
        foreach(var old in before.Parties.Values)
            foreach(var survivor in old.Members)
                if(assigned.TryGetValue(survivor.Identity,out var row)&&row.Raid.RaidId==old.RaidId&&row.Member.GroupNumber==old.GroupNumber
                    &&(!next.Parties.TryGetValue(old.PartyId,out var retained)||!retained.Members.Any(member=>member.Identity==survivor.Identity)))return false;
        return true;
    }
    private static bool SourceIdentity(string source)=>source is {Length:64}&&source.All(Uri.IsHexDigit);
    private static bool StructuralIdentity(LocalPlayerIdentity identity)=>identity is not null&&identity.Session is not null
        &&identity.OwnerGuid==identity.Session.Id&&identity.OwnerGuid!=Guid.Empty&&identity.Uid!=0&&identity.Epoch>0
        &&identity.SelectionGeneration>0&&identity.BindingGeneration>0&&LocalAccountIdentity.IsValid(identity.Account);
}
