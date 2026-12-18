using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBattlePassExperienceItemDefinition(LocalItemTemplate Template,int Amount,ImmutableArray<string> Places);
public interface ILocalBattlePassExperienceItemCatalog { LocalBattlePassExperienceItemDefinition? GetBattlePassExperienceItem(uint id); }
public sealed record LocalBattlePassExperienceItemCommand(ushort Sequence,ushort Slot,byte List,uint Reserved=0,uint Action=245,uint Argument0=0,uint Argument1=0):SessionCommand;
public sealed record LocalBattlePassExperienceItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalBattlePassExperienceItemCommand Request,
    LocalBattlePassExperienceItemDefinition Definition,LocalBattlePassDefinition Season,ILocalTownRoutes Towns,long UsedAt)
{
    public ILocalBattlePassExperienceItemCatalog? Catalog {get;init;}
    public LocalChannelTownScene? TownScene {get;init;}
}
public enum LocalBattlePassExperienceItemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalBattlePassExperienceItemReplay(string Scene,LocalBattlePassExperienceItemCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalBattlePassExperienceItemOutcome(LocalBattlePassExperienceItemStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    bool Apply=false,string? Reason=null,LocalBattlePassExperienceItemReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalBattlePassExperienceItemRules
{
    public static LocalBattlePassExperienceItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassExperienceItemCommand request,
        LocalBattlePassExperienceItemDefinition definition,LocalBattlePassDefinition season,ILocalTownRoutes towns,long now,
        LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        var c=account.Selected!;var template=definition.Template;
        var placeCharacter=townScene?.TownCharacter(account)??c;
        string place=(townScene is null?towns.IsRoom(c.Town,c.Area):townScene.IsSeriaRoom)?"seria room":"village";
        if(!LocalChannelTownScene.ReadyTown(account,townScene)||now<=0||request.List!=0||request.Action!=245||request.Reserved!=0
            ||request.Argument0!=0||request.Argument1!=0||definition.Amount<=0
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120
            ||c.Level<template.MinimumLevel||(c.Job<16?(template.UsableJobs&(1<<c.Job))==0:c.Job!=16||template.UsableJobs!=ushort.MaxValue)
            ||!towns.AllowsPosition(placeCharacter,LocalTownRules.Point(placeCharacter))||definition.Places.IsDefaultOrEmpty
            ||definition.Places.Any(p=>p is not ("village" or "seria room" or "dont use assult"))
            ||!definition.Places.Contains(place))
            throw new InvalidDataException("Battle Pass experience item source action or town qualification is invalid");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.Slot)
            ??throw new InvalidDataException("Battle Pass experience item source slot is empty");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.InstanceId==Guid.Empty||source.Count==0
            ||source.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalItemRules.OrdinaryNew(source)
            ||LocalFixedExpirationPolicy.IsExpired(source,now/1000)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} end&&end<=now/1000)
            throw new InvalidDataException("Battle Pass experience item source is locked expired or differs from its frozen resource");
        season.Schedule.RequireActive(DateTimeOffset.FromUnixTimeMilliseconds(now));
        var state=LocalBattlePassMissionRules.AddExperience(before.Premium.BattlePass,season,definition.Amount);
        var receipt=new LocalRewardReceipt($"battle-pass-experience:{source.InstanceId:N}:{checked(before.Revision+1)}",
            System.Text.Json.JsonSerializer.Serialize(new{Version=1,Request=request,Source=source.InstanceId,Template=template.TemplateId,template.ResourceHash,definition.Amount,Season=season.ResourceHash,UsedAt=now}),
            System.Text.Json.JsonSerializer.Serialize(new{state.Level,state.Experience}));
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),receipt)
            with {Premium=before.Premium with {BattlePass=state}};
        return new(c,next,request,definition,season,towns,now){TownScene=townScene};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassExperienceItemPlan plan)
    {
        var definition=plan.Catalog?.GetBattlePassExperienceItem(plan.Definition.Template.TemplateId)
            ??throw new InvalidDataException("Battle Pass experience item proof lacks its frozen resource catalog");
        if(definition.Amount!=plan.Definition.Amount||!definition.Places.SequenceEqual(plan.Definition.Places)
            ||!LocalItemRules.SameBoxSourceTemplate(definition.Template,plan.Definition.Template))
            throw new InvalidDataException("Battle Pass experience item proof changes its frozen action source");
        var expected=Plan(account,before,plan.Request,definition,plan.Season,plan.Towns,plan.UsedAt,plan.TownScene);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets))
            throw new InvalidDataException("Battle Pass experience item proof changes unrelated assets");
    }
}
