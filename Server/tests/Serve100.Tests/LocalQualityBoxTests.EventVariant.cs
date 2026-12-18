using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalQualityBoxTests
{
    private const uint EventVariantId=490709514;
    private const string EventVariantHash="E7EE6E553E8371125AC9E40FDD6C575317DECCB56A1B250304EE1948F3CFABEA";
    // Frozen semantic vector of stackable/cash/chn_490709514.stk; the hash is
    // independently checked against the actual archive in ActualEventVariant.
    private const string EventVariantText="""
        [name]
        `<13::chn_name_490709514>`
        [explain]
        `<13::chn_explain_490709514>`
        [flavor text]
        `<13::chn_flavor_text_490709514>`
        [grade]
        1
        [rarity]
        3
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        1
        [icon]
        `Item/stackable/consumption_event.img` 104
        [field image]
        `Item/FieldImage.img` 22
        [stackable type]
        `[etc]` 0
        [move wav]
        `SCRAP_TOUCH`
        [expiration date]
        `2030-01-13 06:00:00`
        [action type]
        `[fixed probability kaleido]` 80 99
        [/action type]
        [unused rarity]
        7
        [/unused rarity]
        [check usable itemlevel]
        1 100
        [action usable place]
        `[seria room]` `[village]` `[dont use assult]`
        [/action usable place]
        [usable equip type]
        `[weapon]` `[coat]` `[pants]` `[shoulder]` `[waist]` `[shoes]` `[amulet]` `[ring]` `[wrist]` `[support]` `[magic stone]` `[earring]`
        [/usable equip type]
        """;
    private static Task EventVariantSource()
    {
        Check.True(LocalQualityBoxCatalog.SourceIds.Contains(EventVariantId));
        var parsed=LocalQualityBoxCatalog.ParseSource(EventVariantId,EventVariantText,EventVariantHash);
        Check.Equal(EventVariantId,parsed.TemplateId);Check.Equal(EventVariantHash,parsed.ResourceHash);
        Check.Equal(1894485600L,parsed.ResourceExpiration!.Value);Check.True(parsed.PvfGiftItem);
        foreach(string bad in new[]{EventVariantText.Replace("80 99","1 100",StringComparison.Ordinal),
            EventVariantText.Replace("[unused rarity]\n7","[unused rarity]\n6",StringComparison.Ordinal),
            EventVariantText.Replace("1 100","1 101",StringComparison.Ordinal),
            EventVariantText.Replace("`[earring]`","`[title]`",StringComparison.Ordinal),
            EventVariantText.Replace("`[dont use assult]`","`[dungeon]`",StringComparison.Ordinal),
            EventVariantText.Replace("2030-01-13","2030-01-14",StringComparison.Ordinal),
            EventVariantText+"\n[cool time]\n5000\n"})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(EventVariantId,bad,EventVariantHash));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(EventVariantId,EventVariantText,Hash));
        return Task.CompletedTask;
    }
    private sealed class EventVariantCatalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Equipment=new(1001,LocalItemKind.Equipment,9,64,14,1,100,100,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate Material=new(EventVariantId,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,EventVariantHash)
            {PvfGiftItem=true,ResourceExpiration=1894485600};
        public LocalQualityBoxTargetFacts? Facts=new(Hash,4,0,0);
        public LocalItemTemplate? Source(uint id)=>id==Material.TemplateId?Material:null;
        public LocalItemTemplate? Target(uint id)=>id==Equipment.TemplateId?Equipment:null;
        public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>id==Equipment.TemplateId?Facts:null;
    }
    private static Task EventVariantRules()
    {
        var c=new EventVariantCatalog();var now=DateTimeOffset.FromUnixTimeSeconds(1700000000);
        (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Inputs()=>PlanningInputs(100,
            LocalGiftBoxRules.Grant(c.Equipment,1,now,8123),LocalGiftBoxRules.Grant(c.Material,3,now));
        LocalQualityBoxCommand RequestOf(LocalAssetsSnapshot before)=>new(500,Target(before).Slot,1001,Item(before,EventVariantId).Slot,0);
        foreach(byte level in new byte[]{1,100})
        {
            c.Equipment=c.Equipment with {MinimumLevel=level};var(account,before)=Inputs();
            var plan=LocalQualityBoxRules.Plan(account,before,RequestOf(before),c,now.ToUnixTimeSeconds(),12345);
            LocalQualityBoxRules.ValidatePlan(account,before,plan);
            Check.Equal(LocalQualityBoxRules.TopSeed,Target(plan.Assets).Attributes.QualitySeed);
            Check.Equal(Target(before).InstanceId,Target(plan.Assets).InstanceId);Check.Equal(2u,Item(plan.Assets,EventVariantId).Count);
        }
        c.Equipment=c.Equipment with {MinimumLevel=100};var(a,assets)=Inputs();var request=RequestOf(assets);
        foreach(var facts in new LocalQualityBoxTargetFacts?[]{null,new(Hash,7,0,0),new(new string('B',64),4,0,0)})
        {
            c.Facts=facts;Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(a,assets,request,c,now.ToUnixTimeSeconds(),12345));
        }
        c.Facts=new(Hash,4,0,0);
        foreach(var gear in new[]{c.Equipment with {MinimumLevel=101},c.Equipment with {WornSlot=13},c.Equipment with {WornSlot=24}})
        {
            var original=c.Equipment;c.Equipment=gear;var(account,before)=Inputs();
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,RequestOf(before),c,now.ToUnixTimeSeconds(),12345));
            c.Equipment=original;
        }
        foreach(var bad in new[]{request with {Mode=1},request with {Opcode=1733,TargetTemplate=0},request with {Opcode=1826,TargetTemplate=0}})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(a,assets,bad,c,now.ToUnixTimeSeconds(),12345));
        Check.Equal(3u,Item(assets,EventVariantId).Count);Check.Equal(8123u,Target(assets).Attributes.QualitySeed);
        return Task.CompletedTask;
    }
    private static Task ActualEventVariant()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([100270666]);var catalog=new LocalQualityBoxCatalog(pvf);
        Check.Equal(1,catalog.Prepare([100270666],items));var source=catalog.Source(EventVariantId);
        Check.True(source is not null);Check.Equal(EventVariantHash,source!.ResourceHash);
        var administrative=LocalPvfItemTemplates.ParseGm(EventVariantId,false,EventVariantText,EventVariantHash);
        Check.Equal(administrative!,source);
        var now=DateTimeOffset.FromUnixTimeSeconds(1700000000);var target=catalog.Target(100270666)!;
        var(account,before)=PlanningInputs(100,LocalGiftBoxRules.Grant(target,1,now,8123),LocalGiftBoxRules.Grant(source,4,now));
        var rows=LocalItemRules.All(before);var request=new LocalQualityBoxCommand(500,rows.Single(x=>x.Template.TemplateId==target.TemplateId).Slot,
            target.TemplateId,rows.Single(x=>x.Template.TemplateId==EventVariantId).Slot,0);
        var plan=LocalQualityBoxRules.Plan(account,before,request,catalog,now.ToUnixTimeSeconds(),12345);
        LocalQualityBoxRules.ValidatePlan(account,before,plan);Check.Equal(3u,plan.Result.Remaining);
        Check.Equal(LocalQualityBoxRules.TopSeed,Item(plan.Assets,target.TemplateId).Attributes.QualitySeed);
        return Task.CompletedTask;
    }
}
