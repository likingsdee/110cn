using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
namespace Serve100.Game;
internal static class OzmaDomainKernel
{
    private static OzmaDomainException Fail(string code,string message)=>new(code,message);
    private static bool Digest(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    private static string Hash(Action<BinaryWriter> append)
    {
        try{using var s=new MemoryStream();using(var w=new BinaryWriter(s,new UTF8Encoding(false,true),true))append(w);return Convert.ToHexString(SHA256.HashData(s.GetBuffer().AsSpan(0,checked((int)s.Length))));}
        catch(EncoderFallbackException){throw Fail("InvalidSource","Strict Unicode required.");}
    }
    private static void Span(BinaryWriter w,StageSourceSpan s){w.Write(s.ResourcePath);w.Write(s.StartLine);w.Write(s.EndLine);w.Write(s.NormalizedLfUtf8Sha256);}
    private static void Scope(BinaryWriter w,StageExecutionScope s){w.Write(s.Owner.ToByteArray());w.Write(s.Epoch);w.Write(s.RaidId.ToByteArray());w.Write(s.RaidType);w.Write(s.StageIndex);w.Write(s.PhaseGeneration);w.Write(s.SourceIdentity);}
    private static bool ValidSpan(StageSourceSpan? s,string path,StageSourceSpan? parent=null)=>s is not null&&s.ResourcePath==path&&s.StartLine>0&&s.EndLine>=s.StartLine&&Digest(s.NormalizedLfUtf8Sha256)&&(parent is null||s.StartLine>=parent.StartLine&&s.EndLine<=parent.EndLine);
    private static StageSymbol Symbol(StageProgram p,int key,string name)=>p.Symbols.TryGetValue(name,out var s)&&s.Key==key&&s.Name==name?s:throw Fail("InvalidSource","Reserved symbol binding differs.");
    private static OzmaDomainKind Kind(StageAction a)=>a switch {StageSubtractMax=>OzmaDomainKind.PatternHpRecomputed,StageOzmaEmblemAdventRandomParty=>OzmaDomainKind.EmblemSelected,StageOzmaPatternCounterStartTime=>OzmaDomainKind.CounterStarted,StageOzmaLastPatternStart=>OzmaDomainKind.LastPatternStarted,_=>throw Fail("UnsupportedAction","Only four source-bound Ozma actions are supported.")};
    private static void Action(BinaryWriter w,StageAction a)
    {
        w.Write((int)Kind(a));Span(w,a.Source);
        if(a is StageSubtractMax s)foreach(var v in new[]{s.MaxHp,s.PatternHp,s.FirstDamage,s.LastDamage}){w.Write(v.Key);w.Write(v.Name);}
    }
    private static ImmutableArray<int> Raw(StageProgram p,ImmutableArray<StageRawRow> rows,string tag,BinaryWriter? w=null)
    {
        if(rows.IsDefault||rows.Length!=2||rows.Any(r=>r is null||r.Atoms.IsDefault||!ValidSpan(r.Source,p.Source.RulePath))
            ||rows[0].Tag!=tag||rows[1].Tag!="/"+tag||rows[0].Atoms.IsDefaultOrEmpty||rows[0].Atoms.Length%2!=0||!rows[1].Atoms.IsEmpty||rows[0].Atoms.Length>1024)throw Fail("InvalidSource","Complete typed admission pairs required.");
        var values=ImmutableArray.CreateBuilder<int>();
        foreach(var row in rows)
        {
            if(w is not null){w.Write(row.Tag);Span(w,row.Source);w.Write(row.Atoms.Length);}
            foreach(var atom in row.Atoms)
            {
                if(atom is not StageRawInteger n||n.Line<=0||!int.TryParse(n.Raw,System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out int raw)||raw!=n.Value)throw Fail("InvalidSource","Admission atoms must retain valid integer source tokens.");
                values.Add(n.Value);if(w is not null){w.Write(n.Value);w.Write(n.Raw);w.Write(n.Line);}
            }
        }
        return values.ToImmutable();
    }
    internal static OzmaDomainDefinition Freeze(StageProgram p)
    {
        if(p is null||p.Source is null||p.Common is null||p.Special is null||p.Symbols is null||p.RaidType!=7||p.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide)||p.Common.PhaseMax!=2||p.Stages.IsDefault||p.Stages.Length!=2
            ||p.Stages.Any(s=>s is null)||!p.Stages.Select(s=>s.WireIndex).Order().SequenceEqual(new byte[]{0,1})||p.Source.Archive is not {} archive||!Digest(archive.Sha256)||archive.Bytes<=0
            ||string.IsNullOrWhiteSpace(p.Source.RulePath)||string.IsNullOrWhiteSpace(p.Source.SymbolPath)||!Digest(p.Source.RuleEntrySha256)||!Digest(p.Source.RuleTextUtf8Sha256)||!Digest(p.Source.SymbolEntrySha256)||!Digest(p.Source.SymbolTextUtf8Sha256)
            ||p.Common.RaidMemberMax is <1 or >64||p.Common.RaidPartyMax is <1 or >64||p.Symbols.Count>4096||p.Symbols.Any(s=>s.Key!=s.Value.Name||s.Value.Key<0||string.IsNullOrEmpty(s.Key))||p.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=p.Symbols.Count)throw Fail("InvalidSource","Complete ordinary two-phase Ozma source required.");
        var max=Symbol(p,303,"OZMA PATTERN MAX HP");var hp=Symbol(p,302,"OZMA PATTERN HP");var first=Symbol(p,234,"THRONECHAOS1 DAMAGE");_=Symbol(p,235,"THRONECHAOS2 DAMAGE");var third=Symbol(p,236,"THRONECHAOS3 DAMAGE");var last=p.Mode==LocalRaidMode.Guide?first:third;_=Symbol(p,249,"OZMA PATTERN EMBLEM START");
        var actions=ImmutableArray.CreateBuilder<StageAction>();var ids=new HashSet<int>();
        foreach(var stage in p.Stages)
        {
            if(!ValidSpan(stage.Source,p.Source.RulePath)||stage.Dungeons.IsDefault||stage.Rules.IsDefault||stage.Dungeons.Length>256||stage.Rules.Any(r=>r is null||r.OrderedActions.IsDefault)
                ||stage.Dungeons.Any(d=>d is null||d.Id.Value<=0||d.PartyMax is <1 or >64||!ValidSpan(d.Source,p.Source.RulePath,stage.Source))||stage.Dungeons.Select(d=>d.Id).Distinct().Count()!=stage.Dungeons.Length)throw Fail("InvalidSource","Invalid stage source.");
            foreach(var d in stage.Dungeons)ids.Add(d.Id.Value);
            foreach(var a in stage.Rules.SelectMany(r=>r.OrderedActions).Where(a=>a is StageSubtractMax or StageOzmaEmblemAdventRandomParty or StageOzmaPatternCounterStartTime or StageOzmaLastPatternStart))
            {
                if(stage.WireIndex!=1||!ValidSpan(a.Source,p.Source.RulePath,stage.Source)||a is StageSubtractMax s&&(s.MaxHp!=max||s.PatternHp!=hp||s.FirstDamage!=first||s.LastDamage!=last))throw Fail("InvalidSource","Unknown Ozma action/operand/source binding.");actions.Add(a);
            }
        }
        var required=p.Mode==LocalRaidMode.Guide?new[]{OzmaDomainKind.PatternHpRecomputed,OzmaDomainKind.CounterStarted}:Enum.GetValues<OzmaDomainKind>();
        if(actions.Count>128||required.Any(k=>!actions.Any(a=>Kind(a)==k))
            ||p.Mode==LocalRaidMode.Guide&&actions.Any(a=>!required.Contains(Kind(a))))throw Fail("InvalidSource","Ozma actions differ from the complete selected mode contract.");
        var enter=ImmutableArray.CreateBuilder<OzmaEnterDeclaration>();var move=ImmutableArray.CreateBuilder<OzmaMoveDeclaration>();var ev=Raw(p,p.Special.OzmaCheckEnterDungeonRaw,"CHECK ENTER DUNGEON");var mv=Raw(p,p.Special.OzmaCheckMoveMapRaw,"CHECK MOVE MAP");
        for(int n=0;n<ev.Length;n+=2){if(!ids.Contains(ev[n])||ev[n+1]<=0||enter.Any(e=>e.Dungeon.Value==ev[n]))throw Fail("InvalidSource","Invalid/duplicate enter declaration.");enter.Add(new(new(ev[n]),new(ev[n+1]),p.Special.OzmaCheckEnterDungeonRaw[0].Source));}
        for(int n=0;n<mv.Length;n+=2){if(mv[n]<=0||mv[n+1] is <0 or >3||move.Any(e=>e.Map.Value==mv[n]))throw Fail("InvalidSource","Invalid/duplicate move declaration.");move.Add(new(new(mv[n]),mv[n+1],p.Special.OzmaCheckMoveMapRaw[0].Source));}
        string identity=Hash(w=>
        {
            w.Write("ozma-domain-source/v1");w.Write(StageRuntimeKernel.SourceIdentity(p));var s=p.Source;w.Write(s.RulePath);w.Write(s.RuleEntrySha256);w.Write(s.RuleTextUtf8Sha256);w.Write(s.SymbolPath);w.Write(s.SymbolEntrySha256);w.Write(s.SymbolTextUtf8Sha256);w.Write(archive.Sha256);w.Write(archive.Bytes);w.Write(p.Common.RaidMemberMax);w.Write(p.Common.RaidPartyMax??64);
            w.Write(p.Symbols.Count);foreach(var v in p.Symbols.Values.OrderBy(s=>s.Key)){w.Write(v.Key);w.Write(v.Name);}
            foreach(var stage in p.Stages.OrderBy(s=>s.WireIndex)){w.Write(stage.WireIndex);Span(w,stage.Source);w.Write(stage.Dungeons.Length);foreach(var d in stage.Dungeons.OrderBy(d=>d.Id.Value)){w.Write(d.Id.Value);w.Write(d.PartyMax);Span(w,d.Source);}}
            w.Write(actions.Count);foreach(var a in actions)Action(w,a);_=Raw(p,p.Special.OzmaCheckEnterDungeonRaw,"CHECK ENTER DUNGEON",w);_=Raw(p,p.Special.OzmaCheckMoveMapRaw,"CHECK MOVE MAP",w);
        });return new(p,identity,actions.ToImmutable(),enter.ToImmutable(),move.ToImmutable());
    }
    private static string Frame(OzmaDomainDefinition d,OzmaDomainFrame f,OzmaDomainPolicy policy)
    {
        var s=f.Scope;
        if(s is null||s.SourceIdentity!=d.SourceIdentity||s.RaidType!=7||s.StageIndex!=1||s.Owner==Guid.Empty||s.RaidId==Guid.Empty||s.Epoch<=0||s.PhaseGeneration<=0||f.StageVersion<0||f.PresenceVersion<0||f.EvidenceId==Guid.Empty
            ||f.Moment.Tick<0||f.Moment.UnixSeconds is <0 or >int.MaxValue||f.Members.IsDefaultOrEmpty||f.Members.Length>d.Program.Common.RaidMemberMax||f.Members.Any(u=>u is 0 or ushort.MaxValue)||f.Members.Distinct().Count()!=f.Members.Length
            ||f.Runs.IsDefault||f.Runs.Length>(d.Program.Common.RaidPartyMax??64)||f.VmSymbols is null||f.VmSymbols.Count>4096||f.VmSymbols.Keys.Any(k=>!d.Program.Symbols.Values.Any(s=>s.Key==k)))throw Fail("InvalidOwnerFrame","Actual scope/roster/paired clock/VM/run frame required.");
        var people=new HashSet<ushort>();var parties=new HashSet<Guid>();var runs=new HashSet<Guid>();var stage=d.Program.Stages.Single(s=>s.WireIndex==1);
        foreach(var r in f.Runs)
        {
            if(r is null||r.PartyId==Guid.Empty||r.RunId==Guid.Empty||r.Version<0||!parties.Add(r.PartyId)||!runs.Add(r.RunId)||!stage.Dungeons.Any(x=>x.Id==r.Dungeon)||r.Members.IsDefaultOrEmpty||r.Members.Length>4||r.Members.Any(u=>!f.Members.Contains(u)||!people.Add(u)))throw Fail("InvalidOwnerFrame","Real unique run/party/member binding required.");
            if(d.Program.Mode==LocalRaidMode.Guide&&(r.Members.Length!=1||r.NativePartyIndex!=1))throw Fail("InvalidOwnerFrame","Guide uses its sole real member in native group1.");
        }
        foreach(var group in f.Runs.GroupBy(r=>r.Dungeon))if(group.Count()>stage.Dungeons.Single(d=>d.Id==group.Key).PartyMax)throw Fail("InvalidOwnerFrame","Source dungeon party capacity exceeded.");
        if(policy.NativePartyIndices&&(f.Runs.Any(r=>r.NativePartyIndex is null or <1 or >3)
            ||f.Runs.Select(r=>r.NativePartyIndex).Distinct().Count()!=f.Runs.Length))throw Fail("InvalidOwnerFrame","Actual native roster group indices1..3 must be present and unique.");
        return Hash(w=>{Scope(w,s);w.Write(f.PresenceVersion);w.Write(f.Members.Length);foreach(ushort u in f.Members)w.Write(u);w.Write(f.Runs.Length);foreach(var r in f.Runs.OrderBy(r=>r.PartyId)){w.Write(r.PartyId.ToByteArray());w.Write(r.RunId.ToByteArray());w.Write(r.Version);w.Write(r.Dungeon.Value);w.Write(r.EligibleForBossPattern);w.Write(r.Members.Length);foreach(ushort u in r.Members)w.Write(u);if(r.NativePartyIndex is {} index){w.Write("native-roster-group/v1");w.Write(index);}}});
    }
    internal static OzmaDomainSnapshot Create(OzmaDomainDefinition d,OzmaDomainFrame f,ulong s,OzmaDomainPolicy p,CancellationToken t)
    {t.ThrowIfCancellationRequested();string presence=Frame(d,f,p);return new(f.Scope,d.Identity,p.Identity,0,s,0,f.Members,f.StageVersion,f.PresenceVersion,presence,f.Moment,false,null,null,ImmutableDictionary<Guid,OzmaDomainReceipt>.Empty);}
    internal static OzmaDomainPlan Plan(OzmaDomainDefinition d,OzmaDomainSnapshot b,OzmaDomainInput i,OzmaDomainPolicy p,CancellationToken t)
    {
        t.ThrowIfCancellationRequested();
        if(b is null||i is null||i.Frame is null||b.Members.IsDefaultOrEmpty||i.Frame.Members.IsDefaultOrEmpty)throw Fail("InvalidOwnerFrame","Complete immutable current roster/frame required.");
        if(b.DefinitionIdentity!=d.Identity)throw Fail("DefinitionMismatch","Frozen source changed.");if(b.PolicyIdentity!=p.Identity)throw Fail("PolicyMismatch","Explicit local policy changed.");
        if(i.Scope!=b.Scope)throw Fail("ScopeMismatch","Owner/phase source changed.");if(i.OwnerSeed!=b.OwnerSeed)throw Fail("SeedMismatch","Frozen owner seed changed.");
        if(i.ExpectedVersion<0||i.OperationId==Guid.Empty||i.EvidenceId==Guid.Empty||i.Frame.Scope!=b.Scope||i.Frame.EvidenceId!=i.EvidenceId||!i.Frame.Members.SequenceEqual(b.Members))throw Fail("InvalidOwnerFrame","Current evidence/scope/roster differs.");
        string presence=Frame(d,i.Frame,p);var f=i.Frame;
        if(b.Version<0||b.LastStageVersion<0||b.LastPresenceVersion<0||b.LastMoment.Tick<0||b.LastMoment.UnixSeconds is <0 or >int.MaxValue||b.EmblemArmedStageVersion is {} armedVersion&&(armedVersion<0||armedVersion>b.LastStageVersion)
            ||b.CounterStartedAt is {} counterStamp&&(counterStamp.Tick<0||counterStamp.Tick>b.LastMoment.Tick||counterStamp.UnixSeconds<0||counterStamp.UnixSeconds>b.LastMoment.UnixSeconds)
            ||b.Receipts is null||b.Receipts.Count!=b.Version||b.Receipts.Count>p.MaximumOperations||!Digest(b.LastPresenceIdentity)||b.Receipts.Any(r=>r.Key==Guid.Empty||r.Value is null||!Digest(r.Value.InputIdentity)||!Enum.IsDefined(r.Value.Kind)||r.Value.ExpectedVersion<0||r.Value.ExpectedVersion>=b.Version)||b.Receipts.Values.Select(r=>r.ExpectedVersion).Distinct().Count()!=b.Receipts.Count||b.LastPatternStarted!=b.Receipts.Values.Any(r=>r.Kind==OzmaDomainKind.LastPatternStarted)
            ||p.NativeLastPattern&&(b.LastPatternStarted?b.LastNativePatternKey is not (246 or 247 or 248):b.LastNativePatternKey is not null)
            ||!p.NativeLastPattern&&b.LastNativePatternKey is not null)throw Fail("InvalidSnapshot","Invalid domain history.");
        if(!d.Actions.Contains(i.Action))throw Fail("UnsupportedAction","Action is not this frozen ordinary source.");
        var kind=Kind(i.Action);
        string identity=Hash(w=>{w.Write(d.Identity);w.Write(p.Identity);Scope(w,i.Scope);w.Write(i.ExpectedVersion);w.Write(i.OperationId.ToByteArray());w.Write(i.EvidenceId.ToByteArray());w.Write(i.OwnerSeed);Action(w,i.Action);w.Write(f.StageVersion);w.Write(f.Moment.Tick);w.Write(f.Moment.UnixSeconds);w.Write(presence);w.Write(f.VmSymbols.Count);foreach(var v in f.VmSymbols.OrderBy(v=>v.Key)){w.Write(v.Key);w.Write(v.Value);}});
        if(b.Receipts.TryGetValue(i.OperationId,out var old)){if(old.ExpectedVersion!=i.ExpectedVersion||old.InputIdentity!=identity)throw Fail("OperationConflict","Same operation has another payload.");return new(b,[],[],true);}
        if(i.ExpectedVersion!=b.Version)throw Fail("VersionMismatch","Expected domain version differs.");if(b.Receipts.Count>=p.MaximumOperations)throw Fail("OperationLimit","No receipt eviction is allowed.");
        if(f.Moment.Tick<b.LastMoment.Tick||f.Moment.UnixSeconds<b.LastMoment.UnixSeconds||f.Moment.Tick==b.LastMoment.Tick&&f.Moment.UnixSeconds!=b.LastMoment.UnixSeconds)throw Fail("ClockRegression","Paired owner clock regressed/rebound.");
        if(f.StageVersion<b.LastStageVersion)throw Fail("StageVersionRegression","VM prefix regressed.");if(f.PresenceVersion<b.LastPresenceVersion||f.PresenceVersion==b.LastPresenceVersion&&presence!=b.LastPresenceIdentity)throw Fail("PresenceConflict","Actual run observation regressed/rebound.");
        var eligible=f.Runs.Where(r=>r.EligibleForBossPattern).OrderBy(r=>r.PartyId).ToImmutableArray();
        // A throne give-up resets its damage counters after the final party has left.
        if(eligible.IsEmpty&&kind!=OzmaDomainKind.PatternHpRecomputed)throw Fail("NoEligibleRun","No registered eligible real boss run.");
        try
        {
            ulong counter=b.DrawCounter;var targets=eligible;var changes=ImmutableArray.CreateBuilder<OzmaDomainSymbolChange>();int? calculated=null;int? nativeKey=b.LastNativePatternKey;bool last=b.LastPatternStarted;var start=b.CounterStartedAt;var armed=b.EmblemArmedStageVersion;
            if(kind==OzmaDomainKind.PatternHpRecomputed)
            {
                var subtract=(StageSubtractMax)i.Action;var counters=Enumerable.Range(subtract.FirstDamage.Key,subtract.LastDamage.Key-subtract.FirstDamage.Key+1).ToArray();
                foreach(int key in new[]{303,302}.Concat(counters))if(!f.VmSymbols.TryGetValue(key,out int v)||v<0)throw Fail("InvalidDamage","Explicit nonnegative source counters/max/pattern HP required.");
                int max=f.VmSymbols[303];long sum=0;foreach(int key in counters)sum=checked(sum+f.VmSymbols[key]);calculated=checked((int)Math.Max(0L,(long)max-sum));int before=f.VmSymbols[302];
                if(before!=calculated.Value)changes.Add(new(Symbol(d.Program,302,"OZMA PATTERN HP"),before,calculated.Value));
            }
            else if(kind==OzmaDomainKind.EmblemSelected)
            {
                if(!f.VmSymbols.TryGetValue(249,out int flag)||flag<0||flag>(p.NativePartyIndices?3:1))throw Fail("InvalidOwnerFrame","Explicit current VM249 required.");if(flag!=0||armed is {} previous&&f.StageVersion<=previous)throw Fail("AlreadyActive","Emblem is active or the VM prefix predates its committed start.");
                ulong n=counter;counter=checked(counter+1);string draw=Hash(w=>{w.Write(p.Identity);w.Write(d.Identity);Scope(w,b.Scope);w.Write(b.OwnerSeed);w.Write(n);w.Write(presence);});int pick=checked((int)(BinaryPrimitives.ReadUInt64LittleEndian(Convert.FromHexString(draw))%(ulong)eligible.Length));targets=[eligible[pick]];
                changes.Add(new(Symbol(d.Program,249,"OZMA PATTERN EMBLEM START"),0,p.NativePartyIndices?targets[0].NativePartyIndex!.Value:1));armed=f.StageVersion;
            }
            else if(kind==OzmaDomainKind.CounterStarted)start=f.Moment;
            else
            {
                if(last)throw Fail("LastAlreadyStarted","Last pattern is once per owner phase generation.");last=true;
                if(p.NativeLastPattern)
                {
                    if(f.VmSymbols.GetValueOrDefault(240)!=1||f.VmSymbols.GetValueOrDefault(302)<6000
                        ||new[]{246,247,248,249,255}.Any(key=>f.VmSymbols.GetValueOrDefault(key)!=0))throw Fail("PatternConflict","Native Last needs the actual source phase/HP threshold and no currently active pattern.");
                    ulong draw=counter;counter=checked(counter+1);
                    string choice=Hash(w=>{w.Write("SharedNativeLastPatternV1");w.Write(p.Identity);w.Write(d.Identity);Scope(w,b.Scope);w.Write(b.OwnerSeed);w.Write(draw);w.Write(presence);});
                    int pick=checked((int)(BinaryPrimitives.ReadUInt64LittleEndian(Convert.FromHexString(choice))%3));nativeKey=246+pick;
                    string name=pick switch {0=>"OZMA PATTERN BWHALL START",1=>"OZMA PATTERN 5CHAIN START",_=>"OZMA PATTERN ALONE START"};
                    changes.Add(new(Symbol(d.Program,nativeKey.Value,name),0,1));
                }
            }
            var after=b with {Version=checked(b.Version+1),DrawCounter=counter,LastStageVersion=f.StageVersion,LastPresenceVersion=f.PresenceVersion,LastPresenceIdentity=presence,LastMoment=f.Moment,LastPatternStarted=last,LastNativePatternKey=nativeKey,CounterStartedAt=start,EmblemArmedStageVersion=armed,Receipts=b.Receipts.Add(i.OperationId,new(b.Version,identity,kind))};
            var effect=new OzmaDomainEffect(b.Scope,d.Identity,p.Identity,f.StageVersion,f.PresenceVersion,i.EvidenceId,i.OperationId,i.Action.Source,identity,kind,targets,f.Moment,calculated){NativePatternKey=kind==OzmaDomainKind.LastPatternStarted?nativeKey:null};
            t.ThrowIfCancellationRequested();return new(after,changes.ToImmutable(),[effect],false);
        }
        catch(OverflowException){throw Fail("ArithmeticOverflow","Checked sum/version/PRNG arithmetic failed; no plan returned.");}
    }
}
