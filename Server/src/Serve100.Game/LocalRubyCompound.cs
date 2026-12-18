using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalRubyCompoundTier(uint Item,int Points,int Threshold);
public sealed record LocalRubyCompoundLimit(int Minimum,int Maximum,int MaximumInputTier);
public sealed record LocalRubyCompoundRules(ImmutableArray<LocalRubyCompoundTier> Tiers,ImmutableArray<LocalRubyCompoundLimit> Limits,
    ImmutableArray<int> DisplayRanges);
public sealed record LocalRubyCompoundCommand(ImmutableArray<int> Slots,ImmutableArray<byte> Body):SessionCommand;
public sealed record LocalRubyCompoundProof(string Policy,long Week,string Clear,Guid Run,string Body,ImmutableArray<int> Slots,
    ImmutableArray<uint> Items,uint Product,int Sample,string Hash,LocalRubyCompoundRules Rules);
public enum LocalRubyCompoundStatus { Projected,Compounded,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalRubyCompoundOutcome(LocalRubyCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,uint Product=0,bool Apply=false,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets,Run]:[];
}
public static class LocalRubyCompound
{
    // The native UI computes cumulative quality chances from sum(points)/threshold.
    // This policy uses one uniform draw on the exact common denominator; it does
    // not claim to recover the original server's random generator or draw order.
    public const string Policy="LocalRubyCompound/v1";
    public const int Resolution=1500;
    public static string Key(long week,byte floor)=>$"ruby-compound:{week}:{floor}";
    public static void Validate(LocalRubyCompoundRules rules)
    {
        if(rules.Tiers.IsDefault||rules.Tiers.Length!=4||rules.Limits.IsDefault||rules.Limits.Length!=3
            ||!rules.Tiers.Select(row=>row.Item).SequenceEqual(new uint[]{10312271,10312272,10312273,10319994})
            ||rules.Tiers.Take(3).Any(row=>row.Points is <=0 or >1500)||rules.Tiers[3].Points!=-1||rules.Tiers[0].Threshold!=1
            ||rules.Tiers.Any(row=>row.Threshold<=0||Resolution%row.Threshold!=0)
            ||!rules.Tiers.Select(row=>row.Threshold).SequenceEqual(rules.Tiers.Select(row=>row.Threshold).Order())
            ||rules.Limits.Any(row=>row.Minimum<2||row.Maximum>5||row.Minimum>row.Maximum||row.MaximumInputTier is <1 or >2)
            ||rules.DisplayRanges.IsDefault||rules.DisplayRanges.Length!=10||rules.DisplayRanges[0]!=0||rules.DisplayRanges[^1]!=100000
            ||rules.DisplayRanges.Chunk(2).Any(row=>row[0]>row[1])
            ||rules.DisplayRanges.Chunk(2).Skip(1).Where((row,i)=>row[0]!=rules.DisplayRanges[i*2+1]+1).Any())
            throw new InvalidDataException("Ruby compound resource shape is unsupported");
    }
    public static bool Body(ImmutableArray<byte> body,ImmutableArray<int> slots)
    {
        if(body.IsDefault||body.Length!=24||slots.IsDefault||slots.Length>5||slots.Any(slot=>slot is <0 or >=100)
            ||slots.Distinct().Count()!=slots.Length||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan())!=slots.Length)return false;
        for(int i=0;i<5;i++)
            if(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan().Slice(4+i*4))!=(i<slots.Length?slots[i]:-1))return false;
        return true;
    }
    public static int Kind(uint dungeon)=>dungeon==100000650?2:dungeon is >=100000640 and <=100000644?0:
        dungeon is >=100000645 and <=100000649?1:throw new InvalidDataException("Ruby composition requires a hidden dungeon");
    public static uint Product(LocalRubyCompoundRules rules,int kind,ImmutableArray<uint> items,int sample)
    {
        Validate(rules);
        if(kind is <0 or >2||sample is <0 or >=Resolution||items.IsDefault)throw new InvalidDataException("Ruby compound draw is invalid");
        var limit=rules.Limits[kind];
        if(items.Length<limit.Minimum||items.Length>limit.Maximum)throw new InvalidDataException("Ruby compound material count is invalid");
        int sum=0;
        foreach(uint item in items)
        {
            int tier=rules.Tiers.Select(row=>row.Item).ToImmutableArray().IndexOf(item);
            if(tier<0||tier>limit.MaximumInputTier)throw new InvalidDataException("Ruby compound material quality is not allowed by this box");
            sum=checked(sum+rules.Tiers[tier].Points);
        }
        for(int tier=limit.MaximumInputTier+1;tier>=0;tier--)
            if((long)(sample+1)*rules.Tiers[tier].Threshold<=(long)sum*Resolution)return rules.Tiers[tier].Item;
        throw new InvalidDataException("Ruby compound resources do not cover the whole draw");
    }
    internal static void Replay(LocalAssetsSnapshot assets,long week,LocalRewardReceipt receipt,List<uint> slots,HashSet<string> composed)
    {
        var proof=JsonSerializer.Deserialize<LocalRubyCompoundProof>(receipt.Input)??throw new InvalidDataException("Ruby compound proof is absent");
        if(proof.Policy!=Policy||proof.Week!=week||receipt.Input!=JsonSerializer.Serialize(proof)||receipt.Result!="compounded"
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||!receipt.Grants.IsEmpty||proof.Rules is null
            ||proof.Hash is not {Length:64}||!proof.Hash.All(Uri.IsHexDigit)
            ||!assets.Receipts.TryGetValue(proof.Clear,out var source)||source.Revision>=receipt.Revision
            ||JsonSerializer.Deserialize<LocalRubyClear>(source.Input) is not {} clear||clear.Run!=proof.Run||clear.Week!=week
            ||!LocalRubyRoutes.Hidden(clear.Dungeon)||clear.Advance is null||proof.Clear!=$"ruby-hidden-clear:{week}:{clear.Floor}"
            ||receipt.Key!=Key(week,clear.Floor)||!composed.Add(proof.Clear)
            ||!Body([..Convert.FromBase64String(proof.Body)],proof.Slots))throw new InvalidDataException("Ruby compound source identity changed");
        var visible=LocalRubyTreasure.VisibleSlots(slots);
        var selected=proof.Slots.Select(slot=>slot<visible.Length?visible[slot]:-1).ToArray();
        if(selected.Any(slot=>slot<0||slot>=slots.Count||slots[slot]==uint.MaxValue)||slots.Count>=100
            ||!selected.Select(slot=>slots[slot]).SequenceEqual(proof.Items)
            ||proof.Product!=Product(proof.Rules,Kind(clear.Dungeon),proof.Items,proof.Sample))
            throw new InvalidDataException("Ruby compound differs from its committed materials and quality draw");
        foreach(int slot in selected)slots[slot]=uint.MaxValue;
        slots.Add(proof.Product);
    }
}
public sealed class LocalRubyCompoundExecutor(ILocalAssetsStore store,ICommandExecutor next):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRubyCompoundCommand request)return await next.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Fail(LocalRubyCompoundStatus status,string reason)=>new("LocalRubyCompound",new LocalRubyCompoundOutcome(status,account,null,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Fail(LocalRubyCompoundStatus.LeaseLost,"Ruby owner is retired");
        if(!LocalRubyCompound.Body(request.Body,request.Slots))return Fail(LocalRubyCompoundStatus.Rejected,"Ruby compound shape is invalid");
        try
        {
            if(!LocalRubyCurse.Allowed(account.Selected!)||!run.Current(account)
                ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                ||run.Gate!=LocalRubyCurse.Gate||run.Phase is not (LocalDungeonPhase.Selecting or LocalDungeonPhase.Ready))
                return Fail(LocalRubyCompoundStatus.Rejected,"Ruby composition requires its current Ruby view");
            var before=await store.ReadAssetsAsync(account,token);
            var treasury=LocalRubyTreasure.Read(before,DateTimeOffset.UtcNow);
            // Native7F2310 sends a zero-count C1875 when opening the composition
            // window. It is a read-only query, with no composition-success ACK.
            if(request.Slots.IsEmpty)return new("LocalRubyCompound",new LocalRubyCompoundOutcome(LocalRubyCompoundStatus.Projected,account,before,
                run with {RubyViewWeek=treasury.Week,RubyTreasureView=treasury},Apply:true));
            if(!LocalRubyRoutes.Hidden(run.Definition?.Id??0)||run.Definition?.RubyResources is not {Compound:{} rules} resources)
                return Fail(LocalRubyCompoundStatus.Rejected,"Ruby composition requires its current cleared hidden room");
            _=LocalRubyCurse.RequireClear(account,before,run);var entry=run.RubyEntry!;
            if(entry.Week!=treasury.Week)return Fail(LocalRubyCompoundStatus.Rejected,"Ruby compound week expired");
            string key=LocalRubyCompound.Key(entry.Week,entry.Floor),body=Convert.ToBase64String(request.Body.AsSpan());
            if(before.Receipts.TryGetValue(key,out var previous))
            {
                var saved=JsonSerializer.Deserialize<LocalRubyCompoundProof>(previous.Input)!;
                if(saved.Run!=run.RunId||saved.Body!=body)return Fail(LocalRubyCompoundStatus.Rejected,"This hidden clear already supplied its composition");
                return new("LocalRubyCompound",new LocalRubyCompoundOutcome(LocalRubyCompoundStatus.Replay,account,before,run,saved.Product));
            }
            var visible=LocalRubyTreasure.VisibleSlots(treasury.Boxes);
            var selected=request.Slots.Select(slot=>slot<visible.Length?visible[slot]:-1).ToArray();
            if(treasury.Boxes.Length>=100||selected.Any(slot=>slot<0||slot>=treasury.Boxes.Length||treasury.Boxes[slot]==uint.MaxValue))
                return Fail(LocalRubyCompoundStatus.Rejected,"Ruby compound material source or result capacity is unavailable");
            var items=selected.Select(slot=>treasury.Boxes[slot]).ToImmutableArray();
            // Validate eligibility before drawing. Freeze the one result in the same
            // prepared transaction as virtual source consumption and clear usage.
            _=LocalRubyCompound.Product(rules,LocalRubyCompound.Kind(entry.Dungeon),items,0);
            int sample=RandomNumberGenerator.GetInt32(LocalRubyCompound.Resolution);
            uint product=LocalRubyCompound.Product(rules,LocalRubyCompound.Kind(entry.Dungeon),items,sample);
            var proof=new LocalRubyCompoundProof(LocalRubyCompound.Policy,entry.Week,LocalRubyCurse.ClearKey(entry),run.RunId,body,
                request.Slots,items,product,sample,resources.Hash,rules);
            var planned=LocalAssetMutations.PlanChange(account,before,[],[],new(),new(key,JsonSerializer.Serialize(proof),"compounded"));
            var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,planned);
                return new("LocalRubyCompound",Prepared:new LocalDungeonPreparedEffect(write,
                    new("LocalRubyCompound",new LocalRubyCompoundOutcome(LocalRubyCompoundStatus.Compounded,write.ProposedAccount,write.ProposedAssets,run,product,Apply:true)),
                    Fail(LocalRubyCompoundStatus.PersistenceFailure,"Ruby compound COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalRubyCompoundStatus.LeaseLost,"Ruby durable owner changed");}
        catch(LocalEntryPersistenceException error){return Fail(LocalRubyCompoundStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Fail(LocalRubyCompoundStatus.Rejected,error.Message);}
    }
}
