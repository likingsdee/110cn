using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string AsuraCampaign="110cn-asura-gift/v1";
    internal sealed record AsuraBlueprint(long Created,string PvfSha256,string ProfileSha256,string SidecarSha256,
        LocalCharacterStats Stats,string ResourceHash,LocalGameplayProfile Gameplay,LocalItemAsset[] Equipment,string[] Description);
    // Explicit test-server gift policy, not a claim that these rewards came from ordinary gameplay.
    private static readonly (uint Id,uint Fusion,ushort[] Options)[] AsuraEquipment=
    [
        (101001075,101001067,[]),
        (100090827,100090787,[50135,50133,40017,40026]),
        (100190750,100190710,[50213,50215,40017,40026]),
        (100140804,100140767,[50011,44012,40017,40026]),
        (100240752,100240713,[50085,50087,50088,50089]),
        (100290786,100290750,[]),
        (100313427,100313462,[]),
        (100301703,100301751,[50172,50173,40017,40026]),
        (100323297,100323346,[50109,50113,50114,40026]),
        (100345839,100345889,[48006,48009,48005,40026]),
        (100353982,100354029,[50253,48006,48009,48005]),
        (100390894,100390941,[50259,48006,48009,48005]),
        (400330540,0,[])
    ];
    private static AsuraBlueprint BuildAsuraBlueprint(string pvf,string clientProfile,long created)
    {
        string pvfHash=AsuraFileHash(pvf);
        using var resources=new PvfResourceProvider(pvf,clientProfile,sourceSha256:pvfHash,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var templates=new LocalCharacterTemplates(resources);templates.Prepare();
        var progression=new LocalProgressionCatalog(resources);progression.Prepare([0]);
        var skills=new LocalSkillCatalog(resources);skills.Prepare([0]);
        var initial=templates.Get(0)??throw new InvalidDataException("Swordman is absent from this PVF");
        var stats=progression.Growth(0,110,0x34,initial.Stats);
        var now=DateTimeOffset.FromUnixTimeSeconds(created);
        var profile=LocalGameplayInitialization.Initialize(0,stats,LocalGameplayProfile.Empty,skills,progression,now);
        // The matching skill catalog uses 6413 for awakening discounts and final-stage availability.
        // Only those explicit advancement facts are granted; unrelated story quests are untouched.
        profile=profile with {Quests=profile.Quests with {Cleared=profile.Quests.Cleared.Add(6413,1)},
            Progression=profile.Progression with {Experience=(ulong)progression.ThresholdForNext(109),
                Sp=checked((ushort)Enumerable.Range(1,110).Sum(l=>progression.SkillPointsAtLevel((byte)l))),
                Tp=checked((ushort)Enumerable.Range(1,110).Sum(l=>progression.TraitPointsAtLevel((byte)l)))}};
        profile=LocalSkillsRules.Advance(0,110,profile,0x34,skills);
        // Buy through the actual skill rules, including per-rank costs, prerequisite checks and caps.
        // Keep unspent points when the remaining ranks do not fit; never fabricate an SP/TP balance.
        ushort[] priority=[12,47,51,53,55,92,230,241,234,243,88,50,32,21,22,62,57,74,99,100,176,186,20];
        var skillList=LocalGameplayResourceText.List(resources.ReadText("skill/skilllist.lst",resources.BudgetPolicy.MaxListBytes),"skill");
        var definitions=LocalGameplayResourceText.List(resources.ReadText(skillList[0],resources.BudgetPolicy.MaxListBytes),"skill")
            .Keys.Where(id=>id>0&&id<=ushort.MaxValue).Select(id=>skills.Get(0,(ushort)id)).OfType<LocalSkillDefinition>()
            .Where(d=>d.Cap(110,0x34)>0&&d.Available(profile)&&!d.GuildSkill&&!d.ExpertSkill).ToArray();
        // 95/100 passives and actives are selected from the target branch's real cap table.
        var high=definitions.Where(d=>d.RequiredLevel>=95).OrderBy(d=>d.Active).ThenByDescending(d=>d.RequiredLevel).Select(d=>d.Id);
        foreach(ushort id in high.Concat(priority).Distinct())Buy(id);
        foreach(ushort id in new ushort[]{211,210,216,212,213,229,214,274,275,140})Buy(id);
        // Useful active shortcuts are explicit; every other learned skill remains in the valid unbound range.
        ushort[] bar=[50,32,21,22,62,57,74,99,100,234,241,88,243,338];
        var slots=bar.Select((id,slot)=>(id,slot)).ToDictionary(x=>x.id,x=>x.slot);
        ushort unbound=14;
        profile=profile with {Skills=profile.Skills.Select(s=>s with {Slot=slots.TryGetValue(s.Id,out int slot)?(ushort)slot:unbound++}).ToImmutableArray()};
        ValidateSkillProjection(profile);

        var itemTemplates=new LocalPvfItemTemplates(resources);
        itemTemplates.Prepare(AsuraEquipment.SelectMany(x=>new[]{x.Id,x.Fusion}).Where(id=>id!=0));
        var growth=new Client110GrowthCatalog(resources,itemTemplates);
        var craft=new LocalEquipmentCraftCatalog(resources);craft.Prepare(AsuraEquipment.Take(12).Select(x=>x.Id));
        var equipment=new List<LocalItemAsset>();var description=new List<string>();
        var equipmentIndex=resources.ReadIndex("equipment",resources.BudgetPolicy.MaxListBytes).Entries;
        foreach(var spec in AsuraEquipment)
        {
            var t=itemTemplates.Get(spec.Id)??throw new InvalidDataException("Unsupported gift equipment "+spec.Id);
            if(!LocalItemRules.PermitsJob(t.UsableJobs,0)||t.MinimumLevel>110)throw new InvalidDataException("Gift equipment does not fit the character");
            var grant=LocalGiftBoxRules.Grant(t,1,now,123456789);
            var item=new LocalItemAsset(Guid.Empty,t,1,3,t.WornSlot,grant.Attributes,grant.Raw119,[]);
            bool amplified=spec.Id!=400330540;
            var attrs=item.Attributes with {Binding=0};
            if(amplified)
            {
                var definition=craft.FindEquipment(spec.Id)??throw new InvalidDataException("Gift equipment has no crafting facts");
                if(!definition.CanAmplify||!definition.CanReinforce)throw new InvalidDataException("Gift target cannot receive red amplification");
                attrs=attrs with {Reinforcement=15,AmplificationType=4,AmplificationValue=craft.InitialAmplificationValue(definition),
                    Forge=t.Kind==LocalItemKind.Weapon?(byte)8:(byte)0,Epic110Options=LocalClient110GrowthRules.BuildSeededOptions(t,growth,40)};
                if(spec.Options.Length!=0)
                {
                    var pool=growth.ValidCustomOptions(spec.Id,t.WornSlot);
                    if(!growth.IsCustomEpic(spec.Id)||spec.Options.Length!=4||spec.Options.Distinct().Count()!=4||spec.Options.Any(o=>!pool.Contains(o)))
                        throw new InvalidDataException("Gift custom option is outside the exact target template's pool");
                    attrs=attrs with {Epic110Options=new(growth.ExpForLevel(40,true),spec.Options[0],spec.Options[1],spec.Options[2],spec.Options[3])};
                }
                if(attrs.Epic110Options?.OptionExp!=growth.ExpForLevel(40,true))throw new InvalidDataException("Gift equipment did not reach Seon40");
            }
            item=LocalEquipmentCraftRules.WithAttributes(item,attrs);
            var core=item.Raw119.ToArray();core[13]=0;item=item with {Raw119=core.ToImmutableArray()};
            if(spec.Fusion!=0)
            {
                var donor=itemTemplates.Get(spec.Fusion)??throw new InvalidDataException("Unsupported fusion donor");
                var recipe=growth.FindFusionRecipe(spec.Fusion)??throw new InvalidDataException("Fusion donor has no exact target recipe");
                if(t.MinimumLevel<recipe.MinTargetLevel||t.MinimumLevel>recipe.MaxTargetLevel||!recipe.TargetRarities.Contains(growth.InspectEquipmentRarity(spec.Id)??-1)
                    ||donor.WornSlot!=t.WornSlot||recipe.IsWeaponFusion!=(t.Kind==LocalItemKind.Weapon))throw new InvalidDataException("Gift fusion pair is ineligible");
                if(recipe.Group==7)
                {
                    var (first,second)=growth.GetBakalWeaponDefaultOptions(spec.Fusion)??throw new InvalidDataException("Bakal defaults missing");
                    var rules=growth.GetBakalWeaponRules()??throw new InvalidDataException("Bakal weapon rules missing");
                    core=item.Raw119.ToArray();core[114]=first;core[115]=second;core[116]=rules.DefaultUpgradeOption;
                    if(!rules.NormalOptionPool.Contains(first)||!rules.NormalOptionPool.Contains(second)||!rules.UpgradeOptionPool.Contains(core[116]))throw new InvalidDataException("Bakal gift options are unregistered");
                    item=item with {Raw119=core.ToImmutableArray()};
                }
                item=item with {Attributes=item.Attributes with {Amalgamation=new(spec.Fusion){Group=recipe.Group},BanTransportStone=true}};
                LocalAmalgamationCore.Validate(item);
            }
            equipment.Add(item);
            description.Add($"{spec.Id} {Name(resources.ReadText(equipmentIndex[spec.Id],resources.BudgetPolicy.MaxScriptBytes))}; slot={t.WornSlot}; amplify={(amplified?15:0)}; fusion={spec.Fusion}; options={string.Join(',',spec.Options)}");
        }

        var cases=LocalCashAvatarCatalog.ParseAbilityCases(resources.ReadText("skill/abilitydatas.dat",resources.BudgetPolicy.MaxScriptBytes));
        var specials=new List<LocalSpecialAsset>();
        // Model4 is the target's permanent socketed artifact-clone model. Weapon/skin have their own no-price model.
        (uint Id,byte Ability,uint Model)[] cosmetic=[(401500167,255,4),(401510140,5,4),(401520116,1,4),(401530110,3,4),
            (401540137,2,4),(401550201,0,4),(401560132,0,4),(401570103,1,4),(401600057,1,4),
            (401580198,0,4),(401590288,0,4),(400991022,0,0),(400950031,0,0),(400960029,0,0),(400970036,0,0),
            (100401065,0,0),(100401070,0,0),(100401071,0,0)];
        foreach(var spec in cosmetic)
        {
            string path=equipmentIndex[spec.Id],text=resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes);
            var product=LocalPvfGiftSpecialResources.Parse(spec.Id,text,resources.ReadRawSha256Cached(path),model:spec.Model,cases:cases,gmDirect:true,isClient110:true);
            byte ability=spec.Ability;
            if(ability==255)
            {
                string data=resources.ReadText("skill/abilitydatas.dat",resources.BudgetPolicy.MaxScriptBytes);
                var block=Regex.Match(data,@"(?ms)^\[ability case\]\s*50\s+(.*?)^\[/ability case\]").Groups[1].Value;
                var match=Regex.Match(block,@"(\d+)\s+`\[SKILL_LEVEL\]`\s+`\[swordman\]`\s+230\s+1",RegexOptions.IgnoreCase);
                if(!match.Success)throw new InvalidDataException("Asura avatar passive option missing");ability=byte.Parse(match.Groups[1].Value);
            }
            var grant=LocalGiftSpecialRewards.Create(product,ability,now,123456789,
                product.Template.Kind==LocalSpecialItemKind.RuneTotem?new(spec.Id,1,3,5):null);
            if(grant.Attributes.ExpiresAt is not null)throw new InvalidDataException("Gift cosmetics must be permanent");
            ushort slot=product.Template.WornSlot;
            if(product.Template.Kind==LocalSpecialItemKind.RuneTotem)
            {
                if(product.Template.Rune is not {Job:0,GrowType:4})throw new InvalidDataException("Talisman does not fit Asura");
                slot=checked((ushort)(LocalRuneAssetsRules.FirstWornSlot+specials.Count(x=>x.Rune is not null)));
            }
            specials.Add(new(Guid.Empty,product.Template,3,slot,grant.Attributes,grant.Core153,grant.Avatar,grant.Pet,grant.Artifact){Rune=grant.Rune,RuneStone=grant.RuneStone});
            description.Add($"{spec.Id} {Name(text)}; slot={slot}; ability={ability}; model={spec.Model}");
        }
        // Keep the real appearance donors in the avatar bag so clone visuals remain backed by owned assets.
        uint[] appearances=[401500202,401510171,401520150,401530137,401540171,401550234,401560162,401570126];
        var cloneCatalog=new LocalAvatarCloneCatalog(resources);
        for(int index=0;index<appearances.Length;index++)
        {
            uint id=appearances[index];string path=equipmentIndex[id],text=resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes);
            var product=LocalPvfGiftSpecialResources.Parse(id,text,resources.ReadRawSha256Cached(path),model:4,cases:cases,gmDirect:true,isClient110:true);
            byte ability=product.Abilities.Where(p=>LocalItemRules.PermitsJob(p.Value,0)).OrderBy(p=>p.Key).First().Key;
            var grant=LocalGiftSpecialRewards.Create(product,ability,now,123456789);
            var visual=cloneCatalog.Get(id)??throw new InvalidDataException("Gift avatar appearance is unavailable");
            var clone=specials.Single(x=>x.Location==3&&x.Avatar is not null&&x.Slot==visual.Slot);
            if(visual.IsClone||cloneCatalog.Get(clone.Template.TemplateId) is not {IsClone:true}||grant.Attributes.ExpiresAt is not null)
                throw new InvalidDataException("Gift clone appearance is not a permanent same-part normal avatar");
            specials[specials.IndexOf(clone)]=clone with {Avatar=clone.Avatar! with {Option=id}};
            specials.Add(new(Guid.Empty,product.Template,1,(ushort)index,grant.Attributes,grant.Core153,grant.Avatar));
            description.Add($"{id} {Name(text)}; avatar bag={index}; owned appearance donor for clone slot={visual.Slot}");
        }
        var runeBook=new GiftResourceScript(resources.ReadText("etc/runebook.etc",resources.BudgetPolicy.MaxScriptBytes));
        var runeRow=runeBook.Fields.Single(f=>f.Name=="rune skill info"&&Regex.IsMatch(f.Value,@"^`\[swordman\]`\s+4\s+241\s"));
        var runeIds=GiftResourceScript.Integers(Regex.Replace(runeRow.Value,@"^`\[swordman\]`\s+4\s+241\s+",""));
        var stackableIndex=resources.ReadIndex("stackable",resources.BudgetPolicy.MaxListBytes).Entries;
        var stones=new Dictionary<byte,LocalGiftSpecialProduct>();
        foreach(uint id in runeIds)
        {
            string path=stackableIndex[id],text=resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes);
            var product=LocalRuneStoneResources.ParseProduct(id,text,resources.ReadRawSha256Cached(path));
            if(product.Template.RuneStone is {Job:0,GrowTypes:16,Rarity:3,SkillIndex:241,Camp:1 or 3 or 5} stone)stones.Add(stone.Camp,product);
        }
        byte[] camps=[1,3,5];
        for(int talisman=0;talisman<3;talisman++)for(int at=0;at<3;at++)
        {
            var product=stones[camps[at]];var grant=LocalGiftSpecialRewards.Create(product,0,now,1);
            specials.Add(new(Guid.Empty,product.Template,46,(ushort)(320+talisman*3+at),grant.Attributes,grant.Core153){RuneStone=grant.RuneStone});
            description.Add($"{product.Template.TemplateId} unique {camps[at]} camp rune for skill241; socket={320+talisman*3+at}");
        }
        profile=profile with {SpecialAssets=new(specials.ToImmutableArray(),true)};
        var progress=PrepareGiftProgression(resources);
        profile=CompleteGiftProgression(new LocalCharacter(1,0,"赠礼天帝模板",0,110,(uint)created,0,stats,38,1,450,234,5,3,initial.SourceHash)
            {Gameplay=profile},progress,CancellationToken.None).Gameplay;
        description.Add("Official all_110_done mainline chapter and exact equipment-slot coupons completed; unlock mask0x13; no ordinary quest rewards");
        return new(created,pvfHash,AsuraFileHash(clientProfile),AsuraFileHash(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"sk.dat")),stats,initial.SourceHash,profile,equipment.ToArray(),description.ToArray());

        void Buy(ushort id)
        {
            var definition=skills.Get(0,id);
            if(definition is null||!definition.Purchasable||definition.Cap(110,0x34)==0||!definition.Available(profile))return;
            foreach(var prerequisite in definition.Prerequisites)
                if(!EnsureRank(prerequisite.Id,prerequisite.Level,[]))return;
            while((profile.Skills.SingleOrDefault(s=>s.Id==id)?.Level??0)<definition.Cap(110,0x34))
            {
                try
                {
                    var plan=LocalSkillsRules.Train(0,110,profile,new(0,0,[new(id,1,false)]),skills);
                    profile=profile with {Skills=plan.Skills,Progression=profile.Progression with {Sp=plan.Sp,Tp=plan.Tp}};
                }
                catch(LocalSkillRuleException e) when(e.Code is 18 or 19){break;}
            }
        }
        bool EnsureRank(ushort id,byte rank,HashSet<ushort> chain)
        {
            if((profile.Skills.SingleOrDefault(s=>s.Id==id)?.Level??0)>=rank)return true;
            if(!chain.Add(id))throw new InvalidDataException("Cyclic skill prerequisite in gift policy");
            var definition=skills.Get(0,id);
            if(definition is null||!definition.Purchasable||definition.Cap(110,0x34)<rank||!definition.Available(profile))return false;
            foreach(var prerequisite in definition.Prerequisites)
                if(!EnsureRank(prerequisite.Id,prerequisite.Level,chain))return false;
            chain.Remove(id);
            try
            {
                byte levels=checked((byte)(rank-(profile.Skills.SingleOrDefault(s=>s.Id==id)?.Level??0)));
                var plan=LocalSkillsRules.Train(0,110,profile,new(0,0,[new(id,levels,false)]),skills);
                profile=profile with {Skills=plan.Skills,Progression=profile.Progression with {Sp=plan.Sp,Tp=plan.Tp}};
                return true;
            }
            catch(LocalSkillRuleException e) when(e.Code is 18 or 19){return false;}
        }
        static string Name(string text)=>Regex.Match(text,@"\[name\]\s*`([^`]*)`").Groups[1].Value;
    }
    private static string AsuraFileHash(string path)
    {
        using var stream=File.OpenRead(path);return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
