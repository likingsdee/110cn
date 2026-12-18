using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentAmalgamationTests
{
    internal static (PvfResourceProvider Provider,LocalRaidSourceRewardCatalog Catalog,LocalItemTemplate Film) FrozenOzmaResources()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        try
        {
            var raids=new LocalRaidResourceCatalog(provider);raids.Prepare();
            var stages=new LocalRaidStageCatalog(provider,raids);stages.Prepare();
            var catalog=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(provider,raids,stages,new(provider));catalog.Prepare();
            var film=catalog.GetBooster(490021380).RandomPools.SelectMany(pool=>pool.Entries)
                .Select(entry=>entry.Reward).First(reward=>reward.TemplateId==400170163).Template!;
            return(provider,catalog,film);
        }
        catch{provider.Dispose();throw;}
    }
    internal static Task OzmaFrozenGiftAcquisition()
    {
        var prepared=FrozenOzmaResources();using var provider=prepared.Provider;
        var catalog=prepared.Catalog;var film=prepared.Film;var expected=new LocalOzmaFilmVariants(1,2,3);
        var (account,assets)=AcquisitionState();var now=new DateTimeOffset(2026,11,20,0,0,0,TimeSpan.Zero);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([400170163]);
        Check.Equal(expected,gifts.Templates[400170163].OzmaFilmVariants);
        foreach(uint id in new uint[]{490021380,490022791})
        {
            var reward=catalog.GetBooster(id).RandomPools.SelectMany(pool=>pool.Entries)
                .Select(entry=>entry.Reward).First(reward=>reward.TemplateId==400170163);
            Check.True(expected==reward.Template!.OzmaFilmVariants,"Actual frozen raid booster omitted its source variants: "+id);
            var granted=LocalAssetMutations.PlanGrant(account,assets,LocalGiftBoxRules.Grant(reward.Template,1,now,123456));
            var item=LocalItemRules.All(granted).Single();Check.Equal((byte)1,item.Raw119[114]);
            Check.Bytes([0,0,0,0],item.Raw119.AsSpan(115,4).ToArray());
        }
        var ordinary=LocalAssetMutations.PlanGrant(account,assets,LocalGiftBoxRules.Grant(gifts.Templates[400170163],1,now,123456));
        Check.Equal((byte)1,LocalItemRules.All(ordinary).Single().Raw119[114]);
        // Persisted manifests predate this optional template capability. Claim
        // may decorate only the copy from this exact resource and source shape.
        foreach(byte selected in new byte[]{0,2,3})
        {
            var old=LocalGiftBoxRules.Grant(film with {OzmaFilmVariants=null},1,now,123456);
            old=old with {Raw119=old.Raw119.SetItem(114,selected)};
            var completion=new LocalRaidRewardCompletion(Guid.NewGuid(),7,0,1,1,1,new('A',64),new('B',64),"synthetic",new('C',64),now,
                [new(new(account.Account,account.Selected!.Id,0,100,0),1,0,true,new([old],new(),[490021380]))],"");
            completion=completion with {Manifest=LocalRaidRewardRules.Freeze(completion)};
            var saved=JsonSerializer.Deserialize<LocalRaidRewardCompletion>(JsonSerializer.Serialize(completion))!;
            LocalRaidRewardRules.Validate(saved);Check.Equal(completion.Manifest,saved.Manifest);
            var entitlement=new LocalRaidRewardEntitlement(saved.RaidId,account.Account,account.Selected.Id,[saved],[]);
            var claim=LocalRaidRewardRules.Claim(account,assets,entitlement,0,catalog);
            var item=LocalItemRules.All(claim.Assets).Single();Check.Equal(selected==0?(byte)1:selected,item.Raw119[114]);
            Check.Equal(expected,item.Template.OzmaFilmVariants);Check.Equal(old.Attributes,item.Attributes);
            Check.Equal(completion.Manifest,entitlement.Completions.Single().Manifest);
            Check.True(entitlement.Completions.Single().Members.Single().Reward.Grants.Single().Template.OzmaFilmVariants is null);
            Check.Equal(selected,entitlement.Completions.Single().Members.Single().Reward.Grants.Single().Raw119[114]);
            var repeated=LocalRaidRewardRules.Claim(account,claim.Assets,entitlement with {ClaimedPhases=[0]},0,catalog);
            Check.True(LocalItemRules.SameAssets(claim.Assets,repeated.Assets));
            if(selected==0)
            {
                var oldDefault=LocalRaidRewardRules.Claim(account,assets,entitlement,0);
                Check.Equal((byte)0,LocalItemRules.All(oldDefault.Assets).Single().Raw119[114]);
                var alreadyIssued=LocalRaidRewardRules.Claim(account,oldDefault.Assets,entitlement with {ClaimedPhases=[0]},0,catalog);
                Check.True(LocalItemRules.SameAssets(oldDefault.Assets,alreadyIssued.Assets));
                Check.True(LocalItemRules.All(alreadyIssued.Assets).Single().Template.OzmaFilmVariants is null);
            }
        }
        var frozen=LocalGiftBoxRules.Grant(film with {OzmaFilmVariants=null},1,now,123456);
        Check.Equal(frozen with {Template=film},catalog.PrepareClaimGrant(frozen));
        foreach(var changed in new[]{frozen with {Template=frozen.Template with {ResourceHash=new('F',64)}},
            frozen with {Template=frozen.Template with {MaximumDurability=(ushort)(film.MaximumDurability+1)}}})
            Check.Equal(changed,catalog.PrepareClaimGrant(changed));
        var selectedGrant=frozen with {Raw119=frozen.Raw119.SetItem(114,2)};
        Check.Bytes(selectedGrant.Raw119.ToArray(),catalog.PrepareClaimGrant(selectedGrant).Raw119.ToArray());
        return Task.CompletedTask;
    }
    private static Task OzmaGiftSourceGaps()
    {
        const string equipment="[equipment type]\n`[shoulder]` 17\n[sub type]\n0\n[minimum level]\n100\n[grade]\n106\n[rarity]\n4\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n";
        const string ability="[custom ability type]\n`random enchant`\n[custom ability count]\n1\n[fix custom ability]\n0 11\n";
        const string rules="[amalgamation item list]\n400170163 4 400170164 4\n[/amalgamation item list]\n";
        const string leaf="[parameter]\n[custom grade]\n`D`\n[/parameter]\n";
        var original=new Dictionary<string,string>
        {
            ["equipment/good.equ"]=equipment+ability,["equipment/bad.equ"]=equipment+ability.Replace("0 11","0 99"),
            ["equipment/plain.equ"]=equipment,["etc/equipmentupgradesystem.etc"]=rules,
            ["etc/customability/randomoptions.lst"]="11 `RandomOptions/a.lst`",
            ["etc/customability/randomoptions/a.lst"]="1 `a/one.etc` 2 `a/two.etc` 3 `a/three.etc`",
            ["etc/customability/randomoptions/a/one.etc"]=leaf,["etc/customability/randomoptions/a/two.etc"]=leaf,
            ["etc/customability/randomoptions/a/three.etc"]=leaf
        };
        LocalPvfGiftBoxCatalog Prepare(Dictionary<string,string> texts)
        {
            var source=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            { ["equipment"]=new Dictionary<long,string>{{400170163,"equipment/good.equ"},{400170164,"equipment/bad.equ"},{400170165,"equipment/plain.equ"}},
                ["stackable"]=new Dictionary<long,string>() });
            var gifts=new LocalPvfGiftBoxCatalog(source);gifts.Prepare([400170163,400170164,400170165]);return gifts;
        }
        var valid=Prepare(new(original));Check.Equal(new LocalOzmaFilmVariants(1,2,3),valid.Templates[400170163].OzmaFilmVariants);
        Check.True(valid.Templates[400170164].OzmaFilmVariants is null&&valid.Templates[400170165].OzmaFilmVariants is null);
        Check.Equal(0,valid.UnavailableReasons.Count);
        foreach(string? malformed in new string?[]{null,"",rules+rules,rules.Replace("400170164 4","400170163 4")})
        {
            var changed=new Dictionary<string,string>(original);
            if(malformed is null)changed.Remove("etc/equipmentupgradesystem.etc");else changed["etc/equipmentupgradesystem.etc"]=malformed;
            var fallback=Prepare(changed);Check.Equal(0,fallback.UnavailableReasons.Count);
            Check.True(fallback.Templates[400170163].OzmaFilmVariants is null);
            Check.Equal(valid.Templates[400170163] with {OzmaFilmVariants=null},fallback.Templates[400170163]);
            Check.Equal(valid.Templates[400170165],fallback.Templates[400170165]);
        }
        Check.Equal(new LocalOzmaFilmVariants(1,2,3),valid.Templates[400170163].OzmaFilmVariants);
        return Task.CompletedTask;
    }
}

// Only the draw envelope is synthetic; the grant template and claim decorator
// come from the actual normal Ozma booster of this provider instance.
internal sealed class FrozenOzmaRewardCatalog(StageProgram program,LocalRaidSourceRewardCatalog actual,
    LocalItemTemplate film,bool legacy):ILocalRaidSourceRewardCatalog
{
    public LocalRaidRewardSource Get(byte type)=>new(type,program.Source,new('E',64),
        new("synthetic explicit policy","synthetic source evidence",1,2,6,DayOfWeek.Saturday,true,false),
        [new(0,1,LocalRaidRewardCountScope.Cumulative,[],[],
            [new("synthetic film",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"squad_item",-1,1,490021380,[],"synthetic")])],"synthetic evidence")],null)
        {Retry=new(501,1)};
    public LocalGiftBoxDefinition GetBooster(uint id)=>actual.GetBooster(490021380) with
        {RandomPools=[new(1,[new(1,new(film.TemplateId,1,legacy?film with {OzmaFilmVariants=null}:film))])]};
    public LocalAssetGrant PrepareClaimGrant(LocalAssetGrant grant)=>legacy?grant:actual.PrepareClaimGrant(grant);
}
