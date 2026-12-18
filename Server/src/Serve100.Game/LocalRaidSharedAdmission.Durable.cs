using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalRaidDurableAdmission(LocalRaidSharedAdmissionReceipt Receipt,StageResourceIdentity Source,
    LocalRaidLobbyDefinition Lobby);

public static partial class LocalRaidSharedAdmissionRules
{
    // Cold startup reads committed primitive identities, never constructs replacement GameSessions/accounts.
    public static LocalRaidDurableAdmission DecodeDurableReceipt(string input)
    {
        if(!BoundedReceiptInput(input))throw Bad("Durable joint admission receipt exceeds its UTF8 input bound");
        var options=new JsonSerializerOptions {MaxDepth=64,RespectRequiredConstructorParameters=true,
            UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
        var r=JsonSerializer.Deserialize<LocalRaidSharedAdmissionReceipt>(input,options)??throw Bad("Missing durable joint admission receipt");
        if(!LocalRaidModeRules.Supported(r.Scope.RaidType,r.Mode)||r.Mode==LocalRaidMode.Guide&&r.Members.Length!=1
            ||Freeze(r)!=input||r.Policy!=Policy||r.CostSelectionPolicy!=(r.TicketCheckedAtUnixSeconds.HasValue?TimedCostPolicy:LocalRaidAdmissionRules.CostSelectionPolicy)
            ||r.Scope.Owner==Guid.Empty||r.Scope.Epoch<=0||r.Scope.RaidId==Guid.Empty||r.Scope.StageIndex!=0||r.Scope.PhaseGeneration!=1
            ||r.RaidVersion<=0||Hash(r.Manifest)!=r.ManifestSha256||Hash(Freeze(r with {IntentIdentity=""}))!=r.IntentIdentity
            ||r.Members.IsDefaultOrEmpty||r.Members.Length>64||r.Members.Select(member=>member.Identity.Uid).Distinct().Count()!=r.Members.Length
            ||r.Members.Select(member=>member.Identity.Account).Distinct(StringComparer.Ordinal).Count()!=r.Members.Length)
            throw Bad("Durable joint admission has a malformed canonical identity or complete manifest");
        if(r.TicketCheckedAtUnixSeconds.HasValue!=r.Members.Any(member=>member.TicketBefore.Attributes.ExpiresAt.HasValue))
            throw Bad("Durable admission ticket policy differs from its selected tickets");
        using var manifest=JsonDocument.Parse(r.Manifest);var root=manifest.RootElement;
        var scope=JsonSerializer.Deserialize<StageExecutionScope>(root.GetProperty("Scope"),options);
        var source=JsonSerializer.Deserialize<StageResourceIdentity>(root.GetProperty("Source"),options)??throw Bad("Missing durable stage source");
        var lobby=JsonSerializer.Deserialize<LocalRaidLobbyDefinition>(root.GetProperty("Lobby"),options)??throw Bad("Missing durable lobby source");
        var raid=root.GetProperty("Raid");var members=raid.GetProperty("Members").EnumerateArray().ToArray();
        var inputs=root.GetProperty("Members").EnumerateArray().ToArray();
        if(scope!=r.Scope||raid.GetProperty("RaidId").GetGuid()!=r.Scope.RaidId||raid.GetProperty("RaidType").GetByte()!=r.Scope.RaidType
            ||raid.GetProperty("Version").GetInt64()!=r.RaidVersion||root.GetProperty("Identity").GetString()!=r.InitializationIdentity
            ||members.Length!=r.Members.Length||inputs.Length!=r.Members.Length||!LocalRaidLobbyRules.Valid(lobby)
            ||lobby.ChannelType!=raid.GetProperty("ChannelType").GetByte()||LocalRaidLobbyRules.IsGuideChannel(lobby.ChannelType)&&r.Mode!=LocalRaidMode.Guide
            ||lobby.RaidType!=r.Scope.RaidType||raid.GetProperty("SourceHash").GetString()!=lobby.SourceHash)
            throw Bad("Durable admission manifest differs from its complete roster/source/scope");
        for(int index=0;index<r.Members.Length;index++)
        {
            var member=r.Members[index];var id=member.Identity;
            var rosterIdentity=JsonSerializer.Deserialize<LocalRaidSharedAdmissionIdentity>(members[index].GetProperty("Identity"),options);
            var inputIdentity=JsonSerializer.Deserialize<LocalRaidSharedAdmissionIdentity>(inputs[index].GetProperty("Identity"),options);
            if(id!=rosterIdentity||id!=inputIdentity||!LocalAccountIdentity.IsValid(id.Account)||id.Owner==Guid.Empty||id.Epoch<=0
                ||id.Uid is 0 or ushort.MaxValue||id.SelectionGeneration<=0||id.BindingGeneration<=0
                ||id.ChannelId!=raid.GetProperty("ChannelId").GetInt32()||id.ChannelType!=raid.GetProperty("ChannelType").GetByte()
                ||member.RevisionBefore<0||member.RevisionAfter!=checked(member.RevisionBefore+1)||member.AccountRevisionBefore<0
                ||members[index].GetProperty("CharacterRevision").GetInt64()!=member.RevisionBefore
                ||inputs[index].GetProperty("AssetsSha256").GetString()!=member.BeforeAssetsSha256
                ||member.Stocks.IsDefault||member.Stocks.Length!=lobby.NormalEntryCosts.Length)
                throw Bad("Durable admission member is not the original exact committed primitive identity");
            for(int ordinal=0;ordinal<member.Stocks.Length;ordinal++)
            {
                var observed=member.Stocks[ordinal];var cost=lobby.NormalEntryCosts[ordinal];
                if(observed.Ordinal!=ordinal||observed.Item!=cost.Item||observed.Required!=cost.Count)
                    throw Bad("Durable admission fee observation differs from source");
            }
            var chosen=member.Stocks.FirstOrDefault(stock=>stock.Stack is {} stack&&stack.Count>=stock.Required);
            if(chosen?.Stack is not {} ticket||chosen.Ordinal!=member.CostOrdinal||!LocalItemRules.Same(ticket,member.TicketBefore)
                ||member.Required!=chosen.Required||member.Required==0||member.CountAfter!=ticket.Count-member.Required
                ||ticket.Template.TemplateId!=chosen.Item||ticket.Location!=0||ticket.Template.Kind!=LocalItemKind.Stackable
                ||ticket.InstanceId==Guid.Empty||ticket.Attributes.Locked
                ||ticket.Attributes.ExpiresAt is {} expiry&&(r.TicketCheckedAtUnixSeconds is not {} checkedAt||expiry<=checkedAt)
                ||!LocalItemRules.ValidTemplate(ticket.Template))throw Bad("Durable admission lacks its exact first sufficient source ticket debit");
        }
        return new(r,source,lobby);
    }
    public static void ValidateStoredReceipt(LocalRaidSharedAdmissionReceipt admitted,string exactInput,int memberIndex,
        LocalRewardReceipt stored,long characterRevision,long accountRevision)
    {
        var expected=admitted.Members[memberIndex];
        if(stored.Key!=Key(admitted.Scope)||stored.Input!=exactInput||stored.Result!=Result||stored.Revision!=expected.RevisionAfter
            ||!stored.Grants.IsEmpty||!stored.SpecialGrants.IsDefaultOrEmpty||characterRevision<expected.RevisionAfter
            ||accountRevision<expected.AccountRevisionBefore)throw Bad("Historical UID does not have its exact permanent joint admission receipt");
    }
}
