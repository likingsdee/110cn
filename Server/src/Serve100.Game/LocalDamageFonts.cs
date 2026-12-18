using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDamageFontState(ImmutableArray<uint> Owned,uint Selected=1)
{
    public bool OwnsSirocoCutIn {get;init;}
    public bool OwnsSirocoPartyFrame {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool OwnsOzmaPartyFrame {get;init;}
    public uint SelectedCutIn {get;init;}=30000;
    public uint AdditionalCutIn {get;init;}
    public uint SelectedRequestFrame {get;init;}=50000;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint SelectedBuffFont {get;init;}
    public static LocalDamageFontState Empty {get;}=new([],1);
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDamageFontState? DamageFonts {get;init;}
}
public sealed record LocalDamageFontDefinition(LocalItemTemplate Template,uint Skin,ImmutableArray<string> Places)
{
    public bool VerifiedClient110DamageFont {get;init;}
}
public interface ILocalDamageFontCatalog { LocalDamageFontDefinition? Get(uint source); }
public interface ILocalDamageFontStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareDamageFontAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDamageFontPlan plan,CancellationToken token);
}
public sealed record LocalDamageFontUseCommand(ushort Sequence,ushort Slot,byte List=0,uint Reserved=0,uint Action=203,uint Argument0=0,uint Argument1=0):SessionCommand;
public enum LocalSkinSelectionKind { DamageFont,SkillCutIn,PartyFrame,BuffDamageFont }
public sealed record LocalDamageFontSelectCommand(ushort Sequence,uint Skin,LocalSkinSelectionKind Kind=LocalSkinSelectionKind.DamageFont,uint Additional=0):SessionCommand;
public sealed record LocalDamageFontPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,long UsedAt,
    LocalDamageFontUseCommand? UseRequest=null,LocalDamageFontSelectCommand? SelectRequest=null,
    ILocalDamageFontCatalog? Catalog=null,ILocalTownRoutes? Towns=null)
{
    public LocalChannelTownScene? TownScene {get;init;}
    public bool SpecialLobbySync {get;init;}
    public uint GrantedSkin {get;init;}
}
public enum LocalDamageFontStatus { Used,Selected,Unchanged,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalDamageFontOutcome(LocalDamageFontStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public uint GrantedSkin {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result is LocalDamageFontStatus.Used or LocalDamageFontStatus.Selected&&Assets is not null?[Account,Assets]:[];
}
public static class LocalDamageFontRules
{
    public const uint SirocoCutIn=430000157,SirocoPartyFrame=440000001,OzmaPartyFrame=50008;
    public const uint DefaultSkillCutIn=30000,DefaultPartyFrame=20000,DefaultRequestFrame=50000,DefaultBuffDamageFont=99999999;
    private static bool ValidCutIn(LocalDamageFontState state,uint id)=>id==DefaultSkillCutIn||id==SirocoCutIn&&state.OwnsSirocoCutIn;
    private static bool ValidRequestFrame(LocalDamageFontState state,uint id)
        =>id==DefaultRequestFrame||id==SirocoPartyFrame&&state.OwnsSirocoPartyFrame||id==OzmaPartyFrame&&state.OwnsOzmaPartyFrame;
    private static bool ValidBuffFont(LocalDamageFontState state,uint id)=>id is 0 or 1 or DefaultBuffDamageFont||state.Owned.Contains(id);
    public static bool SupportedSkin(uint skin)=>skin is >=2 and <uint.MaxValue;
    public static bool Client110VoucherSkin(uint skin)=>SupportedSkin(skin)&&skin<=int.MaxValue
        &&skin is not (SirocoCutIn or SirocoPartyFrame or OzmaPartyFrame);
    public static uint SourceSkin(uint source)=>source switch {490708638=>400000035,490708639=>400000036,490709232=>400000038,490018228=>SirocoPartyFrame,490020090=>SirocoCutIn,490021214=>OzmaPartyFrame,_=>0};
    public static LocalDamageFontState State(LocalGameplayProfile profile)
    {var state=profile.DamageFonts??LocalDamageFontState.Empty;ValidateState(state);return state;}
    public static void ValidateState(LocalDamageFontState state)
    {
        if(!ValidCutIn(state,state.SelectedCutIn)||state.AdditionalCutIn!=0&&(!ValidCutIn(state,state.AdditionalCutIn)||state.SelectedCutIn==state.AdditionalCutIn)
            ||!ValidRequestFrame(state,state.SelectedRequestFrame)
            ||!ValidBuffFont(state,state.SelectedBuffFont)
            ||state.Owned.IsDefault||state.Owned.Length>256||state.Owned.Any(id=>!SupportedSkin(id))
            ||state.Owned.Distinct().Count()!=state.Owned.Length||!state.Owned.SequenceEqual(state.Owned.Order())
            ||state.Selected!=1&&!state.Owned.Contains(state.Selected))
            throw new InvalidDataException("Saved damage-font ownership or selection is invalid");
    }
    public static bool Same(LocalDamageFontState? left,LocalDamageFontState? right)
    {
        var a=left??LocalDamageFontState.Empty;var b=right??LocalDamageFontState.Empty;
        ValidateState(a);ValidateState(b);return a.Selected==b.Selected&&a.Owned.SequenceEqual(b.Owned)
            &&a.OwnsSirocoCutIn==b.OwnsSirocoCutIn&&a.OwnsSirocoPartyFrame==b.OwnsSirocoPartyFrame&&a.OwnsOzmaPartyFrame==b.OwnsOzmaPartyFrame
            &&a.SelectedCutIn==b.SelectedCutIn&&a.AdditionalCutIn==b.AdditionalCutIn&&a.SelectedRequestFrame==b.SelectedRequestFrame
            &&a.SelectedBuffFont==b.SelectedBuffFont;
    }
    private static LocalCharacter Character(LocalAccountSnapshot account,LocalAssetsSnapshot before,long now,
        LocalChannelTownScene? townScene=null,bool specialLobbySync=false)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        var c=account.Selected!;_=State(c.Gameplay);
        bool ready=LocalChannelTownScene.ReadyTown(account,townScene)||specialLobbySync&&account.Phase==LocalEntryPhase.Selected;
        if(!ready||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException("Damage fonts require a living ready-town character");
        return c;
    }
    public static LocalDamageFontPlan Use(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDamageFontUseCommand request,
        ILocalDamageFontCatalog catalog,ILocalTownRoutes towns,long now,LocalChannelTownScene? townScene=null)
    {
        var c=Character(account,before,now,townScene);
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.Slot)
            ??throw new InvalidDataException("Damage-font source is absent");
        var definition=catalog.Get(source.Template.TemplateId)??throw new InvalidDataException("Damage-font source resource is unavailable");
        var template=definition.Template;var state=State(c.Gameplay);
        uint fixedSkin=SourceSkin(template.TemplateId);
        bool verifiedClient110=definition.VerifiedClient110DamageFont&&fixedSkin==0&&Client110VoucherSkin(definition.Skin);
        long? itemExpiry=verifiedClient110?LocalFixedExpirationPolicy.EffectiveExpiry(source):source.Attributes.ExpiresAt;
        long? resourceExpiry=verifiedClient110?LocalFixedExpirationPolicy.EffectiveResourceExpiration(template):template.ResourceExpiration;
        var placeCharacter=townScene?.TownCharacter(account)??c;
        string place=(townScene is null?towns.IsRoom(c.Town,c.Area):townScene.IsSeriaRoom)?"seria room":"village";
        if(request.List!=0||request.Reserved!=0||request.Action!=203||request.Argument0!=0||request.Argument1!=0
            ||!verifiedClient110&&(fixedSkin!=definition.Skin||fixedSkin==0)||state.Owned.Contains(definition.Skin)
            ||definition.Skin==SirocoCutIn&&state.OwnsSirocoCutIn||definition.Skin==SirocoPartyFrame&&state.OwnsSirocoPartyFrame||definition.Skin==OzmaPartyFrame&&state.OwnsOzmaPartyFrame
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked||!source.Detail.IsEmpty||!LocalItemRules.OrdinaryNew(source)
            ||itemExpiry is {} expiry&&expiry<=now||resourceExpiry is {} end&&end<=now
            ||c.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,c.Job)
            ||!towns.AllowsPosition(placeCharacter,LocalTownRules.Point(placeCharacter))||definition.Places.IsDefaultOrEmpty
            ||definition.Places.Any(p=>p is not ("village" or "seria room" or "dont use assult"))
            ||!definition.Places.Contains(place))
            throw new InvalidDataException("Damage-font source is already owned locked expired or not qualified");
        var unlocked=definition.Skin switch
        {
            SirocoCutIn=>state with {OwnsSirocoCutIn=true},
            SirocoPartyFrame=>state with {OwnsSirocoPartyFrame=true},
            OzmaPartyFrame=>state with {OwnsOzmaPartyFrame=true},
            _=>state with {Owned=state.Owned.Add(definition.Skin).Order().ToImmutableArray()}
        };
        var changed=c with {Gameplay=c.Gameplay with {DamageFonts=unlocked}};
        var assets=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),
            nextCharacter:changed,debitTime:DateTimeOffset.FromUnixTimeSeconds(now));
        return new(changed,assets,now,UseRequest:request,Catalog:catalog,Towns:towns)
            {TownScene=townScene,GrantedSkin=definition.Skin};
    }
    public static LocalDamageFontPlan Select(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDamageFontSelectCommand request,long now,
        LocalChannelTownScene? townScene=null,bool specialLobbySync=false)
    {
        var c=Character(account,before,now,townScene,specialLobbySync);var state=State(c.Gameplay);
        LocalDamageFontState selected=request.Kind switch
        {
            LocalSkinSelectionKind.DamageFont when request.Additional==0&&(request.Skin==1||state.Owned.Contains(request.Skin))
                =>state with {Selected=request.Skin},
            LocalSkinSelectionKind.BuffDamageFont when request.Additional==0&&(request.Skin is 1 or DefaultBuffDamageFont||state.Owned.Contains(request.Skin))
                =>state with {SelectedBuffFont=request.Skin},
            LocalSkinSelectionKind.SkillCutIn when ValidCutIn(state,request.Skin)
                &&(request.Additional==0||request.Additional!=request.Skin&&ValidCutIn(state,request.Additional))
                =>state with {SelectedCutIn=request.Skin,AdditionalCutIn=request.Additional},
            LocalSkinSelectionKind.PartyFrame when request.Skin==DefaultPartyFrame&&request.Additional==0
                =>state with {SelectedRequestFrame=DefaultRequestFrame},
            LocalSkinSelectionKind.PartyFrame when (request.Skin==DefaultPartyFrame&&request.Additional!=0||request.Additional is 0 or DefaultPartyFrame)
                &&(request.Skin==DefaultPartyFrame?request.Additional:request.Skin) is var frame
                &&ValidRequestFrame(state,frame)
                =>state with {SelectedRequestFrame=frame},
            _=>throw new InvalidDataException("The selected skins are not available for this character and category")
        };
        bool unchanged=Same(state,selected);
        if(specialLobbySync&&townScene is null&&!unchanged)
            throw new InvalidDataException("Skin change requires a placed town scene");
        return new(unchanged?c:c with {Gameplay=c.Gameplay with {DamageFonts=selected}},before,now,SelectRequest:request)
            {TownScene=townScene,SpecialLobbySync=specialLobbySync};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDamageFontPlan plan)
    {
        LocalDamageFontPlan expected;
        if(plan.UseRequest is {} use&&plan.SelectRequest is null&&plan.Catalog is {} catalog&&plan.Towns is {} towns&&!plan.SpecialLobbySync)
            expected=Use(account,before,use,catalog,towns,plan.UsedAt,plan.TownScene);
        else if(plan.SelectRequest is {} select&&plan.UseRequest is null&&plan.Catalog is null&&plan.Towns is null)
            expected=Select(account,before,select,plan.UsedAt,plan.TownScene,plan.SpecialLobbySync);
        else throw new InvalidDataException("Damage-font proof has no exact operation");
        if(expected.GrantedSkin!=plan.GrantedSkin||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Damage-font proof changes unrelated character or asset facts");
    }
}
public sealed class LocalDamageFontExecutor(ILocalAssetsStore assetsStore,ILocalDamageFontStore store,ILocalDamageFontCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalDamageFontUseCommand or LocalDamageFontSelectCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalDamageFontStatus status,string? reason=null)=>new("LocalDamageFont",new LocalDamageFontOutcome(status,account,before,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalDamageFontStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        bool specialLobbySync=townScene is null&&command is LocalDamageFontSelectCommand
            &&LocalSpecialChannelRules.CanProjectAssets(account,context.Snapshot.Get<LocalChannelState>())
            &&(run is null||!run.Current(account)||run.Phase==LocalDungeonPhase.Idle)
            &&recovery?.Current(account)!=true;
        if(!specialLobbySync&&(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalAssetsRules.CanMove(account,run,recovery,townScene)))
            return Reject(LocalDamageFontStatus.Rejected,"Damage fonts require the current ready-town owner");
        try
        {
            before=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))();
            var plan=command is LocalDamageFontUseCommand use?LocalDamageFontRules.Use(account,before,use,catalog,towns,now,townScene)
                :LocalDamageFontRules.Select(account,before,(LocalDamageFontSelectCommand)command,now,townScene,specialLobbySync);
            var write=await store.PrepareDamageFontAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                bool same=LocalDamageFontRules.Same(account.Selected!.Gameplay.DamageFonts,plan.Character.Gameplay.DamageFonts);
                var outcome=new LocalDamageFontOutcome(command is LocalDamageFontUseCommand?LocalDamageFontStatus.Used
                    :same?LocalDamageFontStatus.Unchanged:LocalDamageFontStatus.Selected,write.ProposedAccount,write.ProposedAssets)
                {
                    GrantedSkin=plan.GrantedSkin
                };
                return new("LocalDamageFont",Prepared:new LocalDungeonPreparedEffect(write,new("LocalDamageFont",outcome),Reject(LocalDamageFontStatus.PersistenceFailure,"Damage-font transaction rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalDamageFontStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalDamageFontStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalDamageFontStatus.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalDamageFontStatus.Rejected,"Damage-font values exceed supported bounds");}
    }
}
