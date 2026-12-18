using System.Collections.Immutable;
using System.Security.Cryptography;
namespace Serve100.Game;

public sealed record LocalRuneSynthesisRecipe(byte Group,byte Mode,byte Rarity,uint Count,uint Gold,uint UpgradeChance,uint OwnClassChance);
public sealed record LocalRuneSynthesisTicket(LocalItemTemplate Template,byte Group);
public interface ILocalRuneSynthesisCatalog
{
    LocalRuneSynthesisRecipe? Recipe(byte group,byte mode,uint rarity);
    LocalRuneSynthesisTicket? Ticket(uint template);
    ImmutableArray<LocalRuneGiftCandidate> Candidates {get;}
    void RequireAccess(LocalCharacter character,byte group);
    void RequirePortableAccess(LocalCharacter character);
}
public sealed record LocalRuneSynthesisCommand(ushort Sequence,byte Group,byte Mode,uint Count,uint Rarity,
    ImmutableArray<ushort> Slots,uint TicketTemplate=0,ushort TicketSlot=0):SessionCommand
{
    public long? NativeRequestPosition {get;init;}
    public bool? NativeRequestIsNew {get;init;}
}
public sealed record LocalRuneSynthesisPlan(LocalRuneSynthesisCommand Request,long Time,int Seed,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalRuneSynthesisCatalog Catalog,ushort ResultSlot,uint ResultTemplate,bool Upgraded)
{
    public LocalChannelTownScene? TownScene {get;init;}
}
public sealed record LocalRuneSynthesisReplay(Guid Owner,long Epoch,int Character,LocalRuneSynthesisCommand Request,
    long Revision,long AccountRevision,ushort Slot,uint Template,bool Upgraded):IModuleState
{
    public string Scene {get;init;}="";
}
public sealed record LocalRuneSynthesisOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalRuneSynthesisReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalRuneSynthesisRules
{
    public static bool SameRequest(LocalRuneSynthesisCommand a,LocalRuneSynthesisCommand b)
        =>a.Sequence==b.Sequence&&a.NativeRequestPosition==b.NativeRequestPosition&&a.Group==b.Group&&a.Mode==b.Mode&&a.Count==b.Count&&a.Rarity==b.Rarity
            &&a.TicketTemplate==b.TicketTemplate&&a.TicketSlot==b.TicketSlot&&a.Slots.SequenceEqual(b.Slots);
    public static LocalRuneSynthesisPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRuneSynthesisCommand request,
        ILocalRuneSynthesisCatalog catalog,long time,int seed,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var c=account.Selected??throw new InvalidDataException("Rune synthesis requires a selected character");
        townScene?.RequireTown(account);
        if(!LocalChannelTownScene.ReadyTown(account,townScene)||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||time<=0)
            throw new InvalidDataException("Rune synthesis requires a living town character");
        var recipe=catalog.Recipe(request.Group,request.Mode,request.Rarity)
            ??throw new InvalidDataException("Rune synthesis resource recipe is unavailable");
        if(request.Group>2||request.Mode>1||recipe.Group!=request.Group||recipe.Mode!=request.Mode||recipe.Rarity!=request.Rarity
            ||recipe.Count!=3||request.Count!=recipe.Count||request.Slots.IsDefault||request.Slots.Length!=5
            ||request.Slots.Take(3).Distinct().Count()!=3||request.Slots.Skip(3).Any(s=>s!=ushort.MaxValue)
            ||recipe.UpgradeChance>10000||recipe.OwnClassChance>10000)
            throw new InvalidDataException("Rune synthesis count, slots or mode is unsupported");
        var ticket=RequireEntry(townScene?.TownCharacter(account)??c,before,request,catalog,time);
        if(request.Mode==1&&c.Job is not (9 or 10)&&(c.Gameplay.Progression.GrowType&15)==0)
            throw new InvalidDataException("Own-class synthesis requires an advanced profession");
        var inputs=new List<LocalSpecialAsset>();
        LocalSpecialAssetsRules.Validate(c.Gameplay.SpecialAssets);
        foreach(ushort slot in request.Slots.Take(3))
        {
            var item=c.Gameplay.SpecialAssets.Items.SingleOrDefault(i=>i.Location==46&&i.Slot==slot)
                ??throw new InvalidDataException("Rune synthesis source slot is empty");
            var candidate=catalog.Candidates.SingleOrDefault(p=>p.TemplateId==item.Template.TemplateId)
                ??throw new InvalidDataException("Rune synthesis source is not in the complete frozen rune book");
            if(item.InstanceId==Guid.Empty||candidate.Group!=request.Group||candidate.Rarity!=request.Rarity
                ||candidate.Product.Template!=item.Template||item.Attributes.Locked
                ||request.Mode==1&&(candidate.Job!=c.Job||candidate.GrowType!=(c.Gameplay.Progression.GrowType&15))
                ||LocalFixedExpirationPolicy.IsExpired(item,time)
                ||request.Group==0&&(item.Template.Kind!=LocalSpecialItemKind.RuneStone||slot is <80 or >319)
                ||request.Group!=0&&(item.Template.Kind!=LocalSpecialItemKind.RuneTotem||slot>79))
                throw new InvalidDataException("Rune synthesis source type, grade, identity, resource or lock changed");
            inputs.Add(item);
        }
        // Freeze every draw in the plan; commit validation repeats the same seed, never a new lottery.
        var random=new Random(seed);bool upgraded=random.Next(10000)<recipe.UpgradeChance;
        byte rarity=checked((byte)(request.Rarity+(upgraded?1:0)));
        var candidates=catalog.Candidates.Where(p=>p.Group==request.Group&&p.Rarity==rarity).ToArray();
        bool advanced=c.Job is 9 or 10||(c.Gameplay.Progression.GrowType&15)!=0;
        bool Own(LocalRuneGiftCandidate p)=>p.Job==c.Job&&p.GrowType==(c.Gameplay.Progression.GrowType&15);
        // Both nonzero branches must exist before any draw; an incomplete cohort never gets reweighted.
        foreach(byte grade in recipe.UpgradeChance==0?new[]{recipe.Rarity}:recipe.UpgradeChance==10000?new[]{checked((byte)(recipe.Rarity+1))}:new[]{recipe.Rarity,checked((byte)(recipe.Rarity+1))})
        {
            var pool=catalog.Candidates.Where(p=>p.Group==request.Group&&p.Rarity==grade).ToArray();
            if(pool.Length==0||advanced&&(recipe.OwnClassChance>0&&!pool.Any(Own)||recipe.OwnClassChance<10000&&!pool.Any(p=>!Own(p))))
                throw new InvalidDataException("Rune synthesis has an incomplete profession or grade candidate pool");
        }
        if(advanced){bool own=random.Next(10000)<recipe.OwnClassChance;candidates=candidates.Where(p=>Own(p)==own).ToArray();}
        var product=candidates[random.Next(candidates.Length)].Product;
        var now=DateTimeOffset.FromUnixTimeSeconds(time);
        var grant=LocalGiftSpecialRewards.Create(product,0,now,(uint)random.Next(1,999999999),
            random:n=>(ulong)random.NextInt64(checked((long)n)));
        var removed=c.Gameplay with {SpecialAssets=c.Gameplay.SpecialAssets with
            {Items=c.Gameplay.SpecialAssets.Items.Where(i=>inputs.All(input=>input.InstanceId!=i.InstanceId)).ToImmutableArray()}};
        var character=c with {Gameplay=LocalSpecialAssetsRules.PlanGrant(removed,[grant])};
        var result=character.Gameplay.SpecialAssets.Items.Single(i=>i.InstanceId==Guid.Empty);
        ImmutableArray<LocalAssetDebit> debits=ticket is null?[]:[new(ticket.InstanceId,1,ticket)];
        var assets=LocalAssetMutations.PlanChange(account,before,debits,[],
            new(Gold:ticket is null?-(long)recipe.Gold:0),nextCharacter:character,debitTime:now);
        return new(request,time,seed,character,assets,catalog,result.Slot,result.Template.TemplateId,upgraded){TownScene=townScene};
    }
    private static LocalItemAsset? RequireEntry(LocalCharacter character,LocalAssetsSnapshot assets,LocalRuneSynthesisCommand request,
        ILocalRuneSynthesisCatalog catalog,long time)
    {
        if(request.TicketTemplate==0)
        {
            if(request.TicketSlot!=0)throw new InvalidDataException("Rune synthesis ticket slot requires a template");
            catalog.RequireAccess(character,request.Group);
            return null;
        }
        var ticket=catalog.Ticket(request.TicketTemplate);
        if(ticket is null||ticket.Group!=request.Group||ticket.Template.TemplateId!=request.TicketTemplate
            ||ticket.Template.Kind!=LocalItemKind.Stackable||ticket.Template.FirstBagSlot!=65||ticket.Template.LastBagSlot!=120
            ||character.Level<ticket.Template.MinimumLevel||!LocalItemRules.PermitsJob(ticket.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Rune synthesis ticket does not match the requested group or character");
        catalog.RequirePortableAccess(character);
        var source=assets.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==request.TicketSlot);
        if(source is null||source.InstanceId==Guid.Empty||source.Count==0||!LocalItemQuickSlots.OpenInventory(source,assets)
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,ticket.Template)||!LocalItemRules.OrdinaryNew(source)
            ||LocalFixedExpirationPolicy.IsExpired(source,time)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(ticket.Template) is {} resourceExpiry&&resourceExpiry<=time)
            throw new InvalidDataException("Rune synthesis ticket source, quantity, lock, lifetime or resource changed");
        return source;
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRuneSynthesisPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Seed,plan.TownScene);
        if(expected.ResultSlot!=plan.ResultSlot||expected.ResultTemplate!=plan.ResultTemplate||expected.Upgraded!=plan.Upgraded
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Rune synthesis plan changes frozen inputs, cost or complete reward");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalAvatarDyeRules.RestoreDetails(plan.Character,account.Selected!),plan.Assets);
    }
}

public sealed class LocalRuneSynthesisExecutor(ILocalAssetsStore store,ILocalRuneSynthesisCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRuneSynthesisCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus status,string? reason=null,LocalRuneSynthesisReplay? replay=null)
            =>new("LocalRuneSynthesis",new LocalRuneSynthesisOutcome(status,account,assets,reason,replay));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalAvatarCompoundStatus.Rejected,"Rune synthesis requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=townScene is {} lobby?$"{lobby.Kind}:{lobby.TownIdentity}":$"town:{account.Selected!.Town}:{account.Selected.Area}";
            if(context.Snapshot.Get<LocalRuneSynthesisReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==account.Selected!.Id&&LocalRuneSynthesisRules.SameRequest(replay.Request,request)
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision&&replay.Scene==scene)
                return Reject(LocalAvatarCompoundStatus.Replay,replay:replay);
            if(request.NativeRequestIsNew==false)return Reject(LocalAvatarCompoundStatus.Rejected,"Old rune synthesis request has no current committed result");
            var plan=LocalRuneSynthesisRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),RandomNumberGenerator.GetInt32(int.MaxValue),townScene);
            var write=await store.PrepareRuneSynthesisAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var success=new CommandEffect("LocalRuneSynthesis",new LocalRuneSynthesisOutcome(LocalAvatarCompoundStatus.Used,next,proposed,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,proposed.Revision,proposed.AccountRevision,plan.ResultSlot,plan.ResultTemplate,plan.Upgraded){Scene=scene}));
                return new("LocalRuneSynthesis",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Rune synthesis exceeds native bounds");}
    }
}
