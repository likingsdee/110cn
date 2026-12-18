using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Resource consistency inputs, never actor/party/admission authority.
public sealed record SirocoGateActionEvidence(string DeclaredLiteral,SirocoBossResourceEvidence Source);
public sealed record SirocoGateResourceInput(LocalRaidDungeonDefinition Prepared,
    SirocoBossResourceEvidence DungeonSource,SirocoBossResourceEvidence MapSource,
    SirocoBossResourceEvidence MonsterSource,ImmutableArray<SirocoGateActionEvidence> Actions);
public sealed record SirocoGateSourceBinding(StageDungeonId Dungeon,StageSymbol Kill,StageSymbol ObjectSlot,
    StageMapId Map,int MonsterOrdinal,uint MonsterCode,LocalRaidDungeonDefinition Prepared,SirocoBossResourceEvidence DungeonSource,
    SirocoBossResourceEvidence MapSource,SirocoBossResourceEvidence MonsterSource,
    ImmutableArray<SirocoGateActionEvidence> Actions);

/// <summary>Version-specific immutable Normal/Hard four-gate source bindings.
/// The external resource owner verifies the archive bytes. Freeze checks supplied
/// evidence and typed consistency; it grants no HP, reset, actor or Ready fact.</summary>
public sealed partial class SirocoGateSourceBindings
{
    public const string Version="OrdinarySirocoGateSourceBindings/Components/v2";
    // Historical whole-source identity remains an evidence reference, not an
    // archive allowlist. Unrelated PVF edits may change the actual run fence.
    public const string ExpectedSourceIdentity="6BF6A50C8DE94716E59989EA65B8C15986746FEA6E1B8F2293B076951F846512";
    public const string ExpectedComponentSourceIdentity="30EF00568AB006D96B2E82A0910E394BF420BE2D8F4F400121901FBBABD5B77C";
    private const string MobRoot="Monster/KContents2/Siroco_raid_hard/Phase1/Boss/Nameless_Gate_Keeper_MK2/";
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly JsonSerializerOptions Json=new(){IncludeFields=true,MaxDepth=32};
    private SirocoGateSourceBindings(string sourceIdentity,string identity,StageSymbol revival,ImmutableArray<SirocoGateSourceBinding> bindings,
        ImmutableArray<SirocoBossResourceEvidence> actions)
    {SourceIdentity=sourceIdentity;Identity=identity;Revival=revival;Bindings=bindings;Actions=actions;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    public StageSymbol Revival {get;}
    public ImmutableArray<SirocoGateSourceBinding> Bindings {get;}
    public ImmutableArray<SirocoBossResourceEvidence> Actions {get;}
    private sealed record Spec(uint Dungeon,uint Map,uint Code,string DgnPath,string DgnHash,string SourceHash,
        string LayoutHash,string MapPath,string MapHash,string MobPath,string MobHash);
    private static readonly Spec[] Specs=[new Spec(100000231U,100000713U,109011186U,"Dungeon/KContents2/Siroco_raid_hard/Phase1/100000231_Broken_Door_1.dgn","3D51169C8C05C814B6A8B5E11726C28879CB0260964636AD76303ECDB55030D4","F00A70624762FB2366D0234A1F82E957861705961EA6D719CFE5D32CE27FA3BB","6BA6C597386CCC75EB4961836890B2BA802604ACC13AEE51683789BAE97D81C5","Map/KContents2/Siroco_raid_hard/Phase1/BrokenDoor/100000231_100000713_(3,0).map","F1FCD3A97C7D6FC4DDE67EDE1AF5C277FC2B8E57698A927F3B763055F781A4A3","Monster/KContents2/Siroco_raid_hard/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_0.mob","0ED855DA87D565D3F540E405B579EE19A288AE29AA4556A04CE4B0AE8A624E8E"),
new Spec(100000232U,100000773U,109011187U,"Dungeon/KContents2/Siroco_raid_hard/Phase1/100000232_Broken_Door_2.dgn","639C897591B6905EA899B513844CCD79A9E8DC4E8E9F5718E0837296DF6808E3","C4E168FE84A230E8CE55FB1F50D79C3198039E49694AE850C47996F6EC76B173","A804ED072BC12B0D3DB8710EACEFEBC84B94956C5D8F39CE83E7FB23EF5505AC","Map/KContents2/Siroco_raid_hard/Phase1/BrokenDoor/100000231_100000713_(3,0)_2.map","87B1D6A22A9DFB21A2354F962860C0EEF936559DE5BC7D9290ADE3FC909D21B5","Monster/KContents2/Siroco_raid_hard/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_1.mob","C843C33B1F489A403ED87FA6E7FAF6E7C2585F5D080C3DFCE05B9F727131D027"),
new Spec(100000233U,100000774U,109011188U,"Dungeon/KContents2/Siroco_raid_hard/Phase1/100000233_Broken_Door_3.dgn","6FB82141AFF0B861215AE2F414964051DF24FE67227ADD10D4D0C26CAAB861D7","97CD7E33287B4568E073640DA2F48F53C795793C7C6CA04F1F4B3063DA68E6DC","51CCE62EC4819E64943F36441C28804067A9BC6DF8E44CA5B0EF5BBFEF2AF063","Map/KContents2/Siroco_raid_hard/Phase1/BrokenDoor/100000231_100000713_(3,0)_3.map","A94E70B8561BA61C09C7AF6EF3F68B5A574B937AB627AC8C15F8F2664F06A4E4","Monster/KContents2/Siroco_raid_hard/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_2.mob","CFC6CFF6EC597E0237FF9E8AB20CC48820E09D1916F99A899F81AD20D26A5833"),
new Spec(100000234U,100000775U,109011201U,"Dungeon/KContents2/Siroco_raid_hard/Phase1/100000234_Broken_Door_4.dgn","91B59D63586A311E41C8F19AD67520C329A650E49B5BCE860D6BE464257FCB05","949F9C70807671DA3F26C5425649F334A7A173E73824B35EA71F0657BFA42177","41EE721D10C9EB4E3874CA3E0CC98E522ABD2D759A0BE2021186C1CEF8ABF5C4","Map/KContents2/Siroco_raid_hard/Phase1/BrokenDoor/100000231_100000713_(3,0)_4.map","4E10281D31060091E645F91B7E789B4A4ADCBF6B3F9013F27ADA8879D02BC903","Monster/KContents2/Siroco_raid_hard/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_3.mob","DA1E5016DB9C0EE5EE293FB404AF8B27A55C527CC43080C6B7537098A46D13B0")];
    private static readonly ImmutableDictionary<string,string> ActHashes=new Dictionary<string,string>(StringComparer.Ordinal)
    {["Proc.act"]="E74F20B830DFC8F2B4DC644FB4A3A137097EB9395839C9B3A9A1F1639E2D8513",
["Last.act"]="5768D4E2B1234E435B77D818EAEA16E3E7EBC748BBA1E8BCE764CD520FD76C15",
["Etc_0_0.act"]="DE24B68239C13CC0CB7B18B989701BE0EAC06A039992BA69CB448EE1A244D288",
["Etc_1.act"]="C076CE206985071F2DC6DDDD21410B8A1A5A82969A658EBE9C1D2ACA2B290F19",
["Etc_2.act"]="6233AF0EE4662DF8370F4D628977031D79EF4DEDF3CF76FCA68FB4EF0FD64855",
["Etc_3.act"]="5BE385E18F45AE71EB4C20CAB480B2D870E4CDD20B69CB150AE885E00E65C02A",
["Etc_0_1.act"]="98333FDE06E21CCA575E9AF77F1CC92A3EB42091DE006256B140D03606CA0F7E",
["Etc_0_2.act"]="CBAF71AD7527F8B3ED97665716428DA38EF9319BE36742707E955E1B5FDF14DC",
["Etc_0_3.act"]="94E76D4F4F04D8E4001CA5C4D484CE14E338BF1797501E67DE9D5BA76913432A"}.ToImmutableDictionary(StringComparer.Ordinal);
    private static InvalidDataException Invalid(string detail)=>new("Invalid Siroco gate resource binding: "+detail);
    private static bool Hash(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    private static void Text(string? s)
    {
        if(string.IsNullOrEmpty(s)||s.Length>4096||s.Contains('\0'))throw Invalid("missing/oversized source text");
        try{_=Utf8.GetByteCount(s);}catch(EncoderFallbackException e){throw new InvalidDataException("Invalid source UTF16",e);}
    }
    private static void Span(StageSourceSpan? s,string path,StageSourceSpan? parent=null)
    {
        if(s is null||s.ResourcePath!=path||s.StartLine<1||s.EndLine<s.StartLine||!Hash(s.NormalizedLfUtf8Sha256)
            ||parent is not null&&(s.StartLine<parent.StartLine||s.EndLine>parent.EndLine))throw Invalid("source span");
    }
    private static void Evidence(SirocoBossResourceEvidence? e,StageArchiveIdentity archive,string path,string hash,bool allowDynamicHashes)
    {
        if(e is null||e.Archive!=archive||!e.ResourcePath.Equals(path,StringComparison.OrdinalIgnoreCase)
            ||!Hash(e.EntrySha256)||(!allowDynamicHashes&&e.EntrySha256!=hash))
            throw Invalid("unknown, foreign or mismatched raw entry "+path);
    }
    private static StageSymbol Symbol(StageProgram p,int key,string name)
    {
        if(!p.Symbols.TryGetValue(name,out var s)||s.Key!=key||s.Name!=name)throw Invalid("canonical "+name);
        return s;
    }
    public static SirocoGateSourceBindings Freeze(StageProgram program,ImmutableArray<SirocoGateResourceInput> inputs,
        CancellationToken token=default,bool allowDynamicSourceHashes=false)
    {
        token.ThrowIfCancellationRequested();
        if(program is null||program.RaidType!=6||program.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Hard)||program.Common is not {PhaseMax:2}
            ||program.Source is not {} source||source.Archive is not {} archive||!Hash(archive.Sha256)||archive.Bytes<=0
            ||!Hash(source.RuleEntrySha256)||!Hash(source.RuleTextUtf8Sha256)||!Hash(source.SymbolEntrySha256)||!Hash(source.SymbolTextUtf8Sha256)
            ||program.Stages.IsDefault||program.Stages.Length!=2||program.Stages.Any(s=>s is null)
            ||program.Stages[0].WireIndex!=0||program.Stages[1].WireIndex!=1||program.Symbols is null
            ||program.Symbols.Count>4096||program.Symbols.Any(p=>p.Key!=p.Value.Name||p.Value.Key<0)||program.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=program.Symbols.Count)
            throw Invalid("complete Normal/Hard source/archive/symbol table");
        var (specs,componentSource,mobRoot,actHashes,version)=program.Mode==LocalRaidMode.Hard
            ?(HardSpecs,HardComponentSourceIdentity,HardMobRoot,HardActHashes,HardVersion)
            :(Specs,ExpectedComponentSourceIdentity,MobRoot,ActHashes,Version);
        Text(source.RulePath);Text(source.SymbolPath);
        foreach(var phase in program.Stages)Span(phase.Source,source.RulePath);
        // Exact rule/symbol entries, normalized text and phase spans remain
        // pinned. The archive is verified by the resource owner and must match
        // every evidence row; its unrelated entries are not gameplay rules.
        string actualComponentSource=StageRuntimeKernel.SourceIdentity(program with {Source=source with {Archive=null}});
        if(!allowDynamicSourceHashes&&actualComponentSource!=componentSource)
            throw Invalid("different selected-mode component source identity");
        string sourceIdentity=StageRuntimeKernel.SourceIdentity(program);
        var current=program.Stages[0];
        if(current.Dungeons.IsDefault||current.Dungeons.Length is <4 or >256||current.Dungeons.Any(d=>d is null)
            ||current.Dungeons.Select(d=>d.Id).Distinct().Count()!=current.Dungeons.Length
            ||!current.Dungeons.Where(d=>d.TypeRaw=="gate of rule").Select(d=>d.Id.Value).Order().SequenceEqual(specs.Select(s=>checked((int)s.Dungeon))))
            throw Invalid("exact four declared gate dungeons");
        if(inputs.IsDefault||inputs.Length!=4||inputs.Any(x=>x is null||x.Prepared is null)
            ||inputs.Select(x=>x.Prepared.Dungeon).Distinct().Count()!=4)throw Invalid("four unique complete resource inputs");
        var revival=Symbol(program,202,"REVIVAL BOSS MONSTER");
        var bindings=ImmutableArray.CreateBuilder<SirocoGateSourceBinding>(4);
        var union=new Dictionary<string,SirocoBossResourceEvidence>(StringComparer.Ordinal);
        using var data=new MemoryStream();using var writer=new BinaryWriter(data,Utf8,leaveOpen:true);
        writer.Write(version);writer.Write(sourceIdentity);writer.Write(componentSource);
        // Bind every consumed source/declaration metadata field, not just the
        // raw SourceIdentity (which deliberately does not authenticate typed IR).
        Canonical(writer,new{program.Source,PhaseMax=program.Common.PhaseMax,
            Phases=program.Stages.Select(s=>new{s.WireIndex,s.Source}).ToArray(),GateDeclarations=current.Dungeons.Where(d=>d.TypeRaw=="gate of rule").OrderBy(d=>d.Id.Value).ToArray()},token);
        Canonical(writer,revival,token);
        var ordered=inputs.OrderBy(x=>x.Prepared.Dungeon).ToArray();
        for(int n=0;n<4;n++)
        {
            token.ThrowIfCancellationRequested();var input=ordered[n];var expected=specs[n];var prepared=input.Prepared;
            if(prepared.Mode!=program.Mode||prepared.RaidType!=6||prepared.StageIndex!=0||prepared.Dungeon!=expected.Dungeon
                ||!Hash(prepared.SourceHash)||(!allowDynamicSourceHashes&&prepared.SourceHash!=expected.SourceHash)
                ||prepared.Layout is not {} layout||layout.Id!=expected.Dungeon
                ||!Hash(layout.ResourceHash)||(!allowDynamicSourceHashes&&layout.ResourceHash!=expected.LayoutHash)
                ||prepared.LocalPlacementPolicy is not null||layout.BossX!=3||layout.BossY!=0||layout.Start is null
                ||layout.UsesOrdinaryRewards||layout.UsesOrdinaryMonsterDrops||layout.EntryFatigueCost!=0||layout.RoomFatigueCost!=0)
                throw Invalid("dedicated exact static prepared layout");
            var declaration=current.Dungeons.Single(d=>d.Id.Value==expected.Dungeon);Span(declaration.Source,source.RulePath,current.Source);
            // Both actual scopes retain the ordinary symbol aliases 50..53.
            var hp=Symbol(program,50+n,$"{100000231+n} DGN HP");
            if(declaration.TypeRaw!="gate of rule"||declaration.HpBinding is not {} binding||binding.Symbol!=hp||binding.InitialValueRaw!=1
                ||declaration.PartyMax!=1||declaration.InitialState!=StageDungeonState.Open)throw Invalid("gate HP/type/admission declarations");
            var kill=Symbol(program,203+n,$"GATE{n+1} KILL BOSS MONSTER");var slot=Symbol(program,232+n,$"GATE{n+1} OBJECT");
            Evidence(input.DungeonSource,archive,expected.DgnPath,expected.DgnHash,allowDynamicSourceHashes);
            Evidence(input.MapSource,archive,expected.MapPath,expected.MapHash,allowDynamicSourceHashes);
            Evidence(input.MonsterSource,archive,expected.MobPath,expected.MobHash,allowDynamicSourceHashes);
            if(layout.Rooms.IsDefault||layout.Rooms.Length>256)throw Invalid("bounded complete room table");
            var rooms=layout.Rooms.IsEmpty?ImmutableArray.Create(layout.Start):layout.Rooms;
            if(rooms.Any(r=>r is null||r.Monsters.IsDefault||r.Companions.IsDefault||r.Monsters.Length>4096||r.Companions.Length>4096)||rooms.Select(r=>(r.X,r.Y)).Distinct().Count()!=rooms.Length
                ||!rooms.Any(r=>ReferenceEquals(r,layout.Start)))throw Invalid("unique canonical room table/start");
            int monsterRows=0;var bosses=new List<(LocalDungeonRoom Room,int Ordinal,LocalDungeonMonster Monster)>();
            foreach(var room in rooms)
            {
                token.ThrowIfCancellationRequested();monsterRows=checked(monsterRows+room.Monsters.Length+room.Companions.Length);
                if(monsterRows>4096||room.CinematicLayer is not null)throw Invalid("unsupported or excessive alternate actor scenes");
                for(int i=0;i<room.Monsters.Length;i++)
                {var m=room.Monsters[i];if(m is null||m.Type>3)throw Invalid("missing or unknown monster row");if(m.Type==3)bosses.Add((room,i,m));}
            }
            if(bosses.Count!=1||bosses[0] is not {Room.X:3,Room.Y:0,Ordinal:0,Monster.Level:135,Monster.Type:3,Monster.BlocksRoom:true,Monster.Dummy:false,Monster.AiScriptIndex:null}
                ||bosses[0].Room.MapId!=expected.Map||bosses[0].Monster.Code!=expected.Code)throw Invalid("unique exact generated Type3 boss row");
            if(input.Actions.IsDefault||input.Actions.Length!=6||input.Actions.Any(a=>a is null)
                ||input.Actions.Select(a=>a.DeclaredLiteral).Distinct(StringComparer.Ordinal).Count()!=6)throw Invalid("six unique declared action relations");
            string[] names=["Proc.act","Last.act",$"Etc_0_{n}.act","Etc_1.act","Etc_2.act","Etc_3.act"];
            foreach(var name in names)
            {
                token.ThrowIfCancellationRequested();string literal="Action/"+name;
                var matches=input.Actions.Where(a=>a.DeclaredLiteral==literal).ToArray();if(matches.Length!=1)throw Invalid("missing or unknown declared ACT relation");
                var action=matches[0];string path=mobRoot+literal;Evidence(action.Source,archive,path,actHashes[name],allowDynamicSourceHashes);
                if(union.TryGetValue(path,out var old)&&old!=action.Source)throw Invalid("shared action evidence changed");union[path]=action.Source;
            }
            var actions=input.Actions.OrderBy(a=>a.DeclaredLiteral,StringComparer.Ordinal).ToImmutableArray();
            var frozen=new SirocoGateSourceBinding(declaration.Id,kill,slot,new(checked((int)bosses[0].Room.MapId)),bosses[0].Ordinal,bosses[0].Monster.Code,prepared,input.DungeonSource,input.MapSource,input.MonsterSource,actions);
            Canonical(writer,frozen,token);bindings.Add(frozen);
        }
        if(union.Count!=9)throw Invalid("nine-action union");
        token.ThrowIfCancellationRequested();writer.Flush();string identity=Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0,checked((int)data.Length))));
        return new(sourceIdentity,identity,revival,bindings.ToImmutable(),union.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>p.Value).ToImmutableArray());
    }
    // IncludeFields preserves tuple fields in typed metadata. Canonical object
    // ordering removes dictionary insertion order; array order remains binding.
    private static void Canonical(BinaryWriter writer,object value,CancellationToken token)
    {
        int nodes=0;var seen=new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Validate(object? v,int depth)
        {
            token.ThrowIfCancellationRequested();if(v is null)return;
            if(++nodes>65536||depth>32)throw Invalid("typed metadata budget");
            if(v is string text){if(text.Length>262144)throw Invalid("typed text budget");try{_=Utf8.GetByteCount(text);}catch(EncoderFallbackException e){throw new InvalidDataException("Invalid typed UTF16",e);}return;}
            var type=v.GetType();if(type.IsPrimitive||type.IsEnum||v is decimal or DateTime or DateTimeOffset or Guid)return;
            if(!type.IsValueType&&!seen.Add(v))return;
            if(v is IEnumerable sequence){int count=0;foreach(var item in sequence){if(++count>8192)throw Invalid("typed collection budget");Validate(item,depth+1);}return;}
            foreach(var p in type.GetProperties(BindingFlags.Public|BindingFlags.Instance).Where(p=>p.CanRead&&p.GetIndexParameters().Length==0))
            {
                var ignore=p.GetCustomAttribute<JsonIgnoreAttribute>();if(ignore?.Condition==JsonIgnoreCondition.Always)continue;
                object? child=p.GetValue(v);if(!Omitted(ignore,p.PropertyType,child))Validate(child,depth+1);
            }
            foreach(var f in type.GetFields(BindingFlags.Public|BindingFlags.Instance))
            {
                var ignore=f.GetCustomAttribute<JsonIgnoreAttribute>();if(ignore?.Condition==JsonIgnoreCondition.Always)continue;
                object? child=f.GetValue(v);if(!Omitted(ignore,f.FieldType,child))Validate(child,depth+1);
            }
        }
        // Budget exactly the metadata that JsonSerializer writes. In
        // particular, optional default ImmutableArrays marked WhenWritingDefault
        // have no enumerator and are omitted, while explicit empty arrays and
        // every populated field still enter the canonical digest below.
        static bool Omitted(JsonIgnoreAttribute? ignore,Type type,object? value)=>ignore?.Condition switch
        {
            JsonIgnoreCondition.WhenWritingNull=>value is null,
            JsonIgnoreCondition.WhenWritingDefault=>value is null||type.IsValueType&&Equals(value,Activator.CreateInstance(type)),
            _=>false
        };
        Validate(value,0);JsonElement json;
        try{json=JsonSerializer.SerializeToElement(value,value.GetType(),Json);}catch(Exception e)when(e is JsonException or NotSupportedException or InvalidOperationException){throw new InvalidDataException("Invalid typed metadata serialization",e);}
        if(json.GetRawText().Length>262144)throw Invalid("serialized metadata budget");
        void Write(JsonElement e)
        {
            token.ThrowIfCancellationRequested();writer.Write((byte)e.ValueKind);
            if(e.ValueKind==JsonValueKind.Object){var properties=e.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal).ToArray();writer.Write(properties.Length);foreach(var p in properties){writer.Write(p.Name);Write(p.Value);}}
            else if(e.ValueKind==JsonValueKind.Array){writer.Write(e.GetArrayLength());foreach(var item in e.EnumerateArray())Write(item);}
            else writer.Write(e.ValueKind==JsonValueKind.String?e.GetString()!:e.GetRawText());
        }
        Write(json);
    }
}
