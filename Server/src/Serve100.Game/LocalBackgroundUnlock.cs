using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBackgroundSource(LocalItemTemplate Template,byte Group,ushort Id,ImmutableArray<string> Places);
public interface ILocalBackgroundCatalog
{
    bool Contains(byte group,ushort id);
    LocalBackgroundSource? GetSource(uint id);
}
public sealed record LocalBackgroundUnlockCommand(ushort Sequence,ushort Slot,byte List,uint Reserved=0,uint Action=242,uint Argument0=0,uint Argument1=0):SessionCommand;
public sealed record LocalBackgroundSelectCommand(ushort Sequence,byte Group,ushort Id):SessionCommand;
public sealed record LocalBackgroundUnlockPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalBackgroundUnlockCommand Request,
    ILocalBackgroundCatalog Catalog,ILocalTownRoutes Towns,long UsedAt);
public interface ILocalBackgroundStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareBackgroundUnlockAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBackgroundUnlockPlan plan,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareBackgroundSelectionAsync(LocalAccountSnapshot account,byte group,ushort id,ILocalBackgroundCatalog catalog,CancellationToken token);
}
public static partial class LocalBackgroundRules
{
    public static void ValidateCatalogState(LocalBackgroundState state,ILocalBackgroundCatalog catalog)
    {
        ValidateState(state);
        if(!catalog.Contains(state.SelectedGroup,state.SelectedId)||state.Owned.Any(row=>!catalog.Contains(row.Group,row.Id)))
            throw new InvalidDataException("Saved background is absent from the complete client catalog");
    }
    public static LocalBackgroundState Select(LocalAccountSnapshot account,byte group,ushort id,ILocalBackgroundCatalog catalog)
    {
        ValidateCatalogState(account.Backgrounds,catalog);
        if(account.Phase!=LocalEntryPhase.CharacterList||account.Selected is not null||!catalog.Contains(group,id)
            ||group==1&&!account.Backgrounds.Owned.Any(row=>row.Group==group&&row.Id==id))
            throw new InvalidDataException("Background selection requires the current roster and an owned catalog entry");
        return account.Backgrounds with {SelectedGroup=group,SelectedId=id};
    }
    public static LocalBackgroundUnlockPlan PlanUnlock(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBackgroundUnlockCommand request,
        ILocalBackgroundCatalog catalog,ILocalTownRoutes towns,long now)
    {
        LocalAssetsRules.Validate(before,account);ValidateCatalogState(account.Backgrounds,catalog);
        var character=account.Selected!;
        if(account.Phase!=LocalEntryPhase.TownReady||request.List!=0||request.Reserved!=0||request.Action!=242||request.Argument0!=0||request.Argument1!=0||now<=0
            ||!towns.AllowsPosition(character,LocalTownRules.Point(character)))throw new InvalidDataException("Background source requires its exact ready-town action242 request");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.Slot)
            ??throw new InvalidDataException("Background token source slot is empty");
        var definition=catalog.GetSource(source.Template.TemplateId)??throw new InvalidDataException("Background token source is not prepared");
        if(definition.Group!=1||!catalog.Contains(definition.Group,definition.Id)||definition.Places.IsDefaultOrEmpty
            ||definition.Places.Any(place=>place is not("village" or "seria room" or "dont use assult"))
            ||!definition.Places.Any(place=>place is "village" or "seria room")
            ||!LocalItemRules.ValidTemplate(definition.Template)||definition.Template.Kind!=LocalItemKind.Stackable
            ||definition.Template.FirstBagSlot!=65||definition.Template.LastBagSlot!=120
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Template)||source.InstanceId==Guid.Empty||source.Count==0
            ||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||!LocalItemQuickSlots.OpenInventory(source,before)
            ||LocalFixedExpirationPolicy.EffectiveExpiry(source) is {} expiry&&expiry<=now/1000
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(definition.Template) is {} end&&end<=now/1000
            ||character.Level<definition.Template.MinimumLevel||(character.Job<16?(definition.Template.UsableJobs&(1<<character.Job))==0:character.Job!=16||definition.Template.UsableJobs!=ushort.MaxValue)
            ||before.Backgrounds.Owned.Any(row=>row.Group==definition.Group&&row.Id==definition.Id))
            throw new InvalidDataException("Background token is locked expired already unlocked or differs from its complete source");
        var owned=before.Backgrounds.Owned.Add(new(definition.Group,definition.Id,0)).OrderBy(row=>row.Id).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new()) with {Backgrounds=before.Backgrounds with {Owned=owned}};
        return new(character,next,request,catalog,towns,now);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBackgroundUnlockPlan plan)
    {
        var expected=PlanUnlock(account,before,plan.Request,plan.Catalog,plan.Towns,plan.UsedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!Same(expected.Assets.Backgrounds,plan.Assets.Backgrounds)
            ||!LocalAssetsRules.SameAccountFacts(account with{Selected=expected.Character},account with{Selected=plan.Character}))
            throw new InvalidDataException("Background source proof changes unrelated account or character assets");
    }
}
