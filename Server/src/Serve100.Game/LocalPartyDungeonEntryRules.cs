using System.Collections.Immutable;

namespace Serve100.Game;

// Only a frozen normal C16 admission may retire an earlier solo checkpoint.
// Room costs and the unqualified cost API retain their original strict contract.
public static class LocalPartyDungeonEntryRules
{
    public static int MaximumMembers(LocalDungeonDefinition? definition)
        =>definition is {Id:100003392u or 100003393u,MaximumPartyMembers:>=6}?6:4;
    public static void Validate(LocalPartyRoster roster,LocalDungeonEnterCommand command,
        ImmutableArray<LocalGuildPartyDungeonMemberCommit> members)
    {
        int maximum=roster.Settings.Client110UnknownForest&&!members.IsDefaultOrEmpty
            &&members.All(m=>MaximumMembers(m.NextRun.Definition)==6)?6:4;
        if(roster.Generation==Guid.Empty||roster.Members.Length<2||roster.Members.Length>maximum||members.IsDefault
            ||members.Length!=roster.Members.Length||!command.NormalOptions
            ||members.Select(member=>member.Expected.Account).Distinct(StringComparer.Ordinal).Count()!=members.Length
            ||members.Select(member=>member.Character.Id).Distinct().Count()!=members.Length)
            throw new InvalidDataException("Ordinary party entry requires its complete frozen C16 cohort");
        foreach(var member in members)
        {
            var account=member.Expected;
            if(account.Selected is not {} original||member.Character.Gameplay.DungeonCheckpoint is not null)
                throw new InvalidDataException("Party admission cannot create, replace or retain a solo checkpoint");
            if(original.Gameplay.DungeonCheckpoint is null)continue;
            var before=member.BeforeRun;var entered=member.NextRun;var definition=entered.Definition;
            if(!LocalEntryRules.Owns(account,account.OwnerGuid)||account.Phase!=LocalEntryPhase.TownReady
                ||member.Character.Id!=original.Id||!before.Current(account)||!entered.Current(account)
                ||before.Phase!=LocalDungeonPhase.Selecting||entered.Phase!=LocalDungeonPhase.Loading
                ||before.SharedPartyGeneration!=roster.Generation||entered.SharedPartyGeneration!=roster.Generation
                ||before.PartyMemberCount!=members.Length||entered.PartyMemberCount!=members.Length
                ||before.Gate!=entered.Gate||!before.Permissions.Contains(command.Dungeon)
                ||entered.RequestedDungeon!=command.Dungeon||entered.RunId==Guid.Empty||definition is null
                ||definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit)
                ||entered.Room is not {} room||room.X!=definition.Start.X||room.Y!=definition.Start.Y||room.MapId!=definition.Start.MapId
                ||!roster.Members.Any(row=>row.Identity.Account==account.Account&&row.Identity.Session.Id==account.OwnerGuid
                    &&row.Identity.Owner==account.OwnerGuid&&row.Identity.Epoch==account.Epoch&&row.Identity.Character==original.Id))
                throw new InvalidDataException("Solo checkpoint retirement lacks its current prepared party admission");
        }
    }
}
