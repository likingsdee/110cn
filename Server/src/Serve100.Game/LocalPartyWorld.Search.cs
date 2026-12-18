using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPartySearch(ushort Page,byte Sort,bool Descending,bool ReadyOnly,byte Roles,ImmutableArray<byte> TitleBytes);
public sealed record LocalPartySearchResult(ushort Pages,ImmutableArray<LocalPartyRoster> Parties);

public sealed partial class LocalPartyWorld
{
    public static byte? SearchType(LocalPartyIdentity identity)=>identity switch
    {
        {RaidChannel:0,SemiRaidType:0,EvildomChallenge:false}=>0,
        {RaidChannel:72}=>7,
        {RaidChannel:73}=>8,
        var id when LocalSpecialChannelRules.IsClient110PartyChannel(id.RaidChannel)=>0,
        _=>null
    };

    // A pure read of the existing topology owner. No second party directory,
    // player publication, durable write or cross-owner queue is needed.
    public LocalPartySearchResult SearchParties(LocalPartyIdentity viewer,LocalPartySearch query)
    {
        var snapshot=_owner.Snapshot;var state=snapshot.Get<LocalPartyWorldState>();
        if(!snapshot.Active||state is null||SearchType(viewer) is null||!viewer.IsCurrent()
            ||query.Sort>4||query.Roles>7||query.TitleBytes.IsDefault||query.TitleBytes.Length>31)return new(0,[]);
        var candidates=state.Parties.Values.Where(party=>Searchable(party,viewer)
            &&(!query.ReadyOnly||party.Members.Length<party.Settings.Capacity)
            &&(query.Roles==7||(party.Settings.OptionsRaw&query.Roles)!=0)
            &&(query.TitleBytes.IsEmpty||party.Settings.TitleBytes.AsSpan().IndexOf(query.TitleBytes.AsSpan())>=0));
        // State and channel tie for all admitted rows. Ordinary parties may
        // advertise different target dungeons while their members are in town.
        var ordered=query.Sort switch
        {
            3=>candidates.OrderBy(party=>party.Members.Length),
            4=>candidates.OrderBy(party=>party.Settings.Dungeon),
            _=>candidates.OrderBy(party=>party.Id)
        };
        var rows=ordered.ThenBy(party=>party.Id).ToArray();
        if(query.Descending)Array.Reverse(rows);
        return new(checked((ushort)((rows.Length+9)/10)),rows.Skip(query.Page*10).Take(30).ToImmutableArray());
    }

    public bool SearchCurrent(LocalPartyIdentity viewer,LocalPartySearchResult result)
    {
        var snapshot=_owner.Snapshot;var state=snapshot.Get<LocalPartyWorldState>();
        return snapshot.Active&&viewer.IsCurrent()&&result.Parties.All(party=>state is not null
            &&state.Parties.TryGetValue(party.Id,out var current)&&current.Generation==party.Generation&&current.Version==party.Version
            &&Searchable(current,viewer));
    }

    private static bool Searchable(LocalPartyRoster party,LocalPartyIdentity viewer)
        =>party.Settings.MatchesScope(viewer)&&party.Members.All(member=>member.Identity.Channel==viewer.Channel
            &&member.Identity.RaidChannel==viewer.RaidChannel&&member.Identity.IsCurrent());
}
