using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
namespace Serve100.Game;
internal static class SirocoSharedHpKernel
{
    static SirocoSharedHpException Fail(string code,string message)=>new(code,message);
    static bool Digest(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    static void Text(string? s)
    {if(string.IsNullOrEmpty(s)||s.Length>4096||s.Any(char.IsControl))throw Fail("InvalidDefinition","Bounded source text required.");}
    static string Hash(Action<BinaryWriter> body)
    {
        try{using var stream=new MemoryStream();using(var w=new BinaryWriter(stream,new UTF8Encoding(false,true),true))body(w);return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));}
        catch(EncoderFallbackException){throw Fail("InvalidDefinition","Strict Unicode source required.");}
    }
    static void Span(BinaryWriter w,StageSourceSpan s){w.Write(s.ResourcePath);w.Write(s.StartLine);w.Write(s.EndLine);w.Write(s.NormalizedLfUtf8Sha256);}
    static void Symbol(BinaryWriter w,StageSymbol s){w.Write(s.Key);w.Write(s.Name);}
    static void Scope(BinaryWriter w,StageExecutionScope s)
    {w.Write(s.Owner.ToByteArray());w.Write(s.Epoch);w.Write(s.RaidId.ToByteArray());w.Write(s.RaidType);w.Write(s.StageIndex);w.Write(s.PhaseGeneration);w.Write(s.SourceIdentity);}
    static void SourceSpan(StageSourceSpan? s,string path,StageSourceSpan? parent=null)
    {if(s is null||s.ResourcePath!=path||s.StartLine<=0||s.EndLine<s.StartLine||!Digest(s.NormalizedLfUtf8Sha256)||parent is not null&&(s.StartLine<parent.StartLine||s.EndLine>parent.EndLine))throw Fail("InvalidDefinition","Exact consumed rule/action witness required.");}
    static StageSymbol Canonical(StageProgram p,int key,string name)
        =>p.Symbols.TryGetValue(name,out var s)&&s.Key==key?s:throw Fail("InvalidDefinition","Canonical shared symbol differs.");
    static StageSymbol Target(StageAction a)=>a switch {StageSetSymbol x=>x.Target,StageSubtractSymbol x=>x.Target,_=>throw Fail("UnsupportedAction","Only frozen shared source SET/SUB writes are supported.")};
    static void Action(BinaryWriter w,StageAction a)
    {
        Symbol(w,Target(a));
        switch(a)
        {case StageSetSymbol {Operation:StageSetOperation.AssignConstant,Operand:StageConstantOperand c}:w.Write((byte)1);w.Write(c.Value);break;
            case StageSubtractSymbol sub:w.Write((byte)2);Symbol(w,sub.SourceSymbol);break;default:throw Fail("InvalidDefinition","Unsupported source arithmetic.");}
        Span(w,a.Source);
    }
    static void Rule(BinaryWriter w,StageRule rule)
    {
        Span(w,rule.Source);
        switch(rule.EventFilter)
        {case null:w.Write((byte)0);break;case StageSymbolChangedEvent e:w.Write((byte)1);Symbol(w,e.Symbol);Span(w,e.Source);break;
            case StageTimerEndedEvent e:w.Write((byte)2);w.Write((int)e.Key.Family);w.Write(e.Key.RawA);w.Write(e.Key.RawB);Span(w,e.Source);break;
            case StageDungeonEvent e:w.Write((byte)3);w.Write((int)e.Kind);w.Write(e.Dungeon.Value);Span(w,e.Source);break;
            default:throw Fail("InvalidDefinition","Unknown shared write trigger.");}
        w.Write(rule.AllPredicates.Length);
        foreach(var predicate in rule.AllPredicates)
        {if(predicate is not StageSymbolComparison c||!Enum.IsDefined(c.Comparison))throw Fail("InvalidDefinition","Unknown shared write predicate.");Symbol(w,c.Symbol);w.Write((int)c.Comparison);w.Write(c.Constant);Span(w,c.Source);}
    }
    internal static SirocoSharedHpDefinition Freeze(StageProgram p,SirocoBossFormSourceBindings f)
    {
        if(p is null||p.RaidType!=6||p.Common.PhaseMax!=2||p.Stages.IsDefault||p.Stages.Length!=2
            ||!p.Stages.Select(s=>s.WireIndex).Order().SequenceEqual(new byte[]{0,1})||p.Source.Archive is not {} archive||archive.Bytes<=0
            ||!Digest(archive.Sha256)||!Digest(p.Source.RuleEntrySha256)||!Digest(p.Source.RuleTextUtf8Sha256)||!Digest(p.Source.SymbolEntrySha256)||!Digest(p.Source.SymbolTextUtf8Sha256)
            ||p.Symbols is null||p.Symbols.Count>4096||p.Common.RaidMemberMax is <1 or >64||f is null||f.SourceIdentity!=StageRuntimeKernel.SourceIdentity(p)||f.ProcSource.Archive!=archive
            ||p.Special.SharedHp.IsDefault||p.Special.SharedHp.Length>64)throw Fail("InvalidDefinition","Complete same-archive ordinary two-phase source/forms required.");
        Text(p.Source.RulePath);Text(p.Source.SymbolPath);
        try
        {if(SirocoBossFormSourceBindings.Freeze(p,f.ProcSource,f.Slots,f.Forms).Identity!=f.Identity)throw Fail("InvalidDefinition","Current typed form binding changed.");}
        catch(SirocoBossFormException){throw Fail("InvalidDefinition","Current typed source no longer matches the frozen form witnesses.");}
        if(p.Symbols.Any(pair=>pair.Key!=pair.Value.Name)||p.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=p.Symbols.Count)throw Fail("InvalidDefinition","Unique canonical symbols required.");
        foreach(var symbol in p.Symbols.Values){Text(symbol.Name);if(symbol.Key<0)throw Fail("InvalidDefinition","Invalid symbol key.");}
        _=Canonical(p,226,"SIROCO HP");for(int n=0;n<3;n++)_=Canonical(p,227+n,$"TRUECOFFIN{n+1} DAMAGE");
        var stage=p.Stages.Single(s=>s.WireIndex==1);SourceSpan(stage.Source,p.Source.RulePath);
        if(stage.Rules.IsDefault||stage.Rules.Length>4096||stage.Dungeons.IsDefault||stage.Dungeons.Length>256)throw Fail("InvalidDefinition","Bounded declared stage required.");
        var declared=p.Special.SharedHp.Where(b=>b.IncludedInOrdinaryScope).OrderBy(b=>b.Dungeon.Value).ToImmutableArray();
        int first=p.Mode switch {LocalRaidMode.Normal=>100000269,LocalRaidMode.Guide=>100000411,LocalRaidMode.Hard=>100000367,_=>0};
        if(declared.Length!=3||!declared.Select(b=>b.Dungeon.Value).SequenceEqual(Enumerable.Range(first,3)))
            throw Fail("InvalidDefinition","The three declared source shared slots must match this mode.");
        var bindings=declared.Where(b=>f.Slots.Any(s=>s.Dungeon==b.Dungeon)).ToImmutableArray();
        int slotCount=p.Mode==LocalRaidMode.Guide?1:3;
        if(bindings.Length!=slotCount)throw Fail("InvalidDefinition","Every actual active source form needs one shared slot.");
        for(int n=0;n<slotCount;n++)
        {
            var b=bindings[n];var slot=f.Slots.SingleOrDefault(s=>s.Dungeon==b.Dungeon);
            if(!LocalRaidSirocoModeSource.IsFinal(p.Mode,(uint)b.Dungeon.Value)||b.DamageSymbol!=Canonical(p,227+n,$"TRUECOFFIN{n+1} DAMAGE")
                ||!stage.Dungeons.Any(d=>d.Id==b.Dungeon)||slot is null||slot.TypeSymbol.Key!=221+n)throw Fail("InvalidDefinition","Ordinary dungeon/damage/form slot differs.");
            SourceSpan(b.Source,p.Source.RulePath);
        }
        var writes=ImmutableArray.CreateBuilder<SirocoSharedHpSourceWrite>();int scanned=0;
        foreach(var phase in p.Stages)
        foreach(var rule in phase.Rules)
        {
            if(rule.OrderedActions.IsDefault||rule.OrderedActions.Length>8192)throw Fail("InvalidDefinition","Missing or oversized source actions.");
            for(int ordinal=0;ordinal<rule.OrderedActions.Length;ordinal++)
            {
                if(++scanned>16384)throw Fail("InvalidDefinition","Action work bound exceeded.");
                var a=rule.OrderedActions[ordinal];StageSymbol? target=a switch {StageSetSymbol x=>x.Target,StageSubtractSymbol x=>x.Target,StageAssignSymbol x=>x.Target,_=>null};
                if(target is not {Key:>=226 and <=229})continue;
                if(phase.WireIndex!=1||rule.AllPredicates.IsDefault)throw Fail("InvalidDefinition","Shared source writes belong only to ordinary phase1.");
                SourceSpan(rule.Source,p.Source.RulePath,stage.Source);SourceSpan(a.Source,p.Source.RulePath,rule.Source);
                if(a is StageSetSymbol set&&(set.Operation!=StageSetOperation.AssignConstant||set.Operand is not StageConstantOperand c
                    ||set.Target.Key==226&&(p.Mode==LocalRaidMode.Normal?c.Value is not (1 or 10000):c.Value is not (0 or 10000))||set.Target.Key!=226&&c.Value!=0)
                    ||a is StageSubtractSymbol sub&&(sub.Target.Key!=226||sub.SourceSymbol.Key is <227 or >229)
                    ||a is not (StageSetSymbol or StageSubtractSymbol))throw Fail("InvalidDefinition","Unknown shared source arithmetic.");
                if(!p.Symbols.TryGetValue(target.Value.Name,out var canonical)||canonical!=target.Value
                    ||a is StageSubtractSymbol s&&(!p.Symbols.TryGetValue(s.SourceSymbol.Name,out var operand)||operand!=s.SourceSymbol))throw Fail("InvalidDefinition","Noncanonical shared operand.");
                if(a is StageSetSymbol {Target.Key:226,Operand:StageConstantOperand {Value:0}}
                    &&(rule.EventFilter is not StageDungeonEvent {Kind:StageDungeonEventKind.Cleared} terminal
                        ||!bindings.Any(b=>b.Dungeon==terminal.Dungeon)))
                    throw Fail("InvalidDefinition","Terminal zero must belong to an actual active final dungeon clear rule.");
                writes.Add(new(rule.Ordinal,ordinal,a));
            }
        }
        var entries=writes.ToImmutable();
        int terminalCount=p.Mode==LocalRaidMode.Normal?1:slotCount;
        int terminalValue=p.Mode==LocalRaidMode.Normal?1:0;
        if(entries.Length!=2+2*slotCount+terminalCount||entries.Count(w=>w.Action is StageSetSymbol {Target.Key:226,Operand:StageConstantOperand {Value:10000}})!=2
            ||entries.Count(w=>w.Action is StageSetSymbol {Target.Key:226,Operand:StageConstantOperand c}&&c.Value==terminalValue)!=terminalCount
            ||Enumerable.Range(227,slotCount).Any(key=>entries.Count(w=>w.Action is StageSubtractSymbol s&&s.SourceSymbol.Key==key)!=1
                ||entries.Count(w=>w.Action is StageSetSymbol s&&s.Target.Key==key)!=1))throw Fail("InvalidDefinition","Exactly the audited six aggregate writes and three giveup resets required.");
        string identity=Hash(w=>
        {
            w.Write("ordinary-siroco-shared-progress-source/v1");w.Write(StageRuntimeKernel.SourceIdentity(p));w.Write(p.Source.RulePath);w.Write(p.Source.RuleEntrySha256);w.Write(p.Source.RuleTextUtf8Sha256);w.Write(p.Source.SymbolPath);w.Write(p.Source.SymbolEntrySha256);w.Write(p.Source.SymbolTextUtf8Sha256);w.Write(archive.Sha256);w.Write(archive.Bytes);w.Write(f.Identity);
            w.Write(p.Special.SharedHp.Length);foreach(var b in p.Special.SharedHp){w.Write(b.Dungeon.Value);Symbol(w,b.DamageSymbol);w.Write(b.IncludedInOrdinaryScope);SourceSpan(b.Source,p.Source.RulePath);Span(w,b.Source);}
            w.Write(entries.Length);foreach(var e in entries){w.Write(e.RuleOrdinal);w.Write(e.ActionOrdinal);Rule(w,stage.Rules.Single(r=>r.Ordinal==e.RuleOrdinal));Action(w,e.Action);}
        });return new(p,f,identity,entries,bindings);
    }
    static void Frame(SirocoSharedHpDefinition d,SirocoSharedHpFrame f)
    {
        var s=f.Scope;
        if(s is null||s.RaidType!=6||s.StageIndex!=1||s.Owner==Guid.Empty||s.RaidId==Guid.Empty||s.Epoch<=0||s.PhaseGeneration<=0||s.SourceIdentity!=d.SourceIdentity
            ||f.StageVersion<0||f.Moment.Tick<0||f.Moment.UnixSeconds is <0 or >int.MaxValue||f.Members.IsDefaultOrEmpty||f.Members.Length>d.Program.Common.RaidMemberMax
            ||f.Members.Any(uid=>uid is 0 or ushort.MaxValue)||f.Members.Distinct().Count()!=f.Members.Length||f.Symbols is null||f.Symbols.Count>4096
            ||f.Symbols.Keys.Any(key=>!d.Program.Symbols.Values.Any(s=>s.Key==key))||f.Symbols.Any(value=>value.Key is >=227 and <=229&&value.Value is <0 or >10000)||f.Dungeons is null
            ||!f.Dungeons.Keys.ToHashSet().SetEquals(d.Program.Stages.Single(s=>s.WireIndex==1).Dungeons.Select(x=>x.Id))||f.Dungeons.Values.Any(state=>!Enum.IsDefined(state)))throw Fail("InvalidFrame","Exact owner stage/roster/current VM and paired clock required.");
    }
    static ImmutableDictionary<int,int> Values(SirocoSharedHpFrame f)=>f.Symbols.Where(p=>p.Key is >=226 and <=229).ToImmutableDictionary();
    internal static SirocoSharedHpSnapshot Create(SirocoSharedHpDefinition d,SirocoSharedHpFrame f,SirocoSharedHpPolicy p,string registryIdentity,CancellationToken t)
    {t.ThrowIfCancellationRequested();Frame(d,f);if(!Digest(registryIdentity))throw Fail("RegistryMismatch","Exact prepared composite registry required.");return new(f.Scope,d.Identity,p.Identity,0,f.Members,Values(f),d.Bindings.ToImmutableDictionary(b=>b.DamageSymbol.Key,_=>new SirocoSharedHpStream(0)),f.StageVersion,f.Moment,ImmutableDictionary<Guid,SirocoSharedHpReceipt>.Empty){BindingIdentity=registryIdentity};}
    static void Snapshot(SirocoSharedHpDefinition d,SirocoSharedHpSnapshot b,SirocoSharedHpPolicy p)
    {
        if(b.DefinitionIdentity!=d.Identity)throw Fail("DefinitionMismatch","Frozen definition changed.");if(b.PolicyIdentity!=p.Identity)throw Fail("PolicyMismatch","Explicit local policy changed.");
        if(!Digest(b.BindingIdentity)||b.Version<0||b.Receipts is null||b.Receipts.Count!=b.Version||b.Receipts.Count>p.MaximumOperations||b.Receipts.Any(x=>x.Key==Guid.Empty||!Digest(x.Value.InputIdentity)||x.Value.ExpectedVersion<0||x.Value.ExpectedVersion>=b.Version)
            ||b.Receipts.Values.Select(x=>x.ExpectedVersion).Distinct().Count()!=b.Receipts.Count||b.Values is null||b.Values.Keys.Any(k=>k is <226 or >229)
            ||b.Values.Any(x=>x.Key!=226&&x.Value is <0 or >10000)||b.Streams is null||!b.Streams.Keys.ToHashSet().SetEquals(d.Bindings.Select(x=>x.DamageSymbol.Key))
            ||b.Streams.Any(x=>x.Value is null||x.Value.ResetGeneration<0||x.Value.LastSequence<0||x.Value.LastOffset is <0 or >10000
                ||x.Value.Run is null&&(x.Value.LastSequence!=0||x.Value.LastOffset!=0)
                ||x.Value.Run is not null&&(!b.Values.TryGetValue(x.Key,out int v)||v!=x.Value.LastOffset
                    ||p.NativeController&&!ValidController(d,x.Value.Run)||!p.NativeController&&x.Value.Run.NativeController is not null))
            ||b.LastStageVersion<0||b.LastMoment.Tick<0||b.LastMoment.UnixSeconds is <0 or >int.MaxValue)throw Fail("InvalidSnapshot","Bounded complete progress/history/stream snapshot required.");
    }
    static void WriteFrame(BinaryWriter w,SirocoSharedHpFrame f)
    {Scope(w,f.Scope);w.Write(f.StageVersion);w.Write(f.Moment.Tick);w.Write(f.Moment.UnixSeconds);w.Write(f.Members.Length);foreach(ushort uid in f.Members)w.Write(uid);w.Write(f.Symbols.Count);foreach(var v in f.Symbols.OrderBy(x=>x.Key)){w.Write(v.Key);w.Write(v.Value);}w.Write(f.Dungeons.Count);foreach(var v in f.Dungeons.OrderBy(x=>x.Key.Value)){w.Write(v.Key.Value);w.Write((int)v.Value);}}
    static void WriteRun(BinaryWriter w,SirocoSharedHpRun r)
    {
        w.Write(r.PartyId.ToByteArray());w.Write(r.RunId.ToByteArray());w.Write(r.RunVersion);w.Write(r.Reporter);w.Write(r.Members.Length);foreach(ushort uid in r.Members)w.Write(uid);w.Write(r.Dungeon.Value);w.Write(r.ActorKey);w.Write(r.MonsterIndex);w.Write(r.FormType);w.Write(r.FormBindingsIdentity);w.Write(r.Active);
        // A null witness writes no extra bytes: legacy input identities remain byte-for-byte unchanged.
        if(r.NativeController is {} controller)
        {
            w.Write("SharedNativePreparedControllerMode0V1");w.Write(controller.ActorKey);w.Write(controller.ControllerCode);w.Write(controller.DungeonSourceHash);w.Write(controller.LayoutHash);
            SirocoBossFormIdentity.Evidence(w,controller.ProcSource);w.Write(controller.ExpectedForm.TypeValue);w.Write(controller.ExpectedForm.MonsterIndex);
            foreach(int raw in controller.ExpectedForm.PhaseShiftRaw)w.Write(raw);SirocoBossFormIdentity.Evidence(w,controller.ExpectedForm.MonsterSource);
        }
    }
    static bool SameForm(SirocoBossFormSourceBinding a,SirocoBossFormSourceBinding b)=>a.TypeValue==b.TypeValue&&a.MonsterIndex==b.MonsterIndex
        &&!a.PhaseShiftRaw.IsDefault&&!b.PhaseShiftRaw.IsDefault&&a.PhaseShiftRaw.SequenceEqual(b.PhaseShiftRaw)&&a.MonsterSource==b.MonsterSource;
    static bool ValidController(SirocoSharedHpDefinition d,SirocoSharedHpRun run)
    {
        var controller=run.NativeController;var expected=d.Forms.Forms.SingleOrDefault(form=>form.TypeValue==run.FormType);
        return controller is not null&&expected is not null&&controller.ExpectedForm is not null&&controller.ProcSource==d.Forms.ProcSource
            &&controller.ActorKey is >=402 and <ushort.MaxValue&&controller.ControllerCode==LocalRaidSirocoModeSource.Controller(d.Program.Mode)&&Digest(controller.DungeonSourceHash)&&Digest(controller.LayoutHash)
            &&SameForm(controller.ExpectedForm,expected)&&run.ActorKey==0&&run.MonsterIndex==0&&run.FormBindingsIdentity==d.Forms.Identity
            &&run.Active&&run.RunVersion>0&&run.RunId!=Guid.Empty&&run.PartyId!=Guid.Empty&&run.RunId!=run.PartyId
            &&!run.Members.IsDefaultOrEmpty&&run.Members.Length<=4&&run.Members.Distinct().Count()==run.Members.Length&&run.Members.Contains(run.Reporter);
    }
    static bool SameController(SirocoSharedHpNativeController a,SirocoSharedHpNativeController b)=>a.ActorKey==b.ActorKey&&a.ControllerCode==b.ControllerCode
        &&a.DungeonSourceHash==b.DungeonSourceHash&&a.LayoutHash==b.LayoutHash&&a.ProcSource==b.ProcSource;
    static void Report(SirocoSharedHpDefinition d,SirocoSharedHpFrame f,SirocoSharedHpReport r,SirocoSharedHpPolicy policy)
    {
        if(r.Mode!=0||r.Key is <227 or >229||r.CurrentOffset>10000||r.OwnerSequence<=0||r.ResetGeneration<0)throw Fail("InvalidReport","Only explicit bounded local mode0 current-offset reports are supported.");
        var binding=d.Bindings.Single(b=>b.DamageSymbol.Key==(int)r.Key);var run=r.Run;
        if(run is null||!d.Bindings.Any(b=>b.Dungeon==run.Dungeon))throw Fail("InvalidRun","An actual ordinary shared dungeon run is required.");
        if(run.Dungeon!=binding.Dungeon)throw Fail("InvalidReport","Report key must equal the actual current dungeon binding.");
        var slot=d.Forms.Slots.Single(s=>s.Dungeon==run.Dungeon);
        if(!run.Active||run.RunId==Guid.Empty||run.PartyId==Guid.Empty||run.RunId==f.Scope.RaidId||run.RunId==run.PartyId||run.PartyId==f.Scope.RaidId||run.RunVersion<0
            ||run.Members.IsDefaultOrEmpty||run.Members.Length>4||run.Members.Distinct().Count()!=run.Members.Length
            ||(policy.NativeController?!run.Members.Contains(run.Reporter):run.Reporter!=run.Members[0])||run.Members.Any(uid=>!f.Members.Contains(uid))||run.FormBindingsIdentity!=d.Forms.Identity
            ||!f.Symbols.TryGetValue(slot.TypeSymbol.Key,out int type)||run.FormType!=type
            ||f.Dungeons[run.Dungeon]!=StageDungeonState.Open)throw Fail("InvalidRun","A real current open source run/party/reporter/actor/form witness is required.");
        if(policy.NativeController)
        {
            if(!ValidController(d,run))
                throw Fail("InvalidRun","Native controller policy requires separate actual controller and expected source-form evidence; no form actor is asserted.");
        }
        else if(run.NativeController is not null||run.ActorKey is <402 or ushort.MaxValue||!d.Forms.Forms.Any(form=>form.TypeValue==run.FormType&&form.MonsterIndex==run.MonsterIndex))
            throw Fail("InvalidRun","Legacy form-actor policy requires its original exact actor witness.");
    }
    static bool SameRun(SirocoSharedHpRun a,SirocoSharedHpRun b,SirocoSharedHpPolicy policy)=>a.PartyId==b.PartyId&&a.RunId==b.RunId&&a.Dungeon==b.Dungeon
        &&a.FormBindingsIdentity==b.FormBindingsIdentity&&(policy.NativeController
            ?a.RunVersion==b.RunVersion&&a.NativeController is {} first&&b.NativeController is {} second&&SameController(first,second)
            :a.FormType==b.FormType&&a.Reporter==b.Reporter&&a.Members.SequenceEqual(b.Members)&&a.ActorKey==b.ActorKey&&a.MonsterIndex==b.MonsterIndex);
    internal static SirocoSharedHpPlan Plan(SirocoSharedHpDefinition d,SirocoSharedHpSnapshot b,SirocoSharedHpInput i,SirocoSharedHpPolicy p,CancellationToken t)
    {
        t.ThrowIfCancellationRequested();Snapshot(d,b,p);
        if(i.Scope!=b.Scope||i.Frame.Scope!=b.Scope)throw Fail("ScopeMismatch","Exact immutable phase owner required.");
        if(i.ExpectedVersion<0||i.OperationId==Guid.Empty||i.EvidenceId==Guid.Empty||!Digest(i.RegistryIdentity)||!i.Frame.Members.SequenceEqual(b.Members)
            ||(i.Action is null)==(i.Report is null)||i.Action is null&&i.Delta is not null)throw Fail("InvalidInput","One explicit source write or owner-qualified report and evidence required.");
        if(i.RegistryIdentity!=b.BindingIdentity)throw Fail("RegistryMismatch","The current composite domain registry changed.");
        Frame(d,i.Frame);
        if(i.Action is {} declared&&!d.CanPlan(declared))throw Fail("UnsupportedAction","Action is absent from the exact frozen shared source.");
        if(i.Report is {} report)Report(d,i.Frame,report,p);
        string identity=Hash(w=>
        {w.Write(d.Identity);w.Write(p.Identity);Scope(w,i.Scope);w.Write(i.ExpectedVersion);w.Write(i.OperationId.ToByteArray());w.Write(i.EvidenceId.ToByteArray());w.Write(i.RegistryIdentity);WriteFrame(w,i.Frame);
            if(i.Action is {} a){w.Write((byte)1);Action(w,a);w.Write(i.Delta is not null);if(i.Delta is {} v){Symbol(w,v.Symbol);w.Write(v.Before);w.Write(v.After);}}
            else{var r=i.Report!;w.Write((byte)2);w.Write(r.Mode);w.Write(r.Key);w.Write(r.CurrentOffset);w.Write(r.OwnerSequence);w.Write(r.ResetGeneration);WriteRun(w,r.Run);}});
        if(b.Receipts.TryGetValue(i.OperationId,out var old))
        {if(old.ExpectedVersion!=i.ExpectedVersion||old.InputIdentity!=identity)throw Fail("OperationConflict","Operation payload changed.");return new(b,[],null,true);}
        if(i.ExpectedVersion!=b.Version)throw Fail("VersionMismatch","Domain snapshot changed.");if(b.Receipts.Count>=p.MaximumOperations)throw Fail("OperationLimit","No receipt history is evicted.");
        var f=i.Frame;
        if(f.Moment.Tick<b.LastMoment.Tick||f.Moment.UnixSeconds<b.LastMoment.UnixSeconds||f.Moment.Tick==b.LastMoment.Tick&&f.Moment.UnixSeconds!=b.LastMoment.UnixSeconds)throw Fail("ClockRegression","Paired owner clock regressed/rebound.");
        if(f.StageVersion<b.LastStageVersion)throw Fail("StageRegression","Actual current VM prefix regressed.");
        var values=Values(f);if(values.Count!=b.Values.Count||values.Any(x=>!b.Values.TryGetValue(x.Key,out int value)||value!=x.Value))throw Fail("VmMismatch","Current four-symbol presence/value prefix differs from typed progress.");
        try
        {
            var streams=b.Streams;StageSymbolDelta delta;StageOwnerSymbolValue? fact=null;SirocoSharedHpRun? run=null;long generation=0;var kind=SirocoSharedHpChangeKind.ScriptWrite;
            if(i.Action is {} a)
            {
                var target=Target(a);int before=values.GetValueOrDefault(target.Key);
                int expected=a switch {StageSetSymbol {Operand:StageConstantOperand c}=>c.Value,StageSubtractSymbol sub=>checked(before-f.Symbols.GetValueOrDefault(sub.SourceSymbol.Key)),_=>throw Fail("UnsupportedAction","Unknown arithmetic.")};
                if(i.Delta is not {} actual||actual.Symbol!=target||actual.Before!=before||actual.After!=expected)throw Fail("InvalidDelta","Exact checked active Kernel source delta required.");
                delta=actual;values=values.SetItem(target.Key,expected);
                if(target.Key!=226){generation=checked(streams[target.Key].ResetGeneration+1);streams=streams.SetItem(target.Key,new(generation));}
            }
            else
            {
                var r=i.Report!;int key=checked((int)r.Key);var stream=streams[key];run=r.Run;generation=stream.ResetGeneration;
                if(!values.TryGetValue(226,out int aggregate)||aggregate is <1 or >10000)throw Fail("AggregateUninitialized","An explicit initialized source aggregate is required before reports.");
                if(r.ResetGeneration!=generation)throw Fail("ResetGeneration","Report predates the exact source reset.");
                int before=values.GetValueOrDefault(key);
                if(stream.Run is {} oldRun)
                {if(!SameRun(oldRun,run,p)||run.RunVersion<oldRun.RunVersion)throw Fail("RunStreamChanged","Only the current source-reset run/actor stream may report.");if(r.OwnerSequence<=stream.LastSequence)throw Fail("ReportSequence","Owner observation sequence must advance.");}
                else if(before!=0)throw Fail("RunStreamChanged","A new run stream requires an explicit zero/missing baseline, not an implicit counter reset.");
                int after=checked((int)r.CurrentOffset);var symbol=d.Bindings.Single(b=>b.DamageSymbol.Key==key).DamageSymbol;
                delta=new(symbol,before,after);if(before!=after||!values.ContainsKey(key))fact=new(symbol,after);
                values=values.SetItem(key,after);streams=streams.SetItem(key,new(generation,run,r.OwnerSequence,after));kind=SirocoSharedHpChangeKind.DelegatedOffsetReport;
            }
            long version=checked(b.Version+1);var afterSnapshot=b with {Version=version,Values=values,Streams=streams,LastStageVersion=f.StageVersion,LastMoment=f.Moment,Receipts=b.Receipts.Add(i.OperationId,new(b.Version,identity))};
            var effect=new SirocoSharedHpEffect(b.Scope,f.StageVersion,b.Version,version,i.OperationId,i.EvidenceId,i.RegistryIdentity,d.Identity,p.Identity,identity,kind,i.Action,delta,run,generation);
            t.ThrowIfCancellationRequested();return new(afterSnapshot,[effect],fact,false);
        }
        catch(OverflowException){throw Fail("ArithmeticOverflow","Checked source/reset/version arithmetic failed; no plan returned.");}
    }
}
