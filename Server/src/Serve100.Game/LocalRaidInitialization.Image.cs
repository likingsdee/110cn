using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalRaidInitialization
{
    private static void ValidateImageCore(LocalRaidInitializationImage image)
    {
        if(image is null||image.Policy!=PolicyIdentity||!Digest(image.Identity)||image.Mechanics is null)throw Invalid("Invalid initialization image header.");
        SourceIdentity(image.Source);ScopeAndInput(image.Scope,image.Members,image.EvidenceId,image.ClockTick,image.ActivatedAtUtc,image.TimestampFrequency);
        if(image.HpSources.IsDefault||image.HpSources.Length>256||image.Symbols.IsDefault||image.Symbols.Length>512||image.Dungeons.IsDefault
            ||(image.Scope.RaidType!=2&&image.Dungeons.Length!=image.HpSources.Length)||image.HpSources.Any(h=>h is null||h.HpBinding is null)
            ||image.HpSources.Select(h=>h.Dungeon).Distinct().Count()!=image.HpSources.Length
            ||image.Dungeons.Any(d=>d is null)||image.Dungeons.Select(d=>d.Dungeon).Distinct().Count()!=image.Dungeons.Length
            ||image.Symbols.Any(s=>s is null)||image.Symbols.Select(s=>s.Symbol.Key).Distinct().Count()!=image.Symbols.Length
            ||image.Symbols.Select(s=>s.Symbol.Name).Distinct(StringComparer.Ordinal).Count()!=image.Symbols.Length)
            throw Invalid("Initial source/value/state arrays are invalid or duplicated.");
        var expected=new Dictionary<int,StageInitialSymbolValue>();
        if(image.Mode==LocalRaidMode.Guide)
        {
            if(image.Scope.RaidType is not (2 or 3 or 6 or 7)||image.Members.Length!=1)throw Invalid("Guide image needs its exact single member");
            if(image.Scope.RaidType is 2 or 3)AddSeed(expected,new(129,"SINGLE RAID TYPE"),LocalRaidModeRules.PreyGuideRoute(image.OwnerSeed),"LocalPreyGuideRouteV1");
        }
        else if(image.Mode!=LocalRaidMode.Normal&&!(image.Mode==LocalRaidMode.Hard&&image.Scope.RaidType==6))throw Invalid("Unsupported initialization mode");
        foreach(var source in image.HpSources)
        {
            if(source.Dungeon.Value<=0||source.HpBinding.InitialValueRaw<0||source.HpBinding.Symbol.Key<0||!Enum.IsDefined(source.InitialState)
                ||image.Scope.RaidType==3&&PreyControl(source.HpBinding.Symbol.Key))throw Invalid("Invalid script HP witness or reserved-control alias.");
            Text(source.HpBinding.Symbol.Name,"HP symbol");SourceSpan(source.Source,image.Source.RulePath);
            AddSeed(expected,source.HpBinding.Symbol,image.Scope.RaidType==7?0:source.HpBinding.InitialValueRaw,HpKind);
        }
        foreach(var state in image.Dungeons)
        {
            var source=image.HpSources.SingleOrDefault(h=>h.Dungeon==state.Dungeon);
            if(state.SourceKind!=StateKind||(source is not null?(state.Before!=source.InitialState||state.After!=source.InitialState):(image.Scope.RaidType!=2||state.Before!=state.After)))
                throw Invalid("Initial dungeon state differs from the exact source baseline.");
        }
        var mechanics=image.Mechanics;
        if(mechanics.Scope!=image.Scope||mechanics.Members.IsDefaultOrEmpty||!mechanics.Members.SequenceEqual(image.Members)||mechanics.SirocoForms is not null||mechanics.SirocoSharedHp is not null
            ||(image.Scope.RaidType==0&&(mechanics.AntonDomain is null||mechanics.AntonDomain.Scope!=image.Scope))
            ||(image.Scope.RaidType!=0&&mechanics.AntonDomain is not null)
            ||(image.Scope.RaidType==1&&(mechanics.LukeDomain is null||mechanics.LukeDomain.Scope!=image.Scope))
            ||(image.Scope.RaidType!=1&&mechanics.LukeDomain is not null)
            ||(image.Scope.RaidType==2&&(mechanics.FiendwarDomain is null||mechanics.FiendwarDomain.Scope!=image.Scope))
            ||(image.Scope.RaidType!=2&&mechanics.FiendwarDomain is not null))
            throw Invalid("Initial mechanics scope/roster or phase0 form state differs.");
        long unix=image.ActivatedAtUtc.ToUnixTimeSeconds();
        if(mechanics.Ship is {} ship)
        {
            if(image.Scope.RaidType!=3||ship.Scope!=image.Scope||ship.Version!=0||!Digest(ship.DefinitionIdentity)
                ||ship.PolicyIdentity!=PreyShipPolicy.LocalPerSecondRingV1(image.TimestampFrequency).Identity
                ||ship.TimestampFrequency!=image.TimestampFrequency||ship.Hp<=6000||ship.FromArea!=0||ship.ToArea!=301
                ||ship.ArrivalUnixSeconds!=unix||ship.LastMonotonicTick!=image.ClockTick||ship.LastUnixSeconds!=unix
                ||ship.DamageRemainder!=0||ship.Invincible||ship.ArmorRaw!=0)throw Invalid("Ship is not a fresh declared phase0 local-policy snapshot.");
            foreach(var value in ShipValues(ship))AddSeed(expected,value.Symbol,value.Value,ShipKind);
        }
        if(mechanics.Sanity is {} sanity)
        {
            if(image.Scope.RaidType!=7||sanity.Scope!=image.Scope||sanity.Version!=0||sanity.ClockTick!=image.ClockTick
                ||!Digest(sanity.DefinitionIdentity)||sanity.PolicyIdentity!=OzmaSanityPolicy.LocalSeconds(image.TimestampFrequency).Identity
                ||sanity.Roster.IsDefault||!sanity.Roster.SequenceEqual(image.Members)||sanity.Members is null
                ||!sanity.Members.Keys.ToHashSet().SetEquals(image.Members)||sanity.Members.Values.Any(m=>m is null||m.Max is <1 or >255||m.Current<0||m.Current>m.Max)
                ||sanity.Members.Values.Distinct().Count()!=1||sanity.RecoveryAlways||sanity.NextAlwaysTick is not null||sanity.NextRecoveryTick is not null
                ||sanity.RecoveryUntilTick is not null||sanity.Receipts is null||sanity.Receipts.Count!=0)throw Invalid("Sanity is not a fresh complete actual-roster snapshot.");
        }
        if(mechanics.PreyAreas is {} areas)
        {
            if(image.Scope.RaidType!=3||areas.Scope!=image.Scope||areas.Version!=0||areas.OwnerSeed!=image.OwnerSeed||!Digest(areas.DefinitionIdentity)
                ||areas.PolicyIdentity!=PreyAreaSpawnPolicy.LocalV1(image.TimestampFrequency,0).Identity||areas.Members.IsDefault||!areas.Members.SequenceEqual(image.Members)
                ||areas.Areas is null||areas.Areas.Count!=20||!areas.Areas.Keys.ToHashSet().SetEquals(Enumerable.Range(301,20))
                ||areas.Reservations is null||areas.Reservations.Count!=0||areas.Receipts is null||areas.Receipts.Count!=0
                ||areas.LastTick!=image.ClockTick||areas.LastUnixSeconds!=unix||areas.LastStageVersion!=0||areas.LastPresenceVersion!=0||!Digest(areas.LastPresenceIdentity))
                throw Invalid("Areas are not a fresh empty-presence initial policy snapshot.");
            if(mechanics.PreyPresence is not {} presence||presence.Scope!=image.Scope||presence.Version!=0||presence.Runs.IsDefault||!presence.Runs.IsEmpty
                ||presence.PlacementHolds.IsDefault||!presence.PlacementHolds.IsEmpty||PreyAreaSpawnEngine.PresenceIdentity(presence)!=areas.LastPresenceIdentity)
                throw Invalid("Initial areas require their exact explicit fresh presence witness.");
            if(areas.Mode!=image.Mode)throw Invalid("Area mode differs from its initialization image");
            var declared=image.HpSources.Where(h=>h.Dungeon.Value!=LocalRaidModeRules.PreyTower(image.Mode,0)
                &&h.Dungeon.Value!=LocalRaidModeRules.PreyTower(image.Mode,1)
                &&(image.Mode!=LocalRaidMode.Guide||h.SingleType is null||h.SingleType==LocalRaidModeRules.PreyGuideRoute(image.OwnerSeed)))
                .Select(h=>h.Dungeon.Value).ToHashSet();
            if(areas.Areas.Any(p=>p.Value is null||p.Key>=317&&p.Value.Dungeon!=0
                ||p.Value.Dungeon==0&&p.Value.TypeRaw!=0||p.Value.Dungeon!=0&&(!declared.Contains(p.Value.Dungeon)||p.Value.TypeRaw is not (2 or 4 or 5)))
                ||!areas.Areas.Values.Where(a=>a.Dungeon!=0).Select(a=>a.Dungeon).ToHashSet().SetEquals(declared)
                ||areas.Areas.Values.Count(a=>a.Dungeon!=0)!=declared.Count)throw Invalid("Area source IDs/types are duplicated, absent or outside the phase0 policy.");
            foreach(var value in AreaValues(areas))AddSeed(expected,value.Symbol,value.Value,AreaKind);
        }
        if(mechanics.PreyAreas is null&&mechanics.PreyPresence is not null)throw Invalid("Presence without an area snapshot.");
        if(image.Scope.RaidType==1&&mechanics.LukeDomain is {} luke)
        {
            AddSeed(expected,new(130,"CARD SET PATTERN A"),luke.CardPatternA,"LocalLukeCardSetV1");
            AddSeed(expected,new(131,"CARD SET PATTERN B"),luke.CardPatternB,"LocalLukeCardSetV1");
            AddSeed(expected,new(132,"CARD SET PATTERN C"),luke.CardPatternC,"LocalLukeCardSetV1");
        }
        if(expected.Count!=image.Symbols.Length||image.Symbols.Any(value=>!expected.TryGetValue(value.Symbol.Key,out var actual)||value!=actual))
            throw Invalid("Complete canonical source/domain seed values do not match their witnesses.");
        if(ImageIdentity(image)!=image.Identity)throw Invalid("Initialization image consistency identity differs.");
        _=CanonicalImage(image,true);
    }
    private static string ImageIdentity(LocalRaidInitializationImage image)=>Convert.ToHexString(SHA256.HashData(CanonicalImage(image,false)));
    private sealed class ImageStream : MemoryStream
    {
        public override void Write(byte[] buffer,int offset,int count)
        {if(Length+count>65536)throw Invalid("Canonical UTF8 initialization image exceeds 65536 bytes.");base.Write(buffer,offset,count);}
        public override void Write(ReadOnlySpan<byte> buffer)
        {if(Length+buffer.Length>65536)throw Invalid("Canonical UTF8 initialization image exceeds 65536 bytes.");base.Write(buffer);}
    }
    private static void S(Utf8JsonWriter writer,string name,string value)
    {Text(value,name);writer.WriteString(name,value);}
    private static void ScopeJson(Utf8JsonWriter w,StageExecutionScope s)
    {
        w.WriteStartObject();w.WriteString("Owner",s.Owner.ToString("N"));w.WriteNumber("Epoch",s.Epoch);w.WriteString("RaidId",s.RaidId.ToString("N"));
        w.WriteNumber("RaidType",s.RaidType);w.WriteNumber("StageIndex",s.StageIndex);w.WriteNumber("PhaseGeneration",s.PhaseGeneration);S(w,"SourceIdentity",s.SourceIdentity);w.WriteEndObject();
    }
    private static void MembersJson(Utf8JsonWriter w,IEnumerable<ushort> members)
    {w.WriteStartArray();foreach(ushort member in members)w.WriteNumberValue(member);w.WriteEndArray();}
    private static void SpanJson(Utf8JsonWriter w,StageSourceSpan span)
    {w.WriteStartObject();S(w,"ResourcePath",span.ResourcePath);w.WriteNumber("StartLine",span.StartLine);w.WriteNumber("EndLine",span.EndLine);S(w,"NormalizedLfUtf8Sha256",span.NormalizedLfUtf8Sha256);w.WriteEndObject();}
    private static void SymbolJson(Utf8JsonWriter w,StageSymbol symbol)
    {w.WriteStartObject();w.WriteNumber("Key",symbol.Key);S(w,"Name",symbol.Name);w.WriteEndObject();}
    private static void Maybe(Utf8JsonWriter w,string name,long? value)
    {if(value is {} v)w.WriteNumber(name,v);else w.WriteNull(name);}
    private static byte[] CanonicalImage(LocalRaidInitializationImage image,bool includeIdentity)
    {
        using var stream=new ImageStream();
        using(var w=new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();if(image.Mode!=LocalRaidMode.Normal)w.WriteNumber("Mode",(int)image.Mode);S(w,"Policy",image.Policy);if(includeIdentity)S(w,"Identity",image.Identity);
            w.WriteStartObject("Source");var source=image.Source;S(w,"RulePath",source.RulePath);S(w,"RuleEntrySha256",source.RuleEntrySha256);
            S(w,"RuleTextUtf8Sha256",source.RuleTextUtf8Sha256);S(w,"SymbolPath",source.SymbolPath);S(w,"SymbolEntrySha256",source.SymbolEntrySha256);S(w,"SymbolTextUtf8Sha256",source.SymbolTextUtf8Sha256);
            w.WriteStartObject("Archive");S(w,"Sha256",source.Archive!.Sha256);w.WriteNumber("Bytes",source.Archive.Bytes);w.WriteEndObject();w.WriteEndObject();
            w.WritePropertyName("Scope");ScopeJson(w,image.Scope);w.WriteString("EvidenceId",image.EvidenceId.ToString("N"));w.WriteNumber("ClockTick",image.ClockTick);
            S(w,"ActivatedAtUtc",image.ActivatedAtUtc.ToString("O",CultureInfo.InvariantCulture));w.WriteNumber("TimestampFrequency",image.TimestampFrequency);w.WriteNumber("OwnerSeed",image.OwnerSeed);
            w.WritePropertyName("Members");MembersJson(w,image.Members);
            w.WriteStartArray("HpSources");foreach(var h in image.HpSources.OrderBy(h=>h.Dungeon.Value))
            {w.WriteStartObject();w.WriteNumber("Dungeon",h.Dungeon.Value);if(h.SingleType is {} single)w.WriteNumber("SingleType",single);w.WriteStartObject("HpBinding");w.WritePropertyName("Symbol");SymbolJson(w,h.HpBinding.Symbol);w.WriteNumber("InitialValueRaw",h.HpBinding.InitialValueRaw);w.WriteEndObject();w.WriteNumber("InitialState",(int)h.InitialState);w.WritePropertyName("Source");SpanJson(w,h.Source);w.WriteEndObject();}w.WriteEndArray();
            w.WriteStartArray("Symbols");foreach(var v in image.Symbols.OrderBy(s=>s.Symbol.Key))
            {w.WriteStartObject();w.WritePropertyName("Symbol");SymbolJson(w,v.Symbol);w.WriteNumber("Value",v.Value);S(w,"SourceKind",v.SourceKind);w.WriteEndObject();}w.WriteEndArray();
            w.WriteStartArray("Dungeons");foreach(var d in image.Dungeons.OrderBy(d=>d.Dungeon.Value))
            {w.WriteStartObject();w.WriteNumber("Dungeon",d.Dungeon.Value);w.WriteNumber("Before",(int)d.Before);w.WriteNumber("After",(int)d.After);S(w,"SourceKind",d.SourceKind);w.WriteEndObject();}w.WriteEndArray();
            w.WritePropertyName("Mechanics");MechanicsJson(w,image.Mechanics);w.WriteEndObject();
        }
        return stream.ToArray();
    }
    private static void PresenceRunJson(Utf8JsonWriter w,PreyAreaRunBinding run)
    {
        w.WriteStartObject();w.WriteNumber("Area",run.Area);w.WriteNumber("Dungeon",run.Dungeon.Value);w.WriteString("PartyId",run.PartyId.ToString("N"));w.WriteString("RunId",run.RunId.ToString("N"));
        w.WritePropertyName("Members");MembersJson(w,run.Members);w.WriteEndObject();
    }
    private static void PresenceJson(Utf8JsonWriter w,PreyAreaPresence p)
    {
        w.WriteStartObject();w.WritePropertyName("Scope");ScopeJson(w,p.Scope);w.WriteNumber("Version",p.Version);
        w.WriteStartArray("Runs");foreach(var run in p.Runs.OrderBy(r=>r.RunId))PresenceRunJson(w,run);w.WriteEndArray();
        w.WriteStartArray("PlacementHolds");foreach(var h in p.PlacementHolds.OrderBy(h=>h.Run.RunId)){w.WriteStartObject();w.WritePropertyName("Run");PresenceRunJson(w,h.Run);w.WriteString("EvidenceId",h.EvidenceId.ToString("N"));w.WriteEndObject();}w.WriteEndArray();w.WriteEndObject();
    }
    private static void MechanicsJson(Utf8JsonWriter w,LocalRaidMechanicsSnapshot m)
    {
        w.WriteStartObject();w.WritePropertyName("Scope");ScopeJson(w,m.Scope);w.WritePropertyName("Members");MembersJson(w,m.Members);
        if(m.PreyPresence is not {} presence)w.WriteNull("PreyPresence");else{w.WritePropertyName("PreyPresence");PresenceJson(w,presence);}
        if(m.Ship is not {} ship)w.WriteNull("Ship");else
        {
            w.WriteStartObject("Ship");w.WritePropertyName("Scope");ScopeJson(w,ship.Scope);w.WriteNumber("Version",ship.Version);S(w,"DefinitionIdentity",ship.DefinitionIdentity);S(w,"PolicyIdentity",ship.PolicyIdentity);
            w.WriteNumber("TimestampFrequency",ship.TimestampFrequency);w.WriteNumber("Hp",ship.Hp);w.WriteNumber("FromArea",ship.FromArea);w.WriteNumber("ToArea",ship.ToArea);w.WriteNumber("ArrivalUnixSeconds",ship.ArrivalUnixSeconds);
            w.WriteNumber("LastMonotonicTick",ship.LastMonotonicTick);w.WriteNumber("LastUnixSeconds",ship.LastUnixSeconds);w.WriteNumber("DamageRemainder",ship.DamageRemainder);w.WriteBoolean("Invincible",ship.Invincible);w.WriteNumber("ArmorRaw",ship.ArmorRaw);w.WriteEndObject();
        }
        if(m.Sanity is not {} sanity)w.WriteNull("Sanity");else
        {
            w.WriteStartObject("Sanity");w.WritePropertyName("Scope");ScopeJson(w,sanity.Scope);S(w,"DefinitionIdentity",sanity.DefinitionIdentity);S(w,"PolicyIdentity",sanity.PolicyIdentity);w.WriteNumber("Version",sanity.Version);w.WriteNumber("ClockTick",sanity.ClockTick);
            w.WritePropertyName("Roster");MembersJson(w,sanity.Roster);w.WriteStartArray("Members");foreach(var p in sanity.Members.OrderBy(p=>p.Key)){w.WriteStartObject();w.WriteNumber("Uid",p.Key);w.WriteNumber("Max",p.Value.Max);w.WriteNumber("Current",p.Value.Current);w.WriteEndObject();}w.WriteEndArray();
            w.WriteBoolean("RecoveryAlways",sanity.RecoveryAlways);Maybe(w,"NextAlwaysTick",sanity.NextAlwaysTick);Maybe(w,"NextRecoveryTick",sanity.NextRecoveryTick);Maybe(w,"RecoveryUntilTick",sanity.RecoveryUntilTick);
            w.WriteStartArray("Receipts");foreach(var p in sanity.Receipts.OrderBy(p=>p.Key)){w.WriteStartObject();w.WriteString("OperationId",p.Key.ToString("N"));w.WriteNumber("ExpectedVersion",p.Value.ExpectedVersion);S(w,"InputIdentity",p.Value.InputIdentity);w.WriteEndObject();}w.WriteEndArray();w.WriteEndObject();
        }
        w.WriteNull("SirocoForms");
        if(m.PreyAreas is not {} areas)w.WriteNull("PreyAreas");else
        {
            w.WriteStartObject("PreyAreas");if(areas.Mode!=LocalRaidMode.Normal)w.WriteNumber("Mode",(int)areas.Mode);w.WritePropertyName("Scope");ScopeJson(w,areas.Scope);w.WriteNumber("Version",areas.Version);S(w,"DefinitionIdentity",areas.DefinitionIdentity);S(w,"PolicyIdentity",areas.PolicyIdentity);w.WriteNumber("OwnerSeed",areas.OwnerSeed);w.WriteNumber("DrawCounter",areas.DrawCounter);w.WritePropertyName("Members");MembersJson(w,areas.Members);
            w.WriteStartArray("Areas");foreach(var p in areas.Areas.OrderBy(p=>p.Key)){w.WriteStartObject();w.WriteNumber("Area",p.Key);w.WriteNumber("Dungeon",p.Value.Dungeon);w.WriteNumber("TypeRaw",p.Value.TypeRaw);w.WriteEndObject();}w.WriteEndArray();
            w.WriteStartArray("Reservations");foreach(var p in areas.Reservations.OrderBy(p=>p.Key)){w.WriteStartObject();w.WriteNumber("Key",p.Key);w.WriteNumber("Dungeon",p.Value.Dungeon);w.WriteNumber("TargetArea",p.Value.TargetArea);w.WriteNumber("DueTick",p.Value.DueTick);w.WriteNumber("DeadlineUnixSeconds",p.Value.DeadlineUnixSeconds);w.WriteEndObject();}w.WriteEndArray();
            w.WriteNumber("LastTick",areas.LastTick);w.WriteNumber("LastUnixSeconds",areas.LastUnixSeconds);w.WriteNumber("LastStageVersion",areas.LastStageVersion);w.WriteNumber("LastPresenceVersion",areas.LastPresenceVersion);S(w,"LastPresenceIdentity",areas.LastPresenceIdentity);
            w.WriteStartArray("Receipts");foreach(var p in areas.Receipts.OrderBy(p=>p.Key)){w.WriteStartObject();w.WriteString("OperationId",p.Key.ToString("N"));w.WriteNumber("ExpectedVersion",p.Value.ExpectedVersion);S(w,"InputIdentity",p.Value.InputIdentity);w.WriteEndObject();}w.WriteEndArray();w.WriteEndObject();
        }
        if(m.FiendwarDomain is {} fw)
        {
            w.WriteStartObject("FiendwarDomain");w.WriteNumber("Version",fw.Version);w.WritePropertyName("Scope");ScopeJson(w,fw.Scope);w.WriteNumber("Seed",fw.RngSeed);w.WriteNumber("GuideRoute",fw.SingleGuideRoute);w.WriteEndObject();
        }
        w.WriteEndObject();
    }
}
