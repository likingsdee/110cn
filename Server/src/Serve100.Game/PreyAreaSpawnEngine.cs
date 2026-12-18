using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

internal static class PreyAreaSpawnEngine
{
    private const string LocalPolicy="LocalUniqueP1WeightedOrderDeferredTowersAndFixedP2V1;OwnerQualifiedRunLoopAndOrderedResetV2";
    private static PreyAreaSpawnException Fail(string code,string message)=>new(code,message);
    private static bool Digest(string? text)=>text is {Length:64}&&text.All(Uri.IsHexDigit);
    private static string Hash(Action<BinaryWriter> append)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),true))append(writer);
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));
    }
    private static void WriteScope(BinaryWriter w,StageExecutionScope s)
    {w.Write(s.Owner.ToByteArray());w.Write(s.Epoch);w.Write(s.RaidId.ToByteArray());w.Write(s.RaidType);w.Write(s.StageIndex);w.Write(s.PhaseGeneration);w.Write(s.SourceIdentity);}
    private static void WriteSpan(BinaryWriter w,StageSourceSpan span)
    {w.Write(span.ResourcePath);w.Write(span.StartLine);w.Write(span.EndLine);w.Write(span.NormalizedLfUtf8Sha256);}
    private static bool ValidActionSpan(StageProgram p,StageDefinition stage,StageAction action)
    {
        var span=action.Source;
        return span is not null&&span.ResourcePath==p.Source.RulePath&&span.StartLine>0&&span.EndLine>=span.StartLine
            &&span.StartLine>=stage.Source.StartLine&&span.EndLine<=stage.Source.EndLine
            &&span.NormalizedLfUtf8Sha256 is {Length:64} hash&&hash.All(Uri.IsHexDigit);
    }
    private static void WriteAction(BinaryWriter w,StageAction action)
    {
        switch(action){case StagePreyReserveSpawn a:w.Write((byte)1);w.Write(a.RawA);w.Write(a.RawB);break;case StagePreySpawn a:w.Write((byte)2);w.Write(a.RawValue);break;case StageSetSymbol a when ResetAction(a):w.Write((byte)3);w.Write(a.Target.Key);w.Write(a.Target.Name);break;default:throw Fail("UnsupportedAction","Only declared reserve/spawn actions are supported.");}
        WriteSpan(w,action.Source);
    }
    private static StageSymbol Symbol(StageProgram p,int key,string name)
    {
        if(!p.Symbols.TryGetValue(name,out var symbol)||symbol.Key!=key||symbol.Name!=name)throw Fail("InvalidDefinition","Canonical area/tower source symbol is absent.");
        return symbol;
    }
    private static bool FixedP2Action(PreyAreaSpawnDefinition d,StageAction action)
        =>action is StageSetSymbol {Operation:StageSetOperation.AssignConstant,Operand:StageConstantOperand c} set
            &&d.Phase2Areas.TryGetValue(set.Target.Key,out int value)&&c.Value==value
            &&d.Program.Stages.Single(s=>s.WireIndex==1).Rules.SelectMany(r=>r.OrderedActions).Contains(action);
    private static bool ResetAction(StageAction action)=>action is StageSetSymbol {Target.Key:>=220 and <=223,Operation:StageSetOperation.AssignConstant,Operand:StageConstantOperand {Value:0}};
    internal static bool CanPlan(PreyAreaSpawnDefinition d,StageAction action)
        =>(action is StagePreyReserveSpawn or StagePreySpawn||ResetAction(action)||FixedP2Action(d,action))
            &&d.Program.Stages.SelectMany(s=>s.Rules).SelectMany(r=>r.OrderedActions).Contains(action);
    internal static PreyAreaSpawnDefinition Freeze(StageProgram p,PreyDungeonTypeBindings types)
    {
        var current=PreyDungeonTypeBindings.Freeze(p);
        if(current.Identity!=types.Identity||current.SourceIdentity!=types.SourceIdentity)
            throw Fail("TypeBindingsMismatch","Current typed IR is not the supplied frozen type binding.");
        if(p.Common.RaidMemberMax is <1 or >64||p.Symbols.Any(p=>p.Key!=p.Value.Name||p.Value.Key<0)
            ||p.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=p.Symbols.Count)
            throw Fail("InvalidDefinition","Bounded actual roster and canonical symbols are required.");
        for(int area=1;area<=20;area++){_=Symbol(p,300+area,$"AREA_{area}");_=Symbol(p,400+area,$"AREA_{area}_DGN_TYPE");}
        foreach(var (key,name) in new (int,string)[]{(220,"4993 MAGIC TOWER SPAWN POSITION"),(221,"4993 MAGIC TOWER SPAWN TIME"),(222,"4994 MAGIC TOWER SPAWN POSITION"),(223,"4994 MAGIC TOWER SPAWN TIME")})_=Symbol(p,key,name);
        var all=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<PreyAreaDungeon>>();
        foreach(var stage in p.Stages)
        {
            if(stage.Dungeons.IsDefaultOrEmpty||stage.Dungeons.Length>64||stage.Dungeons.Select(d=>d.Id).Distinct().Count()!=stage.Dungeons.Length)
                throw Fail("InvalidDefinition","Stage dungeon source is empty, duplicated or oversized.");
            var rows=ImmutableArray.CreateBuilder<PreyAreaDungeon>();var hpKeys=new HashSet<int>();
            foreach(var d in stage.Dungeons)
            {
                var binding=types.Entries.Single(e=>e.StageIndex==stage.WireIndex&&e.Dungeon==d.Id);
                PreyAreaRole role=d.TypeRaw switch {"slenikon defence"=>PreyAreaRole.Defence,"garden"=>PreyAreaRole.Garden,"magic tower"=>PreyAreaRole.MagicTower,
                    "sanctuary"=>PreyAreaRole.Sanctuary,"big garden"=>PreyAreaRole.BigGarden,"boss"=>PreyAreaRole.Boss,null=>PreyAreaRole.Undeclared,"normal"=>PreyAreaRole.Normal,
                    _=>throw Fail("InvalidDefinition","Unknown declared type has no local area policy.")};
                if(d.Id.Value<=0||d.HpBinding is not {} bindingHp||bindingHp.InitialValueRaw<=0||d.PartyMax is <1 or >64||!Enum.IsDefined(d.InitialState)
                    ||d.RateRaw is <=0||role==PreyAreaRole.Defence&&d.RateRaw is null
                    ||stage.WireIndex==0&&role is not (PreyAreaRole.Defence or PreyAreaRole.Garden or PreyAreaRole.MagicTower or PreyAreaRole.Sanctuary)
                    ||role==PreyAreaRole.MagicTower&&d.Id.Value!=LocalRaidModeRules.PreyTower(p.Mode,0)&&d.Id.Value!=LocalRaidModeRules.PreyTower(p.Mode,1)
                    ||bindingHp.Symbol.Key is >=301 and <=320 or >=401 and <=420 or >=220 and <=223 or >=201 and <=208
                    ||!hpKeys.Add(bindingHp.Symbol.Key)
                    ||!p.Symbols.TryGetValue(bindingHp.Symbol.Name,out var hp)||hp!=bindingHp.Symbol)
                    throw Fail("InvalidDefinition","Dungeon source is unsupported by the explicit local placement policy.");
                rows.Add(new(d.Id,d.TypeRaw,role,binding.NativeTypeRaw,d.RateRaw,bindingHp.Symbol,bindingHp.InitialValueRaw,d.InitialState,d.PartyMax){SingleType=d.SingleType});
            }
            all.Add(stage.WireIndex,rows.ToImmutable());
            foreach(var action in stage.Rules.SelectMany(r=>r.OrderedActions).Where(a=>a is StagePreyReserveSpawn or StagePreySpawn or StageSetSymbol {Target.Key:>=220 and <=223}))
            {
                if(action is StageSetSymbol reset)
                {
                    int key=reset.Target.Key,id=key<=221?4993:4994;
                    string name=$"{id} MAGIC TOWER SPAWN "+(key%2==0?"POSITION":"TIME");
                    if(stage.WireIndex!=0||!ResetAction(reset)||reset.Target!=Symbol(p,key,name)||!ValidActionSpan(p,stage,reset))
                        throw Fail("InvalidDefinition","Tower controls require exact declared SET0 source actions.");
                }
                else
                {
                    int id=action is StagePreyReserveSpawn reserve?reserve.RawA:((StagePreySpawn)action).RawValue;
                    if(!ValidActionSpan(p,stage,action)||stage.WireIndex!=0||!rows.Any(d=>d.Id.Value==id&&d.Role==PreyAreaRole.MagicTower)
                        ||action is StagePreyReserveSpawn {RawB:<=0})throw Fail("InvalidDefinition","Reserve/spawn must reference a declared ordinary tower and positive raw delay.");
                }
            }
        }
        var fixedAreas=ImmutableDictionary.CreateBuilder<int,int>();
        var second=p.Stages.Single(s=>s.WireIndex==1);
        var fixedActions=second.Rules.SelectMany(r=>r.OrderedActions).OfType<StageSetSymbol>().Where(a=>a.Target.Key is >=317 and <=320).ToImmutableArray();
        foreach(var action in fixedActions)
        {
            if(!ValidActionSpan(p,second,action)||action.Operation!=StageSetOperation.AssignConstant||action.Operand is not StageConstantOperand {Value:>0} value
                ||!all[1].Any(d=>d.Id.Value==value.Value)||!fixedAreas.TryAdd(action.Target.Key,value.Value)
                ||action.Target!=Symbol(p,action.Target.Key,$"AREA_{action.Target.Key-300}"))
                throw Fail("InvalidDefinition","Phase2 fixed areas require one exact source constant per declared cell.");
        }
        if(fixedAreas.Count!=4||all[1].Length!=4||!fixedAreas.Values.ToHashSet().SetEquals(all[1].Select(d=>d.Id.Value)))
            throw Fail("InvalidDefinition","All four actual phase2 dungeon identities must be declared by the source area writes.");
        string identity=Hash(w=>
        {
            w.Write("prey-area-definition/v2");w.Write(types.Identity);
            foreach(var pair in all.OrderBy(p=>p.Key)){w.Write(pair.Key);w.Write(pair.Value.Length);foreach(var d in pair.Value){w.Write(d.Id.Value);w.Write(d.DeclaredTypeRaw is not null);w.Write(d.DeclaredTypeRaw??"");w.Write((int)d.Role);w.Write(d.NativeTypeRaw);w.Write(d.RateRaw.HasValue);w.Write(d.RateRaw??0);w.Write(d.HpSymbol.Key);w.Write(d.HpSymbol.Name);w.Write(d.InitialHp);w.Write((int)d.InitialState);w.Write(d.PartyMax);if(p.Mode==LocalRaidMode.Guide)w.Write(d.SingleType??-1);}}
            foreach(var pair in fixedAreas.OrderBy(p=>p.Key)){w.Write(pair.Key);w.Write(pair.Value);}
            foreach(var action in fixedActions.OrderBy(a=>a.Target.Key)){w.Write(action.Target.Key);WriteSpan(w,action.Source);}
            foreach(var s in p.Stages)foreach(var action in s.Rules.SelectMany(r=>r.OrderedActions).Where(a=>a is StagePreyReserveSpawn or StagePreySpawn||ResetAction(a))){w.Write(s.WireIndex);WriteAction(w,action);}
        });
        return new(p,identity,all.ToImmutable(),fixedAreas.ToImmutable());
    }
    internal static PreyAreaSpawnPolicy Policy(long frequency,int empty,int max)
    {
        if(frequency is <=0 or >1_000_000_000||empty<0||max is <1 or >65536)throw Fail("InvalidPolicy","Explicit clock frequency, empty projection and finite operation bound are required.");
        return new(frequency,empty,max,Hash(w=>{w.Write(LocalPolicy);w.Write(frequency);w.Write(empty);w.Write(max);}));
    }
    private static void Scope(PreyAreaSpawnDefinition d,StageExecutionScope scope)
    {
        if(scope.SourceIdentity!=d.SourceIdentity)throw Fail("SourceMismatch","Prepared stage source differs.");
        if(scope.RaidType!=3||scope.StageIndex>1||scope.Owner==Guid.Empty||scope.RaidId==Guid.Empty||scope.Epoch<=0||scope.PhaseGeneration<=0)
            throw Fail("ScopeMismatch","Actual owner/raid/ordinary phase scope is required.");
    }
    private static void Moment(PreyAreaSpawnMoment now)
    {if(now.Tick<0||now.UnixSeconds is <0 or >int.MaxValue)throw Fail("InvalidClock","Owner paired clock is outside supported tick/seconds bounds.");}
    private static void Members(PreyAreaSpawnDefinition d,ImmutableArray<ushort> members)
    {if(members.IsDefaultOrEmpty||members.Length>d.Program.Common.RaidMemberMax||members.Any(m=>m is 0 or ushort.MaxValue)||members.Distinct().Count()!=members.Length)throw Fail("InvalidRoster","Supply the actual unique real roster.");}
    private static void Context(PreyAreaSpawnDefinition d,StageExecutionScope scope,StageDomainPlanningContext c,PreyAreaSpawnMoment now,bool projection=false)
    {
        if(c.Scope!=scope||c.InputVersion<0||c.ClockTick!=now.Tick||!projection&&c.SymbolDelta is not null||c.Symbols.Count>4096||c.PlannedDomainRequests.Count>16384
            ||c.Symbols.Keys.Any(k=>!d.Program.Symbols.Values.Any(s=>s.Key==k)))throw Fail("InvalidContext","Current scoped bounded VM prefix is required.");
        if(!c.Dungeons.Keys.ToHashSet().SetEquals(d.Dungeons[scope.StageIndex].Select(d=>d.Id))||c.Dungeons.Values.Any(s=>!Enum.IsDefined(s))
            ||d.Dungeons[scope.StageIndex].Any(d=>c.Symbols.GetValueOrDefault(d.HpSymbol.Key)<0))throw Fail("InvalidContext","Actual stage HP/state prefix is incomplete or invalid.");
    }
    private static bool SameRun(PreyAreaRunBinding? a,PreyAreaRunBinding? b)
        =>a is not null&&b is not null&&a.Area==b.Area&&a.Dungeon==b.Dungeon&&a.PartyId==b.PartyId&&a.RunId==b.RunId
            &&!a.Members.IsDefault&&!b.Members.IsDefault&&a.Members.SequenceEqual(b.Members);
    private static void WriteRun(BinaryWriter w,PreyAreaRunBinding run)
    {w.Write(run.Area);w.Write(run.Dungeon.Value);w.Write(run.PartyId.ToByteArray());w.Write(run.RunId.ToByteArray());w.Write(run.Members.Length);foreach(ushort uid in run.Members)w.Write(uid);}
    private static void WritePresence(BinaryWriter w,PreyAreaPresence p)
    {
        WriteScope(w,p.Scope);w.Write(p.Version);w.Write(p.Runs.Length);foreach(var run in p.Runs.OrderBy(r=>r.RunId))WriteRun(w,run);
        w.Write(p.PlacementHolds.Length);foreach(var hold in p.PlacementHolds.OrderBy(h=>h.Run.RunId)){WriteRun(w,hold.Run);w.Write(hold.EvidenceId.ToByteArray());}
    }
    private static string Presence(PreyAreaSpawnDefinition d,StageExecutionScope scope,ImmutableArray<ushort> members,
        PreyAreaPresence presence,ImmutableDictionary<int,PreyAreaSlot>? areas)
    {
        if(presence is null||presence.Scope!=scope||presence.Version<0||presence.Runs.IsDefault||presence.Runs.Length>64
            ||presence.PlacementHolds.IsDefault||presence.PlacementHolds.Length>64)throw Fail("InvalidPresence","Actual active presence and explicit protected placements are required.");
        var parties=new HashSet<Guid>();var runs=new HashSet<Guid>();var people=new HashSet<ushort>();
        void Binding(PreyAreaRunBinding run)
        {
            if(run is null||run.PartyId==Guid.Empty||run.RunId==Guid.Empty||!parties.Add(run.PartyId)||!runs.Add(run.RunId)
                ||run.Members.IsDefaultOrEmpty||run.Members.Length>64||run.Members.Any(uid=>!members.Contains(uid)||!people.Add(uid))
                ||areas is not null&&(!areas.TryGetValue(run.Area,out var area)||area.Dungeon==0||area.Dungeon!=run.Dungeon.Value))
                throw Fail("InvalidPresence","Actual run/hold must match its unique real party, members, area and dungeon.");
        }
        foreach(var run in presence.Runs)Binding(run);
        foreach(var hold in presence.PlacementHolds){if(hold is null||hold.EvidenceId==Guid.Empty)throw Fail("InvalidPresence","Protected terminal placement requires owner evidence.");Binding(hold.Run);}
        foreach(var group in presence.Runs.GroupBy(r=>r.Dungeon))
        {
            var source=d.Dungeons[scope.StageIndex].SingleOrDefault(d=>d.Id==group.Key);
            if(source is null||group.Count()>source.PartyMax)throw Fail("InvalidPresence","Active battle party count exceeds source capacity.");
        }
        return Hash(w=>WritePresence(w,presence));
    }
    internal static string PresenceIdentity(PreyAreaPresence presence)=>Hash(w=>WritePresence(w,presence));
    internal static void ValidatePresenceBinding(PreyAreaSpawnDefinition d,PreyAreaSpawnSnapshot b,PreyAreaSpawnPolicy policy,PreyAreaPresence presence)
    {
        Snapshot(d,b,policy);
        if(presence.Version!=b.LastPresenceVersion||Presence(d,b.Scope,b.Members,presence,b.Areas)!=b.LastPresenceIdentity)
            throw Fail("PresenceConflict","Current explicit witness differs from the observed area snapshot.");
    }
    private static Dictionary<int,int> Projection(PreyAreaSpawnSnapshot b)
    {
        var result=new Dictionary<int,int>();foreach(var pair in b.Areas){result.Add(pair.Key,pair.Value.Dungeon);result.Add(pair.Key+100,pair.Value.TypeRaw);}
        foreach(var (id,key) in new[]{(LocalRaidModeRules.PreyTower(b.Mode,0),220),(LocalRaidModeRules.PreyTower(b.Mode,1),222)}){result.Add(key,b.Reservations.TryGetValue(id,out var r)?r.TargetArea:0);result.Add(key+1,r?.DeadlineUnixSeconds??0);}return result;
    }
    private static void Snapshot(PreyAreaSpawnDefinition d,PreyAreaSpawnSnapshot b,PreyAreaSpawnPolicy policy)
    {
        Scope(d,b.Scope);Members(d,b.Members);
        if(b.Mode!=d.Program.Mode||b.DefinitionIdentity!=d.Identity)throw Fail("DefinitionMismatch","Typed stage/type/HP/rate source changed.");
        if(b.PolicyIdentity!=policy.Identity)throw Fail("PolicyMismatch","Clock/empty/selection policy changed.");
        if(b.Version<0||b.Receipts.Count!=b.Version||b.Receipts.Count>policy.MaximumOperations||b.Receipts.Keys.Any(k=>k==Guid.Empty)
            ||b.Receipts.Values.Any(r=>r.ExpectedVersion<0||r.ExpectedVersion>=b.Version||!Digest(r.InputIdentity))
            ||b.Receipts.Values.Select(r=>r.ExpectedVersion).Distinct().Count()!=b.Receipts.Count
            ||b.Areas.Count!=20||!b.Areas.Keys.ToHashSet().SetEquals(Enumerable.Range(301,20))||b.Reservations.Count>2
            ||b.LastTick<0||b.LastUnixSeconds is <0 or >int.MaxValue||b.LastStageVersion<0||b.LastPresenceVersion<0||!Digest(b.LastPresenceIdentity))throw Fail("InvalidSnapshot","Area/history/observation bounds are invalid.");
        var known=d.Dungeons[b.Scope.StageIndex].ToDictionary(d=>d.Id.Value);
        if(b.Areas.Any(p=>p.Value.Dungeon==0?p.Value.TypeRaw!=policy.EmptyAreaTypeRaw:
                !known.TryGetValue(p.Value.Dungeon,out var source)||p.Value.TypeRaw!=source.NativeTypeRaw)
            ||b.Areas.Values.Where(v=>v.Dungeon!=0).Select(v=>v.Dungeon).Distinct().Count()!=b.Areas.Values.Count(v=>v.Dungeon!=0)
            ||b.Scope.StageIndex==0&&b.Areas.Any(p=>p.Key>=317&&p.Value.Dungeon!=0)
            ||b.Scope.StageIndex==1&&b.Areas.Any(p=>p.Value.Dungeon!=(d.Phase2Areas.GetValueOrDefault(p.Key))))throw Fail("InvalidSnapshot","Area assignments are foreign, duplicated or not the current stage policy.");
        if(b.Reservations.Values.Where(r=>r.TargetArea!=0).Select(r=>r.TargetArea).Distinct().Count()!=b.Reservations.Values.Count(r=>r.TargetArea!=0)
            ||b.Reservations.Any(p=>b.Scope.StageIndex!=0||p.Key!=p.Value.Dungeon||p.Key!=LocalRaidModeRules.PreyTower(b.Mode,0)&&p.Key!=LocalRaidModeRules.PreyTower(b.Mode,1)
                ||p.Value.TargetArea!=0&&(p.Value.TargetArea is <301 or >316)||p.Value.DueTick<=0||p.Value.DeadlineUnixSeconds<0
                ||p.Value.TargetArea==0&&p.Value.DeadlineUnixSeconds==0))throw Fail("InvalidSnapshot","Tower reservation is invalid or overlaps another target.");
    }
    private static int Draw(PreyAreaSpawnDefinition d,StageExecutionScope scope,ulong seed,ref ulong counter,int count,CancellationToken token)
        =>checked((int)Draw(d,scope,seed,ref counter,(ulong)count,token));
    private static ulong Draw(PreyAreaSpawnDefinition d,StageExecutionScope scope,ulong seed,ref ulong counter,ulong count,CancellationToken token)
    {
        for(int attempt=0;attempt<16;attempt++)
        {
            token.ThrowIfCancellationRequested();ulong n=counter;counter=checked(counter+1);
            string hash=Hash(w=>{w.Write(LocalPolicy);w.Write(d.Identity);WriteScope(w,scope);w.Write(seed);w.Write(n);});
            ulong value=BinaryPrimitives.ReadUInt64LittleEndian(Convert.FromHexString(hash)),limit=ulong.MaxValue-ulong.MaxValue%count;
            if(value<limit)return value%count;
        }
        throw Fail("RandomLimit","Finite deterministic rejection-draw budget exceeded.");
    }
    private static ImmutableArray<PreyAreaSymbolDelta> Symbols(PreyAreaSpawnDefinition d,StageDomainPlanningContext c,PreyAreaSpawnSnapshot after)
        =>Projection(after).OrderBy(p=>p.Key).Where(p=>c.Symbols.GetValueOrDefault(p.Key)!=p.Value)
            .Select(p=>new PreyAreaSymbolDelta(d.Program.Symbols.Values.Single(s=>s.Key==p.Key),c.Symbols.GetValueOrDefault(p.Key),p.Value)).ToImmutableArray();
    internal static PreyAreaSpawnPlan Initialize(PreyAreaSpawnDefinition d,StageExecutionScope scope,ulong seed,ImmutableArray<ushort> members,
        StageDomainPlanningContext c,PreyAreaPresence presence,PreyAreaSpawnMoment now,PreyAreaSpawnPolicy policy,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();Scope(d,scope);Members(d,members);Moment(now);Context(d,scope,c,now);
        if(c.InputVersion!=0||presence is null||presence.Runs.IsDefault||presence.PlacementHolds.IsDefault||!presence.Runs.IsEmpty||!presence.PlacementHolds.IsEmpty)throw Fail("InvalidInitialization","New phase initialization requires version0 and no active actual runs.");
        string presenceIdentity=Presence(d,scope,members,presence,null);
        try
        {
            ulong counter=0;var areas=Enumerable.Range(301,20).ToImmutableDictionary(a=>a,_=>new PreyAreaSlot(0,policy.EmptyAreaTypeRaw)).ToBuilder();
            if(scope.StageIndex==0)
            {
                var route=LocalRaidModeRules.PreyGuideRoute(seed);
                var remaining=d.Dungeons[0].Where(row=>row.Role!=PreyAreaRole.MagicTower
                    &&(d.Program.Mode!=LocalRaidMode.Guide||row.SingleType is null||row.SingleType==route)).ToList();var free=Enumerable.Range(301,16).ToList();
                if(remaining.Count>free.Count)throw Fail("NoCapacity","Unique source initial placements exceed the sixteen ordinary areas.");
                while(remaining.Count>0)
                {
                    token.ThrowIfCancellationRequested();ulong total=checked((ulong)remaining.Sum(v=>(long)(v.RateRaw??1)));
                    ulong n=Draw(d,scope,seed,ref counter,total,token);int pick=0;while(n>=(ulong)(remaining[pick].RateRaw??1)){n-=(ulong)(remaining[pick].RateRaw??1);pick++;}
                    var source=remaining[pick];remaining.RemoveAt(pick);int at=Draw(d,scope,seed,ref counter,free.Count,token),area=free[at];free.RemoveAt(at);areas[area]=new(source.Id.Value,source.NativeTypeRaw);
                }
            }
            else foreach(var pair in d.Phase2Areas){var source=d.Dungeons[1].Single(s=>s.Id.Value==pair.Value);areas[pair.Key]=new(source.Id.Value,source.NativeTypeRaw);}
            var b=new PreyAreaSpawnSnapshot(scope,0,d.Identity,policy.Identity,seed,counter,members,areas.ToImmutable(),ImmutableDictionary<int,PreyAreaReservation>.Empty,
                now.Tick,now.UnixSeconds,c.InputVersion,presence.Version,presenceIdentity,ImmutableDictionary<Guid,PreyAreaOperationReceipt>.Empty){Mode=d.Program.Mode};
            var changes=d.Dungeons[scope.StageIndex].Select(v=>new PreyAreaDungeonDelta(v.Id,v.HpSymbol,c.Symbols.GetValueOrDefault(v.HpSymbol.Key),v.InitialHp,c.Dungeons[v.Id],v.InitialState,"SourceInitialState"))
                .Where(v=>v.HpBefore!=v.HpAfter||v.StateBefore!=v.StateAfter).ToImmutableArray();
            var areaChanges=b.Areas.Where(p=>c.Symbols.GetValueOrDefault(p.Key)!=p.Value.Dungeon||c.Symbols.GetValueOrDefault(p.Key+100)!=p.Value.TypeRaw)
                .Select(p=>new PreyAreaPlacementDelta(p.Key,new(c.Symbols.GetValueOrDefault(p.Key),c.Symbols.GetValueOrDefault(p.Key+100)),p.Value,"LocalInitialPlacement")).ToImmutableArray();
            token.ThrowIfCancellationRequested();return new(b,Symbols(d,c,b),changes,areaChanges,false);
        }
        catch(OverflowException){throw Fail("ArithmeticOverflow","Initial local planning arithmetic overflowed.");}
    }
    private static string InputIdentity(PreyAreaSpawnInput i)=>Hash(w=>
    {
        WriteScope(w,i.Scope);w.Write(i.ExpectedVersion);w.Write(i.OperationId.ToByteArray());w.Write(i.OwnerSeed);w.Write(i.Moment.Tick);w.Write(i.Moment.UnixSeconds);
        w.Write(i.Context.InputVersion);w.Write(i.Context.ClockTick);w.Write(i.Context.PlannedDomainRequests.Count);
        w.Write(i.Context.Symbols.Count);foreach(var p in i.Context.Symbols.OrderBy(p=>p.Key)){w.Write(p.Key);w.Write(p.Value);}
        w.Write(i.Context.Dungeons.Count);foreach(var p in i.Context.Dungeons.OrderBy(p=>p.Key.Value)){w.Write(p.Key.Value);w.Write((int)p.Value);}
        w.Write(i.Context.SymbolDelta is not null);if(i.Context.SymbolDelta is {} delta){w.Write(delta.Symbol.Key);w.Write(delta.Symbol.Name);w.Write(delta.Before);w.Write(delta.After);}
        WritePresence(w,i.Presence);
        switch(i.Command)
        {
            case PreyAreaReserve a:w.Write((byte)1);WriteAction(w,a.Action);break;
            case PreyAreaSpawn a:w.Write((byte)2);WriteAction(w,a.Action);break;
            case PreyAreaProjectionWrite a:w.Write((byte)3);WriteAction(w,a.Action);break;
            case PreyAreaObservePresence a:w.Write((byte)4);WritePresence(w,a.Before);w.Write(a.EvidenceId.ToByteArray());break;
            case PreyAreaRunEnded a:
                var proof=a.Proof!;w.Write((byte)5);WriteScope(w,proof.Scope);w.Write(proof.EvidenceId.ToByteArray());w.Write(proof.StageVersion);
                w.Write((int)proof.Kind);WriteRun(w,proof.Run);WritePresence(w,proof.Before);w.Write((int)proof.Protection);break;
            default:throw Fail("UnsupportedAction","Unsupported area command.");
        }
    });
    private static void BeforePresence(PreyAreaSpawnDefinition d,PreyAreaSpawnSnapshot b,PreyAreaPresence witness,string code)
    {
        if(witness is null||witness.Version!=b.LastPresenceVersion||Presence(d,b.Scope,b.Members,witness,b.Areas)!=b.LastPresenceIdentity)
            throw Fail(code,"Owner before-presence witness differs from the exact observed active/hold prefix.");
    }
    private static bool SameRuns(ImmutableArray<PreyAreaRunBinding> a,IEnumerable<PreyAreaRunBinding> b)
    {var expected=b.ToArray();return a.Length==expected.Length&&a.All(run=>expected.Any(old=>SameRun(run,old)));}
    private static bool SameHolds(ImmutableArray<PreyAreaPlacementHold> a,IEnumerable<PreyAreaPlacementHold> b)
    {var expected=b.ToArray();return a.Length==expected.Length&&a.All(hold=>expected.Any(old=>hold.EvidenceId==old.EvidenceId&&SameRun(hold.Run,old.Run)));}
    private static void Observation(PreyAreaSpawnDefinition d,PreyAreaSpawnSnapshot b,PreyAreaSpawnInput i,PreyAreaObservePresence command)
    {
        BeforePresence(d,b,command.Before,"InvalidPresenceTransition");
        if(command.EvidenceId==Guid.Empty||i.Presence.Version<=command.Before.Version
            ||command.Before.Runs.Any(old=>!i.Presence.Runs.Any(run=>SameRun(old,run)))
            ||i.Presence.PlacementHolds.Any(hold=>!command.Before.PlacementHolds.Any(old=>old.EvidenceId==hold.EvidenceId&&SameRun(hold.Run,old.Run))))
            throw Fail("InvalidPresenceTransition","Only actual new active runs or explicitly released old holds may be observed; run removal needs qualified termination.");
        foreach(var run in i.Presence.Runs.Where(run=>!command.Before.Runs.Any(old=>old.RunId==run.RunId)))
        {
            var source=d.Dungeons[b.Scope.StageIndex].Single(row=>row.Id==run.Dungeon);
            if(i.Context.Dungeons[run.Dungeon]!=StageDungeonState.Open||i.Context.Symbols.GetValueOrDefault(source.HpSymbol.Key)<=0)
                throw Fail("InvalidPresenceTransition","New real active runs require an open positive-HP source dungeon.");
        }
    }
    private static PreyAreaRunEndProof ProofHeader(PreyAreaSpawnSnapshot b,PreyAreaSpawnInput i,PreyAreaRunEnded command)
    {
        var proof=command.Proof;
        if(proof is null||proof.Scope!=b.Scope||proof.EvidenceId==Guid.Empty||proof.StageVersion!=i.Context.InputVersion
            ||!Enum.IsDefined(proof.Kind)||!Enum.IsDefined(proof.Protection)||proof.Run is null||proof.Before is null
            ||proof.Run.PartyId==Guid.Empty||proof.Run.RunId==Guid.Empty||proof.Run.Area is <301 or >320||proof.Run.Dungeon.Value<=0
            ||proof.Run.Members.IsDefaultOrEmpty||proof.Run.Members.Length>64||proof.Run.Members.Any(uid=>!b.Members.Contains(uid))
            ||proof.Run.Members.Distinct().Count()!=proof.Run.Members.Length
            ||command.Kind!=proof.Kind||command.PartyId!=proof.Run.PartyId||command.RunId!=proof.Run.RunId)
            throw Fail("InvalidRunProof","Explicit current owner/source/VM/evidence and exact run binding are required.");
        return proof;
    }
    private static PreyAreaRunEndProof Terminal(PreyAreaSpawnDefinition d,PreyAreaSpawnSnapshot b,PreyAreaSpawnInput i,PreyAreaRunEnded command)
    {
        var proof=ProofHeader(b,i,command);
        BeforePresence(d,b,proof.Before,"InvalidRunProof");
        if(!proof.Before.Runs.Any(run=>SameRun(run,proof.Run))||i.Presence.Version<=proof.Before.Version
            ||!SameRuns(i.Presence.Runs,proof.Before.Runs.Where(run=>run.RunId!=proof.Run.RunId)))
            throw Fail("InvalidRunProof","Qualified terminal must remove exactly its actual formerly active run.");
        IEnumerable<PreyAreaPlacementHold> holds=proof.Before.PlacementHolds;
        if(proof.Protection==PreyAreaTerminalProtection.Retain)holds=holds.Append(new(proof.Run,proof.EvidenceId));
        if(!SameHolds(i.Presence.PlacementHolds,holds))throw Fail("InvalidRunProof","Owner must explicitly release placement protection or provide the exact terminal hold.");
        return proof;
    }
    internal static PreyAreaSpawnPlan Plan(PreyAreaSpawnDefinition d,PreyAreaSpawnSnapshot b,PreyAreaSpawnInput i,PreyAreaSpawnPolicy policy,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();Snapshot(d,b,policy);
        if(i.Scope!=b.Scope)throw Fail("ScopeMismatch","Input belongs to another immutable owner/phase.");
        if(i.OwnerSeed!=b.OwnerSeed)throw Fail("SeedMismatch","Owner seed cannot be rebound.");
        if(i.OperationId==Guid.Empty||i.ExpectedVersion<0)throw Fail("InvalidInput","Expected domain version and unique operation evidence are required.");
        bool projection=i.Command is PreyAreaProjectionWrite;
        Moment(i.Moment);Context(d,b.Scope,i.Context,i.Moment,projection);
        string presence=Presence(d,b.Scope,b.Members,i.Presence,null);
        StageAction? action=i.Command switch {PreyAreaReserve r=>r.Action,PreyAreaSpawn spawn=>spawn.Action,PreyAreaProjectionWrite write=>write.Action,_=>null};
        if(action is not null&&(!CanPlan(d,action)||!d.Program.Stages.Single(s=>s.WireIndex==b.Scope.StageIndex).Rules.SelectMany(r=>r.OrderedActions).Contains(action)))
            throw Fail("UnsupportedAction","Action/source span is absent from this exact current phase.");
        if(projection&&(!ResetAction(action!)||i.Context.SymbolDelta is not {} delta||action is not StageSetSymbol set||delta.Symbol!=set.Target
            ||delta.Before!=i.Context.Symbols.GetValueOrDefault(set.Target.Key)||delta.After!=0))
            throw Fail("InvalidProjectionWrite","Tower SET0 needs its exact current ordered script delta.");
        // Validate immutable proof shape before hashing. Exact historical replay is
        // allowed against its original witnessed prefix, with no repeated effects.
        if(i.Command is PreyAreaObservePresence observe)
        {if(observe.Before is null)throw Fail("InvalidPresenceTransition","Before-presence witness required.");_=Presence(d,b.Scope,b.Members,observe.Before,null);}
        if(i.Command is PreyAreaRunEnded terminal)
        {var historical=ProofHeader(b,i,terminal);_=Presence(d,b.Scope,b.Members,historical.Before,null);}
        string identity=InputIdentity(i);
        if(b.Receipts.TryGetValue(i.OperationId,out var prior))
        {if(prior.ExpectedVersion!=i.ExpectedVersion||prior.InputIdentity!=identity)throw Fail("OperationConflict","Operation evidence has different immutable input.");return new(b,[],[],[],true);}
        _=Presence(d,b.Scope,b.Members,i.Presence,b.Areas);
        if(i.ExpectedVersion!=b.Version)throw Fail("VersionMismatch","Domain version changed.");
        if(b.Receipts.Count>=policy.MaximumOperations)throw Fail("OperationLimit","No operation history is evicted.");
        if(i.Moment.Tick<b.LastTick||i.Moment.UnixSeconds<b.LastUnixSeconds)throw Fail("ClockRegression","Paired owner clock moved backwards.");
        if(i.Moment.Tick==b.LastTick&&i.Moment.UnixSeconds!=b.LastUnixSeconds)throw Fail("ClockPairMismatch","Same monotonic instant cannot have two Unix values.");
        if(i.Context.InputVersion<b.LastStageVersion)throw Fail("StageVersionRegression","Owner VM prefix is older than the last observation.");
        if(i.Presence.Version<b.LastPresenceVersion||i.Presence.Version==b.LastPresenceVersion&&presence!=b.LastPresenceIdentity)
            throw Fail("PresenceConflict","Actual presence version was rewound or rebound.");
        if(Projection(b).Any(p=>i.Context.Symbols.GetValueOrDefault(p.Key)!=p.Value))throw Fail("VmMismatch","Current area/tower VM prefix differs from the domain snapshot.");
        PreyAreaRunEndProof? proof=null;
        if(i.Command is PreyAreaObservePresence observation)Observation(d,b,i,observation);
        else if(i.Command is PreyAreaRunEnded ended)proof=Terminal(d,b,i,ended);
        else if(i.Presence.Version!=b.LastPresenceVersion||presence!=b.LastPresenceIdentity)
            throw Fail("PresenceConflict","Observe actual owner lifecycle changes before source actions.");
        try
        {
            var areas=b.Areas.ToBuilder();var reservations=b.Reservations.ToBuilder();ulong counter=b.DrawCounter;
            var dungeonChanges=ImmutableArray.CreateBuilder<PreyAreaDungeonDelta>();PreyAreaRunOutcome? outcome=null;
            bool Busy(int area)=>i.Presence.Runs.Any(r=>r.Area==area)||i.Presence.PlacementHolds.Any(h=>h.Run.Area==area);
            if(i.Command is PreyAreaProjectionWrite write)
            {
                int key=write.Action.Target.Key,id=LocalRaidModeRules.PreyTower(b.Mode,key<=221?0:1);
                if(reservations.TryGetValue(id,out var old))
                {
                    var updated=key%2==0?old with {TargetArea=0}:old with {DeadlineUnixSeconds=0};
                    if(updated.TargetArea==0&&updated.DeadlineUnixSeconds==0)reservations.Remove(id);else reservations[id]=updated;
                }
            }
            else if(i.Command is PreyAreaReserve or PreyAreaSpawn)
            {
                if(reservations.Values.Any(r=>r.TargetArea==0||r.DeadlineUnixSeconds==0))throw Fail("ResetIncomplete","Complete both ordered tower reset writes before reserve/spawn.");
                if(i.Command is PreyAreaReserve reserve)
                {
                    int id=reserve.Action.RawA;var occupied=b.Areas.Where(p=>p.Value.Dungeon==id).Select(p=>p.Key).ToHashSet();
                    var blocked=b.Reservations.Where(p=>p.Key!=id).Select(p=>p.Value.TargetArea).ToHashSet();
                    bool Candidate(int area)=>!blocked.Contains(area)&&!occupied.Contains(area)&&!Busy(area);
                    var empty=Enumerable.Range(301,16).Where(a=>Candidate(a)&&b.Areas[a].Dungeon==0).ToArray();
                    var replaceable=Enumerable.Range(301,16).Where(a=>Candidate(a)&&b.Areas[a].Dungeon!=0&&d.Dungeons[0].Single(x=>x.Id.Value==b.Areas[a].Dungeon).Role==PreyAreaRole.Defence).ToArray();
                    var choices=empty.Length>0?empty:replaceable;if(choices.Length==0)throw Fail("NoCapacity","No empty or idle replaceable source defence area is available.");
                    int target=choices[Draw(d,b.Scope,b.OwnerSeed,ref counter,choices.Length,token)];
                    int deadline=checked((int)checked(i.Moment.UnixSeconds+reserve.Action.RawB));long due=checked(i.Moment.Tick+checked((long)reserve.Action.RawB*policy.TimestampFrequency));
                    reservations[id]=new(id,target,due,deadline);
                }
                else
                {
                    int id=((PreyAreaSpawn)i.Command).Action.RawValue;
                    if(!reservations.TryGetValue(id,out var reservation))throw Fail("MissingReservation","SPAWN requires its frozen target and paired deadline.");
                    if(i.Moment.Tick<reservation.DueTick||i.Moment.UnixSeconds<reservation.DeadlineUnixSeconds)throw Fail("ReservationNotDue","Both owner clock deadlines must have arrived.");
                    int target=reservation.TargetArea;var current=b.Areas.Where(p=>p.Value.Dungeon==id).Select(p=>p.Key).ToArray();
                    if(Busy(target)||current.Any(Busy))throw Fail("ProtectedPresence","A real active run or explicit owner hold protects the source/target.");
                    var previous=b.Areas[target];
                    if(previous.Dungeon!=0&&previous.Dungeon!=id)
                    {
                        var retired=d.Dungeons[0].Single(row=>row.Id.Value==previous.Dungeon);
                        if(retired.Role!=PreyAreaRole.Defence)throw Fail("NoCapacity","Only idle source defence may be replaced by this local policy.");
                        int hp=i.Context.Symbols.GetValueOrDefault(retired.HpSymbol.Key);
                        dungeonChanges.Add(new(retired.Id,retired.HpSymbol,hp,hp,i.Context.Dungeons[retired.Id],StageDungeonState.Closed,"LocalRetireIdleDefenceNoClear"));
                    }
                    foreach(int old in current)if(old!=target)areas[old]=new(0,policy.EmptyAreaTypeRaw);
                    var spawned=d.Dungeons[0].Single(row=>row.Id.Value==id);areas[target]=new(id,spawned.NativeTypeRaw);reservations.Remove(id);
                    dungeonChanges.Add(new(spawned.Id,spawned.HpSymbol,i.Context.Symbols.GetValueOrDefault(spawned.HpSymbol.Key),spawned.InitialHp,i.Context.Dungeons[spawned.Id],StageDungeonState.Open,"LocalSpawnResetNoActor"));
                }
            }
            else if(proof is not null)
            {
                if(proof.Kind==PreyAreaRunEndKind.Cleared)
                {
                    var source=d.Dungeons[b.Scope.StageIndex].Single(row=>row.Id==proof.Run.Dungeon);
                    dungeonChanges.Add(new(source.Id,source.HpSymbol,i.Context.Symbols.GetValueOrDefault(source.HpSymbol.Key),0,i.Context.Dungeons[source.Id],StageDungeonState.Cleared,"QualifiedOwnerRunClearedScriptProgress"));
                }
                outcome=new(b.Scope,proof.EvidenceId,proof.StageVersion,proof.Kind,proof.Run,proof.Protection);
            }
            else if(i.Command is not PreyAreaObservePresence)throw Fail("UnsupportedAction","Unsupported area command.");
            var after=b with {Version=checked(b.Version+1),DrawCounter=counter,Areas=areas.ToImmutable(),Reservations=reservations.ToImmutable(),
                LastTick=i.Moment.Tick,LastUnixSeconds=i.Moment.UnixSeconds,LastStageVersion=i.Context.InputVersion,LastPresenceVersion=i.Presence.Version,LastPresenceIdentity=presence,
                Receipts=b.Receipts.Add(i.OperationId,new(b.Version,identity))};
            var changed=after.Areas.Where(p=>p.Value!=b.Areas[p.Key]).Select(p=>new PreyAreaPlacementDelta(p.Key,b.Areas[p.Key],p.Value,"LocalSpawnNoClear")).ToImmutableArray();
            var symbols=Symbols(d,i.Context,after).Where(value=>i.Context.SymbolDelta?.Symbol!=value.Symbol).ToImmutableArray();
            token.ThrowIfCancellationRequested();return new(after,symbols,dungeonChanges.ToImmutable(),changed,false){Outcome=outcome};
        }
        catch(OverflowException){throw Fail("ArithmeticOverflow","Checked clock, PRNG or domain version overflowed; no plan returned.");}
    }
}
