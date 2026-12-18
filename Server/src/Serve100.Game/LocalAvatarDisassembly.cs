using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;
namespace Serve100.Game;

public sealed record LocalAvatarDisassemblyTier(int Minimum,int Maximum,ImmutableArray<uint> Boosters);
public sealed record LocalAvatarDisassemblyNode(LocalItemTemplate? Leaf,ImmutableArray<LocalGiftBoxRandomPool> Pools);
public sealed record LocalAvatarDisassemblyDefinition(LocalSpecialTemplate Template,int Points,
    ImmutableDictionary<uint,int> Emblems,ImmutableArray<LocalAvatarDisassemblyTier> Tiers,ImmutableDictionary<uint,LocalAvatarDisassemblyNode> Nodes);
public interface ILocalAvatarDisassemblyCatalog { LocalAvatarDisassemblyDefinition? Get(uint template); }
public sealed record LocalAvatarDisassemblyCommand(ushort Sequence,ushort Slot,uint Template):SessionCommand;
public sealed record LocalAvatarDisassemblyPlan(LocalAvatarDisassemblyCommand Request,long Time,int Seed,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalAvatarDisassemblyCatalog Catalog)
{
    public bool AllowSpecialLobby { get; init; }
}
public sealed record LocalAvatarDisassemblyReplay(Guid Owner,long Epoch,int Character,LocalAvatarDisassemblyCommand Request,long Revision,long AccountRevision):IModuleState
{
    public bool Matches(LocalAccountSnapshot? account, LocalAssetsSnapshot? assets, LocalAvatarDisassemblyCommand request)
        => account is not null && assets is not null && Owner == account.OwnerGuid && Epoch == account.Epoch
            && Character == account.Selected?.Id && Request == request
            && Revision == assets.Revision && AccountRevision == assets.AccountRevision;
}
public sealed record LocalAvatarDisassemblyOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalAvatarDisassemblyReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalAvatarDisassemblyRules
{
    public static LocalAvatarDisassemblyPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarDisassemblyCommand request,
        ILocalAvatarDisassemblyCatalog catalog,long time,int seed,bool allowSpecialLobby=false)
    {
        var c=account.Selected??throw new InvalidDataException("Avatar disassembly requires a character");
        bool readyTownOrSpecialLobby=account.Phase==LocalEntryPhase.TownReady
            ||(allowSpecialLobby&&account.Phase==LocalEntryPhase.Selected);
        if(!before.Current(account)||!readyTownOrSpecialLobby||c.Gameplay.Progression.Hp==0||time<=0||request.Slot>=480)
            throw new InvalidDataException("Avatar disassembly requires a ready town owner");
        var target=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==request.Slot)
            ??throw new InvalidDataException("Avatar disassembly slot is absent");
        var d=catalog.Get(request.Template)??throw new InvalidDataException("Avatar disassembly PVF rules unavailable");
        if(target.Template.TemplateId!=request.Template||target.Template.ResourceHash!=d.Template.ResourceHash||target.Template.Kind!=LocalSpecialItemKind.Avatar
            ||target.Attributes.Locked||target.Attributes.Binding!=0||target.Attributes.ExpiresAt is not null||target.Avatar is null||target.Template.InitialSealed
            ||target.Template.ResourceExpiration is not null||target.Template.RelativeLifetimeSeconds!=0||target.Template.DailyDeletion||target.Template.WeeklyDeletionDay is not null)
            throw new InvalidDataException("Disassembly requires an unlocked permanent PVF avatar in its bag");
        LocalSpecialAssetsRules.Validate(c.Gameplay.SpecialAssets);
        int points=d.Points;var sockets=target.Avatar.Sockets;
        for(int at=0;at<sockets.Length;at+=6)
        {
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(sockets.AsSpan(at+2,4));
            if(id is 0 or uint.MaxValue)continue;
            if(!d.Emblems.TryGetValue(id,out int add))throw new InvalidDataException("Embedded emblem disassembly points unavailable");
            points=checked(points+add);
        }
        var tiers=d.Tiers;int top=tiers.Max(t=>t.Maximum);
        var tier=tiers.SingleOrDefault(t=>Math.Min(points,top)>=t.Minimum&&Math.Min(points,top)<=t.Maximum)
            ??throw new InvalidDataException("Avatar disassembly score has no PVF tier");
        var random=new Random(seed);var rewards=new Dictionary<uint,uint>();int steps=0;
        void Draw(uint id,int depth)
        {
            if(depth>8||++steps>4096||!d.Nodes.TryGetValue(id,out var node))throw new InvalidDataException("Invalid disassembly reward graph");
            if(node.Leaf is not null){rewards[id]=checked(rewards.GetValueOrDefault(id)+1);return;}
            var pools=node.Pools.Where(pool=>pool.PermitsJob(c.Job)&&c.Level>=pool.MinimumLevel&&c.Level<=pool.MaximumLevel
                &&(pool.GrowType is null||pool.GrowType==(c.Gameplay.Progression.GrowType&15))).ToArray();
            if(pools.Length==0)throw new InvalidDataException("Disassembly reward pool does not match the character");
            foreach(var pool in pools)for(int i=0;i<pool.DrawCount;i++)
            {
                long roll=random.NextInt64(checked((long)pool.Entries.Sum(e=>(decimal)e.Weight)));
                var choice=pool.Entries.First(e=>{if((ulong)roll<e.Weight)return true;roll-=checked((long)e.Weight);return false;}).Reward;
                for(uint n=0;n<choice.Count;n++)Draw(choice.TemplateId,depth+1);
            }
        }
        foreach(uint booster in tier.Boosters)Draw(booster,0);
        if(rewards.Count is 0 or >255)throw new InvalidDataException("Invalid avatar disassembly result count");
        var changed=c with {Gameplay=c.Gameplay with {SpecialAssets=c.Gameplay.SpecialAssets with
            {Items=c.Gameplay.SpecialAssets.Items.Where(x=>x.InstanceId!=target.InstanceId).ToImmutableArray()}}};
        var grants=rewards.OrderBy(x=>x.Key).Select(x=>LocalGiftBoxRules.Grant(d.Nodes[x.Key].Leaf!,x.Value,DateTimeOffset.FromUnixTimeSeconds(time))).ToImmutableArray();
        var assets=LocalAssetsRules.PlanChange(account,before,[],grants,new(),nextCharacter:changed);
        return new LocalAvatarDisassemblyPlan(request,time,seed,changed,assets,catalog){AllowSpecialLobby=allowSpecialLobby};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Seed,plan.AllowSpecialLobby);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Avatar disassembly changes its frozen input or reward plan");
    }
}
public sealed class LocalAvatarDisassemblyExecutor(ILocalAssetsStore store,ILocalAvatarDisassemblyCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarDisassemblyCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus s,string? reason=null)=>new("LocalAvatarDisassembly",new LocalAvatarDisassemblyOutcome(s,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        bool allowSpecialLobby=LocalSpecialChannelRules.CanProjectAssets(account,context.Snapshot.Get<LocalChannelState>());
        if(!allowSpecialLobby&&!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))return Reject(LocalAvatarCompoundStatus.Rejected,"Disassembly requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAvatarDisassemblyReplay>()?.Matches(account,assets,request)==true)
                return Reject(LocalAvatarCompoundStatus.Replay);
            var plan=LocalAvatarDisassemblyRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),RandomNumberGenerator.GetInt32(int.MaxValue),allowSpecialLobby);
            var write=await store.PrepareAvatarDisassemblyAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var success=new CommandEffect("LocalAvatarDisassembly",new LocalAvatarDisassemblyOutcome(LocalAvatarCompoundStatus.Used,next,proposed,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,proposed.Revision,proposed.AccountRevision)));
                return new("LocalAvatarDisassembly",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Avatar disassembly exceeds native bounds");}
    }
}
