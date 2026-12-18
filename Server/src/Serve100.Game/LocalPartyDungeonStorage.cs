using System.Collections.Immutable;

namespace Serve100.Game;

// All members are frozen by their existing session owners before the one
// database transaction. Entry and first-room fatigue share this cost writer.
public sealed record LocalPartyDungeonMemberCommit(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalCharacter Character,LocalAssetsSnapshot Assets);
public sealed record LocalPartyDungeonMemberResult(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)
{
    public LocalBattlePassGameplayProgress? BattlePassProgress {get;init;}
}
public interface IPreparedLocalPartyDungeonWrite : IDisposable
{
    ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers {get;}
    // Publish every member together only after a confirmed commit. An uncertain
    // commit retains its original exception and stops all reserved owners.
    void Commit();
}
public interface ILocalPartyDungeonStore
{
    ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonEntryAsync(LocalPartyRoster roster,LocalDungeonEnterCommand command,
        ImmutableArray<LocalGuildPartyDungeonMemberCommit> members,CancellationToken token)
    {
        LocalPartyDungeonEntryRules.Validate(roster,command,members);
        return PreparePartyDungeonAsync(members.Select(member=>new LocalPartyDungeonMemberCommit(
            member.Expected,member.Before,member.Character,member.Assets)).ToImmutableArray(),token);
    }

    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareWeiyangPartyEntryAsync(LocalPartyRoster roster,LocalWeiyangDungeonCommand command,
        ImmutableArray<LocalWeiyangPartyMemberEntry> members,LocalWeiyangPartyResources resources,CancellationToken token)
        =>throw new InvalidDataException("Weiyang party admission transaction is unavailable");

    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareSharedPartyGameplayAsync(LocalPartyRoster roster,SessionCommand command,
        ImmutableArray<LocalGuildPartyDungeonMemberCommit> members,CancellationToken token)
        =>throw new InvalidDataException("Operation Hope party transaction owner is unavailable");

    ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonAsync(
        ImmutableArray<LocalPartyDungeonMemberCommit> members,CancellationToken token);
}
