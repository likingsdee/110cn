using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Frozen transient inputs, not another account or asset owner. The caller owns all online fences.
public sealed record LocalRaidSharedAdmissionMember(LocalPlayerIdentity Identity,LocalAccountSnapshot ExpectedAccount,
    LocalAssetsSnapshot BeforeAssets,LocalChannelState Channel);
public sealed record LocalRaidSharedAdmissionRequest(LocalSharedRaid Raid,ImmutableArray<LocalSharedRaidParty> Parties,
    LocalRaidLobbyDefinition Lobby,StageProgram Program,LocalRaidInitializationImage InitializationImage,
    ImmutableArray<LocalRaidSharedAdmissionMember> Members);
public sealed record LocalRaidSharedAdmissionIdentity(string Account,Guid Owner,long Epoch,ushort Uid,long SelectionGeneration,
    long BindingGeneration,int ChannelId,byte ChannelType);
public sealed record LocalRaidSharedAdmissionMemberReceipt(LocalRaidSharedAdmissionIdentity Identity,long RevisionBefore,long RevisionAfter,
    long AccountRevisionBefore,string BeforeAssetsSha256,ImmutableArray<LocalRaidAdmissionStock> Stocks,
    int CostOrdinal,LocalItemAsset TicketBefore,uint Required,uint CountAfter);
public sealed record LocalRaidSharedAdmissionReceipt(string Policy,string CostSelectionPolicy,StageExecutionScope Scope,long RaidVersion,
    string InitializationIdentity,string Manifest,string ManifestSha256,ImmutableArray<LocalRaidSharedAdmissionMemberReceipt> Members,string IntentIdentity)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public long? TicketCheckedAtUnixSeconds {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
}
public sealed record LocalRaidSharedAdmissionDebit(LocalRaidSharedAdmissionMember Member,LocalAssetsSnapshot Assets);
public sealed record LocalRaidSharedAdmissionPlan(LocalRaidSharedAdmissionRequest Request,LocalRaidSharedAdmissionReceipt Receipt,
    string ReceiptInput,ImmutableArray<LocalRaidSharedAdmissionDebit> Debits);
public sealed record LocalRaidSharedAdmissionPreparedMember(LocalPlayerIdentity Identity,LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
public interface IPreparedLocalRaidSharedAdmissionWrite:IDisposable
{
    LocalRaidSharedAdmissionReceipt Receipt {get;}
    bool Replay {get;}
    ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members {get;}
    // Only this outer write commits. Uncertain COMMIT exceptions retain their original identity.
    void Commit();
}
public interface ILocalRaidSharedAdmissionStore
{
    ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token);
    ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionPlan plan,CancellationToken token)
        =>PrepareSharedRaidAdmissionAsync(plan.Request,token);
    Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token);
}

public static partial class LocalRaidSharedAdmissionRules
{
    public const string Policy="SharedNormalTicketAtOneCommittedPhase0V1";
    public const string Result="shared-challenge-admitted:no-rewards";
    public const int MaximumReceiptInputBytes=1024*1024;
    private const string TimedCostPolicy="FirstQuantitySufficientSourceOrder:UnlockedUnexpiredOrdinaryCanonicalStackV2";
    public const string MissingTicket="A raid member has insufficient entry materials";
    public const string LockedTicket="A raid member's entry materials are locked";
    public const string ExpiredTicket="A raid member's entry materials have expired";
    private const string ReceiptKeyPrefix="raid-shared-entry:v1:";
    // One normal admission per actual raid identity. A changed phase/scope must not create a second fee namespace.
    public static string Key(StageExecutionScope scope)=>ReceiptKeyPrefix+scope.RaidId.ToString("N");
    public static bool IsReceiptKey(string key)=>key is not null&&key.StartsWith(ReceiptKeyPrefix,StringComparison.Ordinal)
        &&Guid.TryParseExact(key.AsSpan(ReceiptKeyPrefix.Length),"N",out var id)&&id!=Guid.Empty&&key==ReceiptKeyPrefix+id.ToString("N");
    public static bool BoundedReceiptInput(string input)
    {
        if(input is null||input.Length>MaximumReceiptInputBytes)return false;
        try{return new UTF8Encoding(false,true).GetByteCount(input)<=MaximumReceiptInputBytes;}
        catch(EncoderFallbackException){return false;}
    }
    public static LocalRaidSharedAdmissionIdentity Identity(LocalPlayerIdentity player)=>new(player.Account,player.OwnerGuid,player.Epoch,
        player.Uid,player.SelectionGeneration,player.BindingGeneration,player.ChannelId,player.ChannelType);
    // Exact proof matching is separate from the caller's evidence that COMMIT succeeded.
    public static void ValidateReceipt(LocalRaidSharedAdmissionRequest request,LocalRaidSharedAdmissionReceipt receipt,CancellationToken token=default)
        =>ValidateReceipt(Plan(request,token),receipt);
    internal static void ValidateReceipt(LocalRaidSharedAdmissionPlan plan,LocalRaidSharedAdmissionReceipt receipt)
    {
        if(Freeze(plan.Receipt)!=Freeze(receipt))throw Bad("Joint admission receipt differs from the complete frozen request");
    }
    public static LocalRaidSharedAdmissionPlan Plan(LocalRaidSharedAdmissionRequest request,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();ValidateRoster(request);
        var image=request.InitializationImage;LocalRaidInitialization.ValidateImage(image);
        var rebuilt=LocalRaidInitialization.Prepare(request.Program,image.Scope,image.Members,image.EvidenceId,image.ClockTick,
            image.ActivatedAtUtc,image.TimestampFrequency,image.OwnerSeed,token).Image;
        if(image.Identity!=rebuilt.Identity||image.Scope.RaidId!=request.Raid.RaidId||image.Scope.RaidType!=request.Raid.RaidType
            ||!image.Members.SequenceEqual(request.Raid.Members.Select(row=>row.Identity.Uid)))throw Bad("Initialization is not the exact source-bound common phase0 image");
        var receipts=ImmutableArray.CreateBuilder<LocalRaidSharedAdmissionMemberReceipt>();
        foreach(var member in request.Members)
        {
            token.ThrowIfCancellationRequested();
            var before=member.BeforeAssets;
            var fees=LocalRaidSharedCosts.Select(request.Lobby.NormalEntryCosts,before,image.ActivatedAtUtc.ToUnixTimeSeconds());
            if(fees.Refusal is {} reason)throw Bad(reason);
            var chosen=fees.Chosen!;var ticket=chosen.Stack!;
            receipts.Add(new(Identity(member.Identity),before.Revision,checked(before.Revision+1),before.AccountRevision,
                HashFrozen(before with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty}),fees.Stocks,chosen.Ordinal,ticket,chosen.Required,ticket.Count-chosen.Required));
        }
        string manifest=Freeze(new
        {
            Raid=new {request.Raid.RaidId,request.Raid.Index,request.Raid.ChannelId,request.Raid.ChannelType,request.Raid.RaidType,
                request.Raid.Phase,request.Raid.TitleBytes,request.Raid.RecruitRoles,request.Raid.SourceHash,request.Raid.Version,
                Leader=Identity(request.Raid.Leader),Members=request.Raid.Members.Select((row,index)=>new {Identity=Identity(row.Identity),row.Name,row.Job,row.GrowType,row.Level,row.GroupNumber,row.PreySlotCode,row.ApprovalId,CharacterRevision=request.Members[index].BeforeAssets.Revision})},
            Parties=request.Parties.OrderBy(party=>party.Index).Select(party=>new {party.PartyId,party.Index,party.RaidId,party.ChannelId,party.GroupNumber,
                Leader=Identity(party.Leader),Members=party.Members.Select(row=>new {Identity=Identity(row.Identity),row.Slot}),party.TitleBytes,party.DungeonIndex,party.Difficulty,party.SourceHash,party.Version}),
            request.Lobby,ProgramSha256=StageRuntimeKernel.SourceIdentity(request.Program),image.Identity,image.Scope,image.Source,
            Members=request.Members.Select((member,index)=>new {Identity=Identity(member.Identity),AccountSha256=HashFrozen(member.ExpectedAccount),
                AssetsSha256=receipts[index].BeforeAssetsSha256,member.Channel})
        });
        bool timed=receipts.Any(member=>member.TicketBefore.Attributes.ExpiresAt.HasValue);
        var receipt=new LocalRaidSharedAdmissionReceipt(Policy,timed?TimedCostPolicy:LocalRaidAdmissionRules.CostSelectionPolicy,image.Scope,request.Raid.Version,
            image.Identity,manifest,Hash(manifest),receipts.ToImmutable(),"")
            {Mode=request.Raid.Mode,TicketCheckedAtUnixSeconds=timed?image.ActivatedAtUtc.ToUnixTimeSeconds():null};
        receipt=receipt with {IntentIdentity=Hash(Freeze(receipt))};string frozen=Freeze(receipt);
        if(!BoundedReceiptInput(frozen))throw Bad("Complete joint admission receipt exceeds its durable input bound");
        var debits=request.Members.Select((member,index)=>new LocalRaidSharedAdmissionDebit(member,
            LocalAssetMutations.PlanChange(member.ExpectedAccount,member.BeforeAssets,
                [new(receipt.Members[index].TicketBefore.InstanceId,receipt.Members[index].Required,receipt.Members[index].TicketBefore)],[],new(),
                new LocalRewardReceipt(Key(image.Scope),frozen,Result),debitTime:image.ActivatedAtUtc))).ToImmutableArray();
        token.ThrowIfCancellationRequested();return new(request,receipt,frozen,debits);
    }
    private static void ValidateRoster(LocalRaidSharedAdmissionRequest request)
    {
        var raid=request.Raid;var lobby=request.Lobby;
        bool marksOnly=raid is {RaidType:3,Mode:LocalRaidMode.Normal};
        if(raid is null||!LocalRaidLobbyRules.Valid(lobby)||raid.RaidId==Guid.Empty||raid.Index==0||raid.Version<=0
            ||raid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing)||raid.RaidType!=lobby.RaidType
            ||!LocalRaidModeRules.Supported(raid.RaidType,raid.Mode)||request.Program.Mode!=raid.Mode
            ||raid.Mode==LocalRaidMode.Guide&&(raid.Members.Length!=1||lobby.MaximumMembers!=1)
            ||LocalRaidLobbyRules.IsGuideChannel(raid.ChannelType)&&raid.Mode!=LocalRaidMode.Guide||raid.ChannelType!=lobby.ChannelType||raid.SourceHash!=lobby.SourceHash||request.Program.RaidType!=raid.RaidType
            ||raid.Mode!=LocalRaidMode.Normal&&(request.Program.ModeEntryCosts is not {} fees||!fees.SequenceEqual(lobby.NormalEntryCosts))
            ||request.Members.IsDefaultOrEmpty||request.Members.Length<lobby.MinimumMembers||request.Members.Length>lobby.MaximumMembers
            ||raid.Members.IsDefault||raid.Members.Length!=request.Members.Length||request.Parties.IsDefault
            ||(marksOnly?!request.Parties.IsEmpty||!LocalRaidRecruiting.ValidPreyMarks(raid,lobby.MaximumParties,true):request.Parties.IsEmpty)
            ||request.Parties.Length>lobby.MaximumParties||!raid.Members.Any(row=>row.Identity==raid.Leader)
            ||request.Members.Select(row=>row.Identity.Account).Distinct(StringComparer.Ordinal).Count()!=request.Members.Length
            ||request.Members.Select(row=>row.Identity.Uid).Distinct().Count()!=request.Members.Length
            ||request.Parties.Select(party=>party.PartyId).Distinct().Count()!=request.Parties.Length
            ||request.Parties.Select(party=>party.Index).Distinct().Count()!=request.Parties.Length
            ||request.Parties.Select(party=>party.GroupNumber).Distinct().Count()!=request.Parties.Length
            ||lobby.NormalEntryCosts.IsDefaultOrEmpty||lobby.NormalEntryCosts.Length>64
            ||lobby.NormalEntryCosts.Any(cost=>cost.Item is 0 or uint.MaxValue||cost.Count is 0 or >32767))throw Bad("Complete qualified ordinary shared roster, parties and source fees are required");
        var assigned=new HashSet<LocalPlayerIdentity>();
        foreach(var party in request.Parties)
        {
            if(party.PartyId==Guid.Empty||party.Index==0||party.RaidId!=raid.RaidId||party.ChannelId!=raid.ChannelId
                ||party.GroupNumber==0||party.GroupNumber>lobby.MaximumParties||party.SourceHash!=raid.SourceHash||party.Version<=0||party.Version>raid.Version
                ||party.Members.IsDefaultOrEmpty||party.Members.Length>4||party.Members.Any(row=>row.Slot>3)
                ||party.Members.Select(row=>row.Slot).Distinct().Count()!=party.Members.Length)throw Bad("Invalid actual party identity or stable slots");
            var grouped=raid.Members.Where(row=>row.GroupNumber==party.GroupNumber).ToArray();
            if(grouped.Length!=party.Members.Length||grouped.Length==0||grouped[0].Identity!=party.Leader)throw Bad("Party does not match the exact assigned raid group");
            foreach(var row in party.Members)
            {
                var match=grouped.SingleOrDefault(member=>member.Identity==row.Identity);
                if(match is null||!assigned.Add(row.Identity)||raid.RaidType==3&&match.PreySlotCode!=party.GroupNumber*10+row.Slot+1
                    ||raid.RaidType!=3&&match.PreySlotCode!=0)throw Bad("Party member does not match its unique raid assignment");
            }
        }
        for(int index=0;index<request.Members.Length;index++)
        {
            var input=request.Members[index];var identity=input.Identity;var account=input.ExpectedAccount;var before=input.BeforeAssets;
            var actor=account.Selected;var row=raid.Members[index];
            if(identity!=row.Identity||!marksOnly&&!assigned.Contains(identity)||identity.Session.Id!=identity.OwnerGuid||identity.Uid is 0 or ushort.MaxValue
                ||identity.BindingGeneration<=0||identity.SelectionGeneration<=0||identity.ChannelId!=raid.ChannelId||identity.ChannelType!=raid.ChannelType
                ||!LocalEntryRules.Owns(account,identity.OwnerGuid)||account.Account!=identity.Account||account.Epoch!=identity.Epoch
                ||account.Phase!=LocalEntryPhase.TownReady||actor is null||actor.Id!=identity.Uid
                ||!LocalRaidLobbyRules.Eligible(actor,lobby,input.Channel.RelaxedClient110Admission)||actor.Gameplay.Progression.Hp==0||!before.Current(account)
                ||input.Channel is not {Ready:true}||input.Channel.SelectionGeneration!=identity.SelectionGeneration
                ||LocalRaidLobbyRules.ChannelType(input.Channel.Kind)!=raid.ChannelType||!LocalRaidLobbyRules.IsWaitingPoint(input.Channel.Position,lobby,raid.Mode)
                ||account.Characters.Count(character=>character.Id==actor.Id)!=1||account.Characters.Single(character=>character.Id==actor.Id)!=actor)
                throw Bad("Frozen admission participant lease revision qualification or waiting scene differs");
            LocalAssetsRules.Validate(before,account);
        }
        if(!marksOnly&&assigned.Count!=request.Members.Length)throw Bad("Every actual member must have exactly one party");
    }
    public static bool IsCommitted(LocalRaidSharedAdmissionPlan plan,int memberIndex,LocalAccountSnapshot current,LocalAssetsSnapshot assets)
    {
        var expected=plan.Receipt.Members[memberIndex];
        if(!assets.Receipts.TryGetValue(Key(plan.Receipt.Scope),out var receipt))return false;
        ValidateStoredReceipt(plan,memberIndex,receipt,current.Selected?.Revision??-1,assets.AccountRevision);
        if(assets.Revision<expected.RevisionAfter)throw Bad("Stored joint admission assets precede their receipt");
        return true;
    }
    public static void ValidateStoredReceipt(LocalRaidSharedAdmissionPlan plan,int memberIndex,LocalRewardReceipt receipt,
        long characterRevision,long accountRevision)
    {
        var expected=plan.Receipt.Members[memberIndex];
        if(receipt.Key!=Key(plan.Receipt.Scope)||receipt.Input!=plan.ReceiptInput||receipt.Result!=Result||receipt.Revision!=expected.RevisionAfter
            ||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty||characterRevision<expected.RevisionAfter
            ||accountRevision<expected.AccountRevisionBefore)throw Bad("Stored joint admission proof differs from the exact full manifest");
    }
    private static InvalidDataException Bad(string text)=>new(text);
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false,true).GetBytes(text)));
    private static readonly JsonSerializerOptions Json=Options();
    private static JsonSerializerOptions Options()
    {
        var options=new JsonSerializerOptions{MaxDepth=64};options.Converters.Add(new Concrete<StageAction>());
        options.Converters.Add(new Concrete<StageOperand>());options.Converters.Add(new Concrete<StagePredicate>());options.Converters.Add(new Concrete<StageRawAtom>());
        return options;
    }
    private static string Freeze<T>(T value)
    {
        using var document=JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(value,Json));using var bytes=new MemoryStream();
        using(var writer=new Utf8JsonWriter(bytes))Canonical(writer,document.RootElement);return new UTF8Encoding(false,true).GetString(bytes.ToArray());
    }
    private static string HashFrozen<T>(T value)
    {
        // The canonical UTF8 bytes are identical to Hash(Freeze(value)). Large
        // permanent histories need no intermediate UTF16 string or byte copy.
        using var document=JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(value,Json));
        using var hash=SHA256.Create();
        using(var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write))
        {
            using(var writer=new Utf8JsonWriter(stream))Canonical(writer,document.RootElement);
            stream.FlushFinalBlock();
        }
        return Convert.ToHexString(hash.Hash!);
    }
    private static void Canonical(Utf8JsonWriter writer,JsonElement element)
    {
        if(element.ValueKind==JsonValueKind.Object){writer.WriteStartObject();foreach(var property in element.EnumerateObject().OrderBy(property=>property.Name,StringComparer.Ordinal)){writer.WritePropertyName(property.Name);Canonical(writer,property.Value);}writer.WriteEndObject();}
        else if(element.ValueKind==JsonValueKind.Array){writer.WriteStartArray();foreach(var child in element.EnumerateArray())Canonical(writer,child);writer.WriteEndArray();}
        else element.WriteTo(writer);
    }
    private sealed class Concrete<T>:JsonConverter<T> where T:class
    {
        public override T Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,T value,JsonSerializerOptions options)
        {writer.WriteStartObject();writer.WriteString("Type",value.GetType().FullName);writer.WritePropertyName("Value");JsonSerializer.Serialize(writer,value,value.GetType(),options);writer.WriteEndObject();}
    }
}
