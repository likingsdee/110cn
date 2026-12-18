using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Internal trusted-owner snapshots and already prepared activation, never wire
// input or proof that the complete real raid implementation is available.
public sealed record LocalRaidAdmissionInput(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,
    LocalChannelState Channel,LocalRaidState Raid,LocalRaidLobbyDefinition Lobby,StageProgram Program,
    StageExecutionState InitialBefore,StageExecutionPlan InitialPlan,StageRuntimeDependencies Dependencies,DateTimeOffset ActivatedAtUtc);
public sealed record LocalRaidAdmissionStock(int Ordinal,uint Item,uint Required,LocalItemAsset? Stack);
public sealed record LocalRaidAdmissionReceipt(string Policy,string CostSelectionPolicy,string Account,StageExecutionScope Scope,long SelectionGeneration,
    ushort CharacterId,ImmutableArray<ushort> Members,LocalRaidState OriginRaid,LocalChannelState WaitingChannel,
    LocalRaidLobbyDefinition Lobby,StageResourceIdentity StageSource,string BindingsIdentity,Guid InitialEvidenceId,
    string ActivationInput,string ActivationSha256,long RevisionBefore,long RevisionAfter,long AccountRevisionBefore,
    byte LevelBefore,uint HpBefore,byte RequiredQuestBefore,DateTimeOffset ActivatedAtUtc,
    ImmutableArray<LocalRaidAdmissionStock> Stocks,int CostOrdinal,LocalItemAsset TicketBefore,uint Required,uint CountAfter,string IntentIdentity);
public sealed record LocalRaidAdmissionPlan(LocalAssetsSnapshot Assets,LocalRaidState Raid,StageExecutionPlan InitialPlan,
    LocalRaidAdmissionReceipt Receipt,bool Replay);

public static class LocalRaidAdmissionRules
{
    public const string Policy="ConsumeAtCommittedChallengeActivationV1";
    public const string CostSelectionPolicy="FirstQuantitySufficientSourceOrder:UnlockedNonexpiringOrdinaryCanonicalStackV1";
    public const string Result="challenge-activated:no-rewards";
    public static string Key(Guid raidId)=>"raid-entry:v1:"+raidId.ToString("N");
    public static LocalRaidAdmissionPlan Plan(LocalRaidAdmissionInput input,LocalRaidAdmissionReceipt? originalCommitted=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(input.Raid.SharedVersion>0)
            throw Bad("Shared raid admission requires the common multiplayer admission owner");
        Current(input.Account,input.Assets);
        if(input.Assets.Receipts.ContainsKey(Key(input.Raid.RaidId)))
        {
            if(originalCommitted is null)throw Bad("Committed replay requires the exact original frozen input");
            var proof=ReadCommitted(input.Account,input.Assets,input.Raid.RaidId,originalCommitted);
            if(input.Raid.Owner!=proof.Scope.Owner||input.Raid.Epoch!=proof.Scope.Epoch
                ||input.Account.OwnerGuid!=proof.Scope.Owner||input.Account.Epoch!=proof.Scope.Epoch
                ||input.Raid.Phase!=LocalRaidPhase.Running||!input.Raid.Current(input.Account,input.Channel))
                throw Bad("Historical proof does not rebind or restore an online owner");
            CheckActivation(input);
            if(Intent(input,input.Raid with {Phase=proof.OriginRaid.Phase},proof)!=proof.IntentIdentity)
                throw Bad("RaidId already committed a different complete activation input");
            token.ThrowIfCancellationRequested();
            return new(input.Assets,input.Raid,input.InitialPlan,proof,true);
        }
        if(originalCommitted is not null)throw Bad("Replay proof is absent from current committed assets");
        var actor=input.Account.Selected!;var rules=input.Lobby;var raid=input.Raid;
        if(input.Account.Phase!=LocalEntryPhase.TownReady||!raid.Current(input.Account,input.Channel)
            ||!LocalRaidLobbyRules.Valid(rules)||!LocalRaidLobbyRules.Eligible(actor,rules,input.Channel.RelaxedClient110Admission)||actor.Gameplay.Progression.Hp==0
            ||raid.Mode!=LocalRaidMode.Normal||raid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing)
            ||raid.RaidType!=rules.RaidType||raid.SourceHash!=rules.SourceHash||raid.Leader!=actor.Id
            ||raid.Members.IsDefault||raid.Members.Length!=1||raid.Members[0]!=actor.Id
            ||raid.Index is 0 or ushort.MaxValue||raid.SelectionGeneration<=0
            ||!LocalRaidLobbyRules.SameArea(input.Channel.Position,rules.WaitingPoint))
            throw Bad("Activation requires the current qualified living single normal roster in waiting area2");
        CheckCosts(rules);
        CheckActivation(input);
        long after;
        try{after=checked(input.Assets.Revision+1);}catch(OverflowException){throw Bad("Asset revision exhausted");}
        var relevant=rules.NormalEntryCosts.Select(c=>c.Item).ToHashSet();
        var stock=new Dictionary<uint,LocalItemAsset>();
        foreach(var row in input.Assets.Items)
        {
            token.ThrowIfCancellationRequested();
            if(row.Location==0&&relevant.Contains(row.Template.TemplateId))
            {
                if(row.Template.Kind!=LocalItemKind.Stackable||!stock.TryAdd(row.Template.TemplateId,row))
                    throw Bad("Every relevant ordinary fee requires a single canonical stackable instance");
            }
        }
        // Preserve every candidate observation, including absence and source order.
        var observations=rules.NormalEntryCosts.Select((c,n)=>new LocalRaidAdmissionStock(n,c.Item,c.Count,stock.GetValueOrDefault(c.Item))).ToImmutableArray();
        var chosen=observations.FirstOrDefault(c=>c.Stack is {} s&&s.Count>=c.Required);
        if(chosen?.Stack is not {} ticket)throw Bad("No supported nonexpiring unlocked ordinary fee candidate is sufficient");
        if(ticket.Attributes.Locked||ticket.Attributes.ExpiresAt is not null)
            throw Bad("First quantity-sufficient fee is locked or timed; this local policy cannot consume it");
        string activation=Activation(input);
        var receipt=new LocalRaidAdmissionReceipt(Policy,CostSelectionPolicy,input.Account.Account,input.InitialBefore.Scope,raid.SelectionGeneration,actor.Id,raid.Members,
            raid,input.Channel,rules,input.Program.Source,input.InitialPlan.DependenciesIdentity,input.InitialPlan.EvidenceId,
            activation,Hash(activation),input.Assets.Revision,after,input.Assets.AccountRevision,actor.Level,actor.Gameplay.Progression.Hp,
            actor.Gameplay.Quests.Cleared.GetValueOrDefault(rules.RequiredQuest),input.ActivatedAtUtc,observations,chosen.Ordinal,
            ticket,chosen.Required,ticket.Count-chosen.Required,"");
        receipt=receipt with {IntentIdentity=Intent(receipt)};
        ValidateReceipt(receipt);
        string frozen=Freeze(receipt);
        token.ThrowIfCancellationRequested();
        var assets=LocalAssetMutations.PlanChange(input.Account,input.Assets,[new(ticket.InstanceId,chosen.Required,ticket)],[],new(),
            new LocalRewardReceipt(Key(raid.RaidId),frozen,Result));
        token.ThrowIfCancellationRequested();
        return new(assets,raid with {Phase=LocalRaidPhase.Running},input.InitialPlan,receipt,false);
    }
    public static LocalRaidAdmissionReceipt ReadCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Guid raidId,
        LocalRaidAdmissionReceipt? expected=null)
    {
        Current(account,assets);
        if(raidId==Guid.Empty||!assets.Receipts.TryGetValue(Key(raidId),out var saved)||saved.Key!=Key(raidId)
            ||saved.Result!=Result||saved.Revision<=0||saved.Revision>assets.Revision||saved.Input.Length>MaximumBytes
            ||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty)
            throw Bad("No committed debit-only admission proof exists");
        LocalRaidAdmissionReceipt receipt;
        try{receipt=JsonSerializer.Deserialize<LocalRaidAdmissionReceipt>(saved.Input,ReceiptOptions)??throw Bad("Missing receipt");}
        catch(JsonException){throw Bad("Invalid receipt JSON");}
        ValidateReceipt(receipt);
        if(receipt.Account!=account.Account||receipt.Scope.RaidId!=raidId||receipt.CharacterId!=account.Selected!.Id||saved.Revision!=receipt.RevisionAfter
            ||receipt.AccountRevisionBefore>assets.AccountRevision||Freeze(receipt)!=saved.Input
            ||expected is not null&&Freeze(expected)!=saved.Input)
            throw Bad("Committed receipt input, revision or character differs");
        return receipt;
    }

    private static InvalidDataException Bad(string message)=>new(message);
    private static void Current(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        if(string.IsNullOrWhiteSpace(account.Account)||account.OwnerGuid==Guid.Empty||account.Epoch<=0||account.Selected is not {} actor||actor.Id is 0 or ushort.MaxValue
            ||actor.Revision<0||!assets.Current(account)||account.Characters.Count(c=>c.Id==actor.Id)!=1
            ||account.Characters.Single(c=>c.Id==actor.Id)!=actor)
            throw Bad("Admission snapshots require a current complete real actor and asset revision");
        LocalAssetsRules.Validate(assets,account);
    }
    private static void CheckCosts(LocalRaidLobbyDefinition rules)
    {
        if(rules.NormalEntryCosts.IsDefaultOrEmpty||rules.NormalEntryCosts.Length>64
            ||rules.NormalEntryCosts.Any(c=>c.Item is 0 or uint.MaxValue||c.Count is 0 or >32767))
            throw Bad("Empty or unsupported fee source cannot authorize free admission");
    }
    private static void CheckActivation(LocalRaidAdmissionInput input)
    {
        if(input.ActivatedAtUtc.Offset!=TimeSpan.Zero)throw Bad("Activation time must be explicit UTC");
        var before=input.InitialBefore;var plan=input.InitialPlan;var scope=before.Scope;
        if(scope.Owner!=input.Account.OwnerGuid||scope.Epoch!=input.Account.Epoch||scope.RaidId!=input.Raid.RaidId
            ||scope.RaidType!=input.Raid.RaidType||scope.StageIndex!=0||scope.PhaseGeneration<=0||input.Program.RaidType!=scope.RaidType
            ||before.Version!=0||before.Cleared||plan.Scope!=scope||plan.ExpectedVersion!=0||plan.EvidenceId==Guid.Empty
            ||plan.IgnoredAfterClear||plan.ProcessedEvents<=0||plan.ProcessedEvents>1024
            ||plan.After.Scope!=scope||plan.After.Version!=1||plan.After.Cleared||plan.After.ClockTick<before.ClockTick
            ||plan.After.RuntimeBindingsIdentity!=plan.DependenciesIdentity||plan.OrderedRequests.IsDefault||plan.OrderedRequests.Length>16384
            ||plan.Actions.IsDefault||plan.Actions.Length>8192)
            throw Bad("A complete applicable first phase activation is required");
        var preflight=StageRuntimeKernel.Preflight(input.Program,input.Dependencies);
        if(!preflight.Ready)throw Bad("Upstream runtime coverage is incomplete: "+string.Join("; ",preflight.Missing));
        StageRuntimeKernel.EnsureApplicable(plan,before,input.Dependencies);
        // Fresh phase0 is the kernel-created baseline, never an injected HP or symbol state.
        if(Freeze(before,ActivationOptions)!=Freeze(StageRuntimeKernel.Create(input.Program,scope),ActivationOptions))
            throw Bad("Initial before snapshot differs from the kernel baseline");
        _=Activation(input);
    }
    private static void ValidateReceipt(LocalRaidAdmissionReceipt r)
    {
        var scope=r.Scope;var raid=r.OriginRaid;var lobby=r.Lobby;
        if(r.Policy!=Policy||r.CostSelectionPolicy!=CostSelectionPolicy||string.IsNullOrWhiteSpace(r.Account)
            ||scope.Owner==Guid.Empty||scope.Epoch<=0||scope.RaidId==Guid.Empty||scope.StageIndex!=0||scope.PhaseGeneration<=0
            ||!IsHash(scope.SourceIdentity)||scope.RaidType!=raid.RaidType||raid.RaidType!=lobby.RaidType
            ||raid.Owner!=scope.Owner||raid.Epoch!=scope.Epoch||raid.RaidId!=scope.RaidId||raid.CharacterId!=r.CharacterId
            ||r.CharacterId is 0 or ushort.MaxValue||raid.Leader!=r.CharacterId||raid.Mode!=LocalRaidMode.Normal
            ||raid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing)||raid.SourceHash!=lobby.SourceHash
            ||r.SelectionGeneration<=0||raid.SelectionGeneration!=r.SelectionGeneration||r.WaitingChannel.SelectionGeneration!=r.SelectionGeneration
            ||!r.WaitingChannel.Ready||LocalRaidLobbyRules.ChannelType(r.WaitingChannel.Kind)!=lobby.ChannelType
            ||!LocalRaidLobbyRules.MatchesChannel(raid.ChannelType,lobby.ChannelType)
            ||!LocalRaidLobbyRules.Valid(lobby)||!LocalRaidLobbyRules.SameArea(r.WaitingChannel.Position,lobby.WaitingPoint)
            ||r.Members.IsDefault||r.Members.Length!=1||r.Members[0]!=r.CharacterId||raid.Members.IsDefault
            ||!raid.Members.AsSpan().SequenceEqual(r.Members.AsSpan())||r.LevelBefore<lobby.MinimumLevel||r.LevelBefore>100
            ||r.HpBefore==0||r.RequiredQuestBefore==0||r.RevisionBefore<0||r.RevisionBefore==long.MaxValue
            ||r.RevisionAfter!=r.RevisionBefore+1||r.AccountRevisionBefore<0||r.ActivatedAtUtc.Offset!=TimeSpan.Zero
            ||!IsHash(r.BindingsIdentity)||r.InitialEvidenceId==Guid.Empty||!IsHash(r.IntentIdentity)
            ||!IsHash(r.ActivationSha256)||Hash(r.ActivationInput)!=r.ActivationSha256)
            throw Bad("Incomplete or inconsistent admission receipt");
        CheckCosts(lobby);
        var source=r.StageSource;
        if(string.IsNullOrWhiteSpace(source.RulePath)||string.IsNullOrWhiteSpace(source.SymbolPath)
            ||!IsHash(source.RuleEntrySha256)||!IsHash(source.RuleTextUtf8Sha256)||!IsHash(source.SymbolEntrySha256)
            ||!IsHash(source.SymbolTextUtf8Sha256)||source.Archive is not {Bytes:>0} archive||!IsHash(archive.Sha256))
            throw Bad("Complete independent entry, text and archive source identities are required");
        if(r.Stocks.IsDefault||r.Stocks.Length!=lobby.NormalEntryCosts.Length||r.CostOrdinal<0||r.CostOrdinal>=r.Stocks.Length)
            throw Bad("Fee candidate observations are incomplete");
        for(int n=0;n<r.Stocks.Length;n++)
        {
            var observed=r.Stocks[n];var cost=lobby.NormalEntryCosts[n];
            if(observed.Ordinal!=n||observed.Item!=cost.Item||observed.Required!=cost.Count
                ||observed.Stack is {} s&&(s.InstanceId==Guid.Empty||s.Location!=0||s.Template.Kind!=LocalItemKind.Stackable
                    ||s.Template.TemplateId!=cost.Item||s.Count==0))throw Bad("Fee candidate observation differs from its source");
            if(n<r.CostOrdinal&&observed.Stack is {} previous&&previous.Count>=cost.Count)
                throw Bad("Receipt skipped the earlier quantity-sufficient alternative");
        }
        var chosen=r.Stocks[r.CostOrdinal];
        if(chosen.Stack is not {} row||!LocalItemRules.Same(row,r.TicketBefore)||r.Required!=chosen.Required||r.Required>row.Count
            ||r.CountAfter!=row.Count-r.Required||row.Attributes.Locked||row.Attributes.ExpiresAt is not null)
            throw Bad("Receipt does not describe the exact supported ordinary ticket debit");
        // One canonical preimage covers every frozen receipt field, including
        // original asset/qualification observations. The digest is consistency,
        // not a signature or independent authentication of the source facts.
        if(Intent(r)!=r.IntentIdentity)throw Bad("Frozen receipt fields differ from their complete intent identity");
        ValidateActivationImage(r);
    }
    private static void ValidateActivationImage(LocalRaidAdmissionReceipt r)
    {
        // Validate the same initial envelope invariants as the live input.
        // Concrete domain payloads stay opaque; cold verification never runs
        // them, resolves actor IDs, or resumes an owner.
        try
        {
            using var document=JsonDocument.Parse(r.ActivationInput,new(){MaxDepth=64});var root=document.RootElement;
            UniqueProperties(root);
            Properties(root,"Before","Plan");var before=root.GetProperty("Before");var plan=root.GetProperty("Plan");
            Properties(before,"Scope","Version","ClockTick","Cleared","Symbols","Dungeons","Timers","DeferredStates","NextScheduleSequence","RuntimeBindingsIdentity");
            Properties(plan,"Scope","ExpectedVersion","EvidenceId","DependenciesIdentity","After","OrderedRequests","Actions","ProcessedEvents","IgnoredAfterClear");
            var after=plan.GetProperty("After");
            Properties(after,"Scope","Version","ClockTick","Cleared","Symbols","Dungeons","Timers","DeferredStates","NextScheduleSequence","RuntimeBindingsIdentity");
            StageExecutionScope? ScopeOf(JsonElement state)=>state.GetProperty("Scope").Deserialize<StageExecutionScope>(ReceiptOptions);
            if(Canonical(root)!=r.ActivationInput||ScopeOf(before)!=r.Scope||ScopeOf(plan)!=r.Scope||ScopeOf(after)!=r.Scope
                ||before.GetProperty("Version").GetInt64()!=0||before.GetProperty("ClockTick").GetInt64()!=0
                ||before.GetProperty("Cleared").GetBoolean()||before.GetProperty("NextScheduleSequence").GetInt64()!=0
                ||before.GetProperty("RuntimeBindingsIdentity").ValueKind!=JsonValueKind.Null
                ||ObjectCount(before.GetProperty("Symbols"))!=0||ObjectCount(before.GetProperty("Timers"))!=0
                ||ArrayCount(before.GetProperty("DeferredStates"))!=0
                ||plan.GetProperty("ExpectedVersion").GetInt64()!=0||plan.GetProperty("EvidenceId").GetGuid()!=r.InitialEvidenceId
                ||plan.GetProperty("DependenciesIdentity").GetString()!=r.BindingsIdentity||plan.GetProperty("IgnoredAfterClear").GetBoolean()
                ||plan.GetProperty("ProcessedEvents").GetInt32() is <1 or >1024
                ||ArrayCount(plan.GetProperty("OrderedRequests"))>16384||ArrayCount(plan.GetProperty("Actions"))>8192
                ||after.GetProperty("Version").GetInt64()!=1||after.GetProperty("ClockTick").GetInt64()<0
                ||after.GetProperty("Cleared").GetBoolean()||after.GetProperty("NextScheduleSequence").GetInt64()<0
                ||after.GetProperty("RuntimeBindingsIdentity").GetString()!=r.BindingsIdentity)
                throw Bad("Frozen activation scope, initial version, binding or execution state differs from the receipt");
            var initialDungeons=Dungeons(before.GetProperty("Dungeons"));
            if(!initialDungeons.SetEquals(Dungeons(after.GetProperty("Dungeons"))))
                throw Bad("Frozen activation adds or loses a stage dungeon identity");
            _=ObjectCount(after.GetProperty("Symbols"));_=ObjectCount(after.GetProperty("Timers"));_=ArrayCount(after.GetProperty("DeferredStates"));
            ValidateInitializationRequests(r,plan,before,after,initialDungeons);
        }
        catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or NotSupportedException)
        {throw Bad("Malformed frozen activation envelope");}
    }
    private static void ValidateInitializationRequests(LocalRaidAdmissionReceipt receipt,JsonElement plan,
        JsonElement before,JsonElement after,HashSet<int> initialDungeons)
    {
        int ordinal=0,count=0;
        foreach(var encoded in plan.GetProperty("OrderedRequests").EnumerateArray())
        {
            if(encoded.GetProperty("Type").GetString()==typeof(StageInitializedRequest).FullName)
            {
                if(ordinal!=0||++count!=1)throw Bad("Initialization must be the unique first ordered request");
                Properties(encoded,"Type","Value");var value=encoded.GetProperty("Value");
                Properties(value,"Initialization","DomainIdentity");
                if(!IsHash(value.GetProperty("DomainIdentity").GetString()))throw Bad("Initial materializer identity is missing");
                var image=value.GetProperty("Initialization").Deserialize<LocalRaidInitializationImage>(InitializationReadOptions)
                    ??throw Bad("Initial source image is missing");
                LocalRaidInitialization.ValidateImage(image);
                LocalRaidInitialProjection.Validate(image,plan);
                if(image.Scope!=receipt.Scope||image.Source!=receipt.StageSource||image.EvidenceId!=receipt.InitialEvidenceId
                    ||image.ActivatedAtUtc!=receipt.ActivatedAtUtc||image.ClockTick!=after.GetProperty("ClockTick").GetInt64()
                    ||!image.Members.SequenceEqual(receipt.Members)
                    ||(image.Scope.RaidType==2?!initialDungeons.SetEquals(image.Dungeons.Select(row=>row.Dungeon.Value)):!initialDungeons.SetEquals(image.HpSources.Select(row=>row.Dungeon.Value))))
                    throw Bad("Initial source image differs from its admission owner, roster, source or clock");
                foreach(var state in image.Dungeons)
                {
                    string key=state.Dungeon.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if(!before.GetProperty("Dungeons").TryGetProperty(key,out var original)||original.GetInt32()!=(int)state.Before)
                        throw Bad("Initial source image changed its declared dungeon baseline");
                }
                foreach(var symbol in image.Symbols)
                    if(!after.GetProperty("Symbols").TryGetProperty(symbol.Symbol.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),out _))
                        throw Bad("Activated VM lost an initial source symbol");
            }
            ordinal++;
        }
        if(count!=1)throw Bad("Admission requires its complete unique initial source image");
    }
    private static int ObjectCount(JsonElement value)=>value.EnumerateObject().Count();
    private static int ArrayCount(JsonElement value)=>value.GetArrayLength();
    private static void Properties(JsonElement value,params string[] names)
    {
        var actual=value.EnumerateObject().Select(p=>p.Name).ToArray();
        if(actual.Length!=names.Length||actual.Any(n=>!names.Contains(n,StringComparer.Ordinal)))throw Bad("Unknown or incomplete frozen activation fields");
    }
    private static void UniqueProperties(JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.Object)
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var p in value.EnumerateObject()){if(!names.Add(p.Name))throw Bad("Duplicate frozen activation field");UniqueProperties(p.Value);}
        }
        else if(value.ValueKind==JsonValueKind.Array)foreach(var child in value.EnumerateArray())UniqueProperties(child);
    }
    private static HashSet<int> Dungeons(JsonElement value)
    {
        var result=new HashSet<int>();
        foreach(var p in value.EnumerateObject())
        {
            if(!int.TryParse(p.Name,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int id)||id<=0
                ||p.Name!=id.ToString(System.Globalization.CultureInfo.InvariantCulture)||!result.Add(id)
                ||p.Value.GetInt32() is <0 or >3)throw Bad("Invalid frozen stage dungeon identity or state");
        }
        return result;
    }
    private static bool IsHash(string? text)=>text is {Length:64}&&text.All(Uri.IsHexDigit);
    private static string Activation(LocalRaidAdmissionInput i)=>Freeze(new {Before=i.InitialBefore,Plan=i.InitialPlan},ActivationOptions);
    private static string Intent(LocalRaidAdmissionReceipt r)=>Hash(Freeze(r with {IntentIdentity=""}));
    private static string Intent(LocalRaidAdmissionInput i,LocalRaidState raid,LocalRaidAdmissionReceipt original)
    {
        // Today's account/inventory may have advanced since commit. Preserve
        // their already-verified frozen before facts; replace every stable
        // activation input with the current caller's values, then use exactly
        // the same complete receipt-body identity function as fresh/cold paths.
        string activation=Activation(i);
        return Intent(original with {Account=i.Account.Account,Scope=i.InitialBefore.Scope,
            SelectionGeneration=raid.SelectionGeneration,CharacterId=i.Account.Selected!.Id,Members=raid.Members,
            OriginRaid=raid,WaitingChannel=i.Channel,Lobby=i.Lobby,StageSource=i.Program.Source,
            BindingsIdentity=i.InitialPlan.DependenciesIdentity,InitialEvidenceId=i.InitialPlan.EvidenceId,
            ActivationInput=activation,ActivationSha256=Hash(activation),ActivatedAtUtc=i.ActivatedAtUtc});
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(StrictUtf8.GetBytes(value)));
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    private static readonly JsonSerializerOptions ReceiptOptions=Options(false);
    private static readonly JsonSerializerOptions ActivationOptions=Options(true);
    private static readonly JsonSerializerOptions InitializationReadOptions=InitializationOptions();
    private static JsonSerializerOptions InitializationOptions()
    {
        var result=new JsonSerializerOptions(ReceiptOptions);
        result.Converters.Add(new DungeonKey());
        return result;
    }
    private static JsonSerializerOptions Options(bool activation)
    {
        var result=new JsonSerializerOptions{MaxDepth=64,RespectRequiredConstructorParameters=true,
            RespectNullableAnnotations=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
        result.Converters.Add(new StrictString());
        if(activation)
        {
            result.Converters.Add(new Concrete<StageRuntimeRequest>());result.Converters.Add(new Concrete<StageRuntimeDomainRequest>());
            result.Converters.Add(new Concrete<StageAction>());result.Converters.Add(new Concrete<StageOperand>());
            result.Converters.Add(new Concrete<StageEvent>());result.Converters.Add(new Concrete<StagePredicate>());
            result.Converters.Add(new Concrete<StageRawAtom>());result.Converters.Add(new DungeonKey());result.Converters.Add(new TimerKey());
        }
        return result;
    }
    // Store Input is limited to 65536 characters. This stricter UTF8 byte bound
    // also refuses unbounded/oversized activation graphs before any debit plan.
    private const int MaximumBytes=65536;
    private static string Freeze<T>(T value,JsonSerializerOptions? options=null)
    {
        try
        {
            using var bytes=new BoundedBytes();JsonSerializer.Serialize(bytes,value,options??ReceiptOptions);
            using var document=JsonDocument.Parse(bytes.ToArray(),new(){MaxDepth=64});return Canonical(document.RootElement);
        }
        catch(Exception error) when(error is JsonException or NotSupportedException or EncoderFallbackException)
        {throw Bad("Input cannot be frozen completely within the strict admission receipt contract: "+error.Message);}
    }
    private static string Canonical(JsonElement element)
    {
        using var bytes=new BoundedBytes();using(var writer=new Utf8JsonWriter(bytes))WriteCanonical(writer,element);
        return StrictUtf8.GetString(bytes.ToArray());
    }
    private static void WriteCanonical(Utf8JsonWriter writer,JsonElement e)
    {
        if(e.ValueKind==JsonValueKind.Object){writer.WriteStartObject();foreach(var p in e.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal)){writer.WritePropertyName(p.Name);WriteCanonical(writer,p.Value);}writer.WriteEndObject();}
        else if(e.ValueKind==JsonValueKind.Array){writer.WriteStartArray();foreach(var v in e.EnumerateArray())WriteCanonical(writer,v);writer.WriteEndArray();}
        else e.WriteTo(writer);
    }
    private sealed class BoundedBytes : MemoryStream
    {
        public override void Write(byte[] buffer,int offset,int count){Limit(count);base.Write(buffer,offset,count);}
        public override void Write(ReadOnlySpan<byte> buffer){Limit(buffer.Length);base.Write(buffer);}
        private void Limit(int count){if(count>MaximumBytes-Length)throw Bad("Complete admission receipt exceeds 65536 UTF8 bytes");}
    }
    private sealed class StrictString : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>reader.GetString();
        public override void Write(Utf8JsonWriter writer,string value,JsonSerializerOptions options){_=StrictUtf8.GetByteCount(value);writer.WriteStringValue(value);}
        public override void WriteAsPropertyName(Utf8JsonWriter writer,string value,JsonSerializerOptions options){_=StrictUtf8.GetByteCount(value);writer.WritePropertyName(value);}
    }
    private sealed class Concrete<T> : JsonConverter<T> where T:class
    {
        public override T Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException("Activation image is opaque write-only proof input");
        public override void Write(Utf8JsonWriter writer,T value,JsonSerializerOptions options)
        {
            if(value.GetType()==typeof(T))throw Bad("Abstract activation value cannot be frozen");
            writer.WriteStartObject();writer.WriteString("Type",value.GetType().FullName);writer.WritePropertyName("Value");
            JsonSerializer.Serialize(writer,value,value.GetType(),options);writer.WriteEndObject();
        }
    }
    private sealed class DungeonKey : JsonConverter<StageDungeonId>
    {
        public override StageDungeonId Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            =>reader.TokenType==JsonTokenType.Number&&reader.TryGetInt32(out int id)?new(id):throw new JsonException("Initial dungeon ID must use the activation numeric encoding");
        public override void Write(Utf8JsonWriter writer,StageDungeonId value,JsonSerializerOptions options)=>writer.WriteNumberValue(value.Value);
        public override void WriteAsPropertyName(Utf8JsonWriter writer,StageDungeonId value,JsonSerializerOptions options)=>writer.WritePropertyName(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    private sealed class TimerKey : JsonConverter<StageTimerKey>
    {
        public override StageTimerKey Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,StageTimerKey value,JsonSerializerOptions options)
        {writer.WriteStartArray();writer.WriteNumberValue((int)value.Family);writer.WriteNumberValue(value.RawA);writer.WriteNumberValue(value.RawB);writer.WriteEndArray();}
        public override void WriteAsPropertyName(Utf8JsonWriter writer,StageTimerKey value,JsonSerializerOptions options)
            =>writer.WritePropertyName(FormattableString.Invariant($"{(int)value.Family}:{value.RawA}:{value.RawB}"));
    }
}
