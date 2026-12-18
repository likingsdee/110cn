using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentEnchantResourceTests
{
    private static readonly string Hash=new('A',64),CardHash=new('B',64);
    private const string Bead="[name]\n`Synthetic shoe bead`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[enchant waste]` 0\n[monster card id]\n7002\n[/monster card id]\n";
    private const string Card="[name]\n`Synthetic card`\n[stackable type]\n`[material expert job]` 1\n[item category]\n`monster card`\n[/item category]\n[string data]\n`synthetic.img` `[shoes]` `[waist]`\n[/string data]\n[enchant table]\n[enchant index]\n0\n[stuck resistance]\n3\n[/enchant index]\n[enchant index]\n2\n[stuck resistance]\n5\n[/enchant index]\n[/enchant table]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in LocalRandomTitleEnchantResourceTests.Cases())yield return test;
        yield return ("Equipment enchant bead resolves card identity, permitted types, upgrades and target intersections",Definition);
        yield return ("Equipment enchant gift cards accept absent inventory categories but retain explicit category and type checks",OptionalCardCategory);
        yield return ("Equipment enchant bead resolves missing templates on demand and accepts expiring beads",OnDemand);
        yield return ("Equipment enchant beads accept cosmetic icon marks while keeping use restrictions",CosmeticMetadata);
        yield return ("Equipment enchant title beads accept display options and town use metadata while retaining target restrictions",TitleBeadMetadata);
        yield return ("Equipment enchant relative lifetime retains acquisition grammar and rejects unknown use actions",RelativeLifetime);
        yield return ("Equipment enchant resources reject ambiguous identities, unsupported use rules and malformed card tables",Reject);
        yield return ("Equipment craft material subtype1 admission and bead account-after-trade metadata stay explicit",Templates);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        foreach(var test in LocalRandomTitleEnchantResourceTests.FullCases())yield return test;
        yield return ("Equipment enchant actual100 shoe and waist beads resolve their monster cards",ActualResources);
        yield return ("Equipment enchant actual knight title gift resolves all skill beads and both restricted titles",ActualKnightTitles);
        yield return ("Equipment enchant actual autumn gift skill beads apply to registered operation hope buff gear",ActualBuffGift);
        yield return ("Equipment enchant actual reviewed legacy gift beads retain artifact rarity and paired card restrictions",ActualLegacyGift);
        yield return ("Equipment enchant actual C272 mythic earring keeps its exact variant bytes",ActualMythicEarring);
        yield return ("Equipment enchant actual Grenland Aiken and Agulanda thirty day beads retain expiry and weapon qualification",ActualLifetimeBeads);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("Equipment enchant actual shop bead uses no rocks on MySQL and preserves the worn mythic UID and tail",ActualShopBeadMySql);
    }
    private static Task Definition()
    {
        var definition=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+"[target item id]\n8001 8002\n[/target item id]\n[bead limited usable item]\n8002\n[/bead limited usable item]\n",Hash,Card,CardHash);
        Check.Equal(7001U,definition.BeadTemplateId);Check.Equal(7002U,definition.CardTemplateId);
        Check.Equal(Hash,definition.ResourceHash);Check.Equal(CardHash,definition.CardResourceHash);
        Check.True(definition.EquipmentTypes.SequenceEqual(new[]{"[shoes]","[waist]"}));
        Check.True(definition.UpgradeLevels.SequenceEqual(new byte[]{0,2}));
        Check.True(definition.TargetTemplateIds.SequenceEqual(new uint[]{8001,8002}));
        Check.True(definition.LimitedTemplateIds.SequenceEqual(new uint[]{8002}));
        var fallback=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead.Replace("[monster card id]","[enchant index]").Replace("[/monster card id]","[/enchant index]"),Hash,Card[..Card.IndexOf("[enchant table]",StringComparison.Ordinal)],CardHash);
        Check.Equal(7002U,fallback.CardTemplateId);Check.True(fallback.UpgradeLevels.SequenceEqual(new byte[]{0}));
        return Task.CompletedTask;
    }
    private static Task TitleBeadMetadata()
    {
        string bead=Bead+"[force show all enchant option]\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n"
            +"[bead limited usable item]\n400330361 400330362\n[/bead limited usable item]\n";
        string card=Card.Replace("`[shoes]` `[waist]`","`[title name]`",StringComparison.Ordinal);
        var definition=LocalEquipmentCraftCatalog.ParseEnchant(7001,bead,Hash,card,CardHash);
        Check.True(definition.EquipmentTypes.SequenceEqual(new[]{"[title name]"}));
        Check.True(definition.LimitedTemplateIds.SequenceEqual(new uint[]{400330361,400330362}));
        var repeated=LocalEquipmentCraftCatalog.ParseEnchant(7001,bead.Replace("[force show all enchant option]\n",
            "[force show all enchant option]\n[force show all enchant option]\n",StringComparison.Ordinal),Hash,card,CardHash);
        Check.Equal(definition.CardTemplateId,repeated.CardTemplateId);
        foreach(string invalid in new[]{bead.Replace("`[village]`","`[dungeon]`",StringComparison.Ordinal),
            bead.Replace("[force show all enchant option]\n","[force show all enchant option]\n1\n",StringComparison.Ordinal),
            bead.Replace("`[seria room]`","`[village]`",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,invalid,Hash,card,CardHash));
        return Task.CompletedTask;
    }
    private static Task OnDemand()
    {
        // A bead granted after startup (mail/drop) must resolve without a second Prepare.
        var texts=new Dictionary<string,string>{{"stackable/7001.stk",Bead},{"stackable/7002.stk",Card}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["stackable"]=new Dictionary<long,string>{{7001,"stackable/7001.stk"},{7002,"stackable/7002.stk"}}
        };
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);
        var resolved=catalog.FindEnchant(7001)??throw new InvalidDataException("On-demand bead missing");
        Check.Equal(7002U,resolved.CardTemplateId);Check.True(catalog.FindEnchant(9999) is null);
        var expiring=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+"[expiration date]\n2030-12-09 06:00:00\n",Hash,Card,CardHash);
        Check.Equal(7002U,expiring.CardTemplateId);return Task.CompletedTask;
    }
    private static Task OptionalCardCategory()
    {
        string withoutCategory=Card.Replace("[item category]\n`monster card`\n[/item category]\n","");
        var result=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead,Hash,withoutCategory,CardHash);
        Check.Equal(7002U,result.CardTemplateId);
        Check.True(result.EquipmentTypes.SequenceEqual(new[]{"[shoes]","[waist]"}));
        Check.True(result.UpgradeLevels.SequenceEqual(new byte[]{0,2}));
        Check.True(result.TargetRarities.IsEmpty);
        const string restriction="[unable use rarity]\n`common` `uncommon` `rare` `normal` `unique`\n[/unable use rarity]\n";
        string gift=Bead.Replace("7002","490709563");
        var limited=LocalEquipmentCraftCatalog.ParseEnchant(490709569,gift,Hash,withoutCategory+restriction,CardHash);
        Check.True(limited.TargetRarities.SequenceEqual(new[]{4,6,7}));
        var ordinary=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead,Hash,Card+"[unable use rarity]\n`common` `uncommon`\n[/unable use rarity]\n",CardHash);
        Check.True(ordinary.TargetRarities.SequenceEqual(new[]{2,3,4,5,6,7}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead,Hash,withoutCategory+restriction,CardHash));
        foreach(string malformed in new[]{restriction.Replace("[/unable use rarity]\n",""),restriction+restriction,
            restriction.Replace("`normal`","`unknown`"),restriction.Replace("`unique`","`rare`"),
            restriction.Replace("`normal` ",""),
            restriction.Replace("`normal`","`unrecognized`"),restriction.Replace("`normal`","junk"),
            restriction.Replace("rarity]","rarity] junk"),restriction.Replace("[","  ["),
            restriction.Replace("rarity]","rarity"),
            "[/unable use rarity]\n[unable use rarity]\n`common`\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(490709569,gift,Hash,withoutCategory+malformed,CardHash));
        foreach(string invalid in new[]{withoutCategory.Replace("[material expert job]","[material]"),
            withoutCategory.Replace("`[shoes]` `[waist]`","`[unsupported]`"),
            Card.Replace("`monster card`","`material`"),Card.Replace("`monster card`","`monster card` `material`"),
            Card.Replace("`monster card`","junk"),Card.Replace("`monster card`",""),
            Card.Replace("[item category]","[item category] junk")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead,Hash,invalid,CardHash));
        return Task.CompletedTask;
    }
    private static Task ActualBuffGift()
    {
        const uint waist=100230613,beadId=490709569,cardId=490709563;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([waist,490709568U,beadId]);
        foreach(var pair in new (uint Bead,uint Card)[]{(490708032,490705381),(490708033,490708171),(490708034,490708172),(490708035,490708041),
            (490708037,490708043),(490708040,490708173),(490709275,490709276),(490709277,490709278),(490709279,490709280),(490709281,490709282),
            (490709568,490709562),(490709569,490709563),(490709570,490709564),(490709571,490709565),(490709572,490709566),(490709573,490709567)})
        {
            var found=catalog.FindEnchant(pair.Bead)??throw new InvalidDataException("Actual 2021 gift bead missing: "+pair.Bead);
            Check.Equal(pair.Card,found.CardTemplateId);
            Check.True(found.TargetRarities.SequenceEqual(pair.Bead==490708032?new[]{2,3,4,5,6,7}:new[]{4,6,7}));
        }
        Check.True(catalog.FindEnchant(490708040) is {CardTemplateId:490708173} support
            && support.EquipmentTypes.SequenceEqual(new[]{"[support]"}) && support.UpgradeLevels.SequenceEqual(new byte[]{0})
            && support.ResourceHash=="2A49928737342CC179D137D3894ADBD1935E8782442B9AC638674B9A55AF1D5F"
            && support.CardResourceHash=="D3BC3D3CAA51C30EA892785D3E003AC3C878A6484F568702C1431C34D1DBD516");
        Check.True(catalog.FindEnchant(490709568) is {CardTemplateId:490709562} shoe
            && shoe.EquipmentTypes.SequenceEqual(new[]{"[shoes]"}) && shoe.UpgradeLevels.SequenceEqual(new byte[]{0})
            && shoe.TargetRarities.SequenceEqual(new[]{4,6,7}));
        Check.True(catalog.FindEnchant(beadId) is {CardTemplateId:cardId} rule
            && rule.EquipmentTypes.SequenceEqual(new[]{"[waist]"}) && rule.UpgradeLevels.SequenceEqual(new byte[]{0})
            && rule.TargetRarities.SequenceEqual(new[]{4,6,7}));
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([waist,beadId]);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([490709625U]);
        templates.RegisterGiftTemplates(gifts.Templates.Values);
        var template=templates.Get(waist)??throw new InvalidDataException("Actual BUFF waist missing");
        Check.True(template is {Kind:LocalItemKind.Equipment,WornSlot:18,WornSlotIsNative:true});
        var target=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(123456,template.MaximumDurability),ImmutableArray.CreateRange(new byte[119]),[]);
        var beadTemplate=templates.Get(beadId)??throw new InvalidDataException("Actual gift bead acquisition template missing");
        var beadRaw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(beadRaw.AsSpan(56,4),checked((int)(beadTemplate.ResourceExpiration??0)));
        var bead=new LocalItemAsset(Guid.NewGuid(),beadTemplate,2,0,65,new(0,0){ExpiresAt=beadTemplate.ResourceExpiration},beadRaw.ToImmutableArray(),[]);
        var character=new LocalCharacter(1,0,"Synthetic",0,100,0,5,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,0,0,Hash)
        {
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},
                BuffRegistration=new(12,ImmutableDictionary<byte,Guid>.Empty.Add(18,target.InstanceId))}
        };
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[target,bead]};
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,0,9,0,SourceSlot:65,Selection:0);
        LocalAssetsRules.Validate(before,account);
        var result=LocalEquipmentCraftRules.Plan(account,before,command,catalog,templates,0);
        var changed=result.Assets.Items.Single(item=>item.InstanceId==target.InstanceId);
        Check.Equal(target.Attributes with {Enchantment=cardId},changed.Attributes);
        Check.Equal(cardId,BinaryPrimitives.ReadUInt32LittleEndian(changed.Raw119.AsSpan(14,4)));
        var expectedRaw=target.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(expectedRaw.AsSpan(14,4),cardId);
        Check.True(LocalItemRules.Same(target with {Attributes=target.Attributes with {Enchantment=cardId},Raw119=expectedRaw.ToImmutableArray()},changed));
        Check.True(LocalItemRules.Same(bead with {Count=1},result.Assets.Items.Single(item=>item.InstanceId==bead.InstanceId)));
        Check.Equal(before.Gold,result.Assets.Gold);
        Check.True(LocalBuffRegistrationRules.Slots(character,result.Assets,0).SequenceEqual(new[]{new LocalBuffRegistrationSlot(18,0,9)}));
        Check.True(LocalEquipmentCraftRules.ValidateTransition(account,before,character,result.Assets,catalog,templates).SetEquals([target.InstanceId]));
        foreach(var invalid in new[]{target with {Attributes=target.Attributes with {Locked=true}},
            target with {Attributes=target.Attributes with {ExpiresAt=1}},target with {Attributes=target.Attributes with {Durability=0}}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before with {Items=[invalid,bead]},command,catalog,templates,0));
        return Task.CompletedTask;
    }
    private static Task CosmeticMetadata()
    {
        const string icon="[icon mark]\n`Item/synthetic.img` 1\n";
        var found=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+icon,Hash,Card,CardHash);
        Check.Equal(7002U,found.CardTemplateId);
        Check.True(found.EquipmentTypes.SequenceEqual(new[]{"[shoes]","[waist]"}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,
            Bead+icon+"[action usable place]\n`[town]`\n[/action usable place]\n",Hash,Card,CardHash));
        return Task.CompletedTask;
    }
    private static Task ActualLegacyGift()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);
        foreach(var pair in new (uint Bead,uint Card)[]{(490003767,10008651),(490007139,10008651),(490700572,490700570),
            (490703247,490703251),(490705301,490705382),(490705302,490705383),(490705303,490705454),(490705304,490705451),
            (490705305,490705452),(490705508,490705509),(490706512,490706514),(490708038,490708044),(490708039,490708045),(490708245,490708244)})
        {
            var found=catalog.FindEnchant(pair.Bead)??throw new InvalidDataException("Actual reviewed legacy bead missing: "+pair.Bead);
            Check.Equal(pair.Card,found.CardTemplateId);
            Check.True(found.TargetRarities.SequenceEqual(new[]{3,4,5,6,7}));
            Check.True(found.UpgradeLevels.Contains((byte)0));
        }
        // The same card does not authorize an unreviewed bead with contradictory
        // display qualifications, or beads requiring additional use policies.
        foreach(uint unsupported in new uint[]{10008557,490013958,490017581,490706775,490019753})
            Check.True(catalog.FindEnchant(unsupported) is null);
        const string restriction="[unable use rarity]\n`common` `uncommon` `rare` `normal`\n[/unable use rarity]\n";
        string bead=Bead.Replace("7002","10008651",StringComparison.Ordinal);
        var parsed=LocalEquipmentCraftCatalog.ParseEnchant(490003767,bead,Hash,Card+restriction,CardHash);
        Check.True(parsed.TargetRarities.SequenceEqual(new[]{3,4,5,6,7}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(490003767,Bead,Hash,Card+restriction,CardHash));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,bead,Hash,Card+restriction,CardHash));
        foreach(string malformed in new[]{restriction.Replace("`normal`","`unknown`",StringComparison.Ordinal),
            restriction.Replace("`normal`",string.Empty,StringComparison.Ordinal),restriction+restriction,
            restriction.Replace("[/unable use rarity]",string.Empty,StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(490003767,bead,Hash,Card+malformed,CardHash));
        return Task.CompletedTask;
    }
    private static Task Reject()
    {
        foreach(string bead in new[]{Bead.Replace("7002","7002 7003"),Bead.Replace("7002","0"),
            Bead+"[enchant index]\n7003\n",Bead.Replace("`[all]`","`[swordman]`"),Bead.Replace("\n1\n","\n50\n"),
            Bead+"[maximum level]\n99\n",Bead+"[target item id]\n0\n",Bead+"[target item id]\n8001 8001\n",
            Bead+"[need material]\n10159623 100\n[/need material]\n",
            Bead+"[variable need material]\n3227 5\n",Bead+"[action type]\n`[add fatigue]` 10\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,bead,Hash,Card,CardHash));
        foreach(string card in new[]{Card.Replace("`[shoes]` `[waist]`","`[unsupported]`"),Card.Replace("`[shoes]` `[waist]`","`[shoes]` junk"),
            Card.Replace("`monster card`","`material`"),Card.Replace("[material expert job]","[material]"),
            Card.Replace("[enchant index]\n2","[enchant index]\n0"),Card.Replace("[enchant index]\n2","[enchant index]\n256"),
            Card.Replace("[/enchant table]",string.Empty),Card.Replace("[enchant table]","[enchant table]\n[enchant table]"),
            Card.Replace("[enchant index]\n2","[enchant index]\n-1")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead,Hash,card,CardHash));
        return Task.CompletedTask;
    }
    private static Task ActualKnightTitles()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var index=provider.ReadCommerceIndex("stackable").Entries;
        string box=provider.ReadText(index[490708647],1024*1024);
        uint[] beads=System.Text.RegularExpressions.Regex.Matches(box,@"490708\d{3}")
            .Select(match=>uint.Parse(match.Value,System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToArray();
        Check.Equal(63,beads.Length);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare(beads.Concat(new uint[]{400330361,400330362}));
        foreach(uint id in beads)
        {
            var definition=catalog.FindEnchant(id)??throw new InvalidDataException("Knight title bead missing: "+id);
            Check.True(definition.EquipmentTypes.SequenceEqual(new[]{"[title name]"}));
            Check.True(definition.LimitedTemplateIds.SequenceEqual(new uint[]{400330361,400330362}));
            Check.True(definition.UpgradeLevels.Contains((byte)0));
        }
        foreach(uint id in new uint[]{400330361,400330362})
            Check.True(catalog.FindEquipment(id) is {EquipmentType:"[title name]",TargetEquipmentSlot:13});
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([18000U,2600313U,2600315U,3619U]);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([18000U,2600313U,3242U,10313057U]);
        Check.True(templates.Get(3242) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121});
        Check.True(templates.Get(10313057) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121});
        Check.True(templates.Get(2600313) is {PvfGiftItem:true,AccountAfterFirstTrade:true,StackLimit:1000,FirstBagSlot:65});
        var equipment=catalog.FindEquipment(18000)??throw new InvalidDataException("Actual level-one shoe missing");
        Check.Equal("[shoes]",equipment.EquipmentType);Check.Equal(1,equipment.MinimumLevel);Check.Equal((short)17,equipment.TargetEquipmentSlot);
        var shoe=catalog.FindEnchant(2600313)??throw new InvalidDataException("Actual shoe bead missing");
        Check.Equal(3619U,shoe.CardTemplateId);Check.True(shoe.EquipmentTypes.SequenceEqual(new[]{"[shoes]"}));
        Check.True(shoe.UpgradeLevels.SequenceEqual(new byte[]{0,1,2}));
        var waist=catalog.FindEnchant(2600315)??throw new InvalidDataException("Actual waist bead missing");
        Check.Equal(3621U,waist.CardTemplateId);Check.True(waist.EquipmentTypes.SequenceEqual(new[]{"[waist]"}));
        Check.True(catalog.FindEnchant(3619) is null);return Task.CompletedTask;
    }
    private static Task ActualMythicEarring()
    {
        const uint earring=100390336,beadId=10310790,card=10310789;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([earring,beadId]);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([earring,beadId]);
        var mythology=new LocalOculusBossEquipmentCatalog(provider,templates);mythology.Prepare();
        var template=mythology.WithMythology(templates.Get(earring)??throw new InvalidDataException("Matched earring template is missing"));
        Check.True(template is {MythologyHash:not null,MythologyOptions:4,WornSlot:25});
        Check.True(catalog.FindEnchant(beadId) is {CardTemplateId:card} rule && rule.EquipmentTypes.SequenceEqual(new[]{"[earring]"}));
        const uint shopBead=10312677,shopCard=10159184;
        Check.True(catalog.FindEnchant(shopBead) is {CardTemplateId:shopCard} shopRule
            && shopRule.EquipmentTypes.SequenceEqual(new[]{"[earring]"}),"The ordinary C272 bead must not be rejected by its C21 purchase cost");
        var stackables=provider.ReadCommerceIndex("stackable").Entries;
        string shopBeadPath=stackables[shopBead],shopCardPath=stackables[shopCard];
        string shopBeadText=provider.ReadCommerceText(shopBeadPath),shopCardText=provider.ReadCommerceText(shopCardPath);
        string shopBeadHash=provider.Probe(shopBeadPath).Sha256,shopCardHash=provider.Probe(shopCardPath).Sha256;
        foreach(string changedPrice in new[]{shopBeadText.Replace("10159623 100","10159623 99"),
            shopBeadText.Replace("10159623 100","10159623 100 3227 1"),
            shopBeadText.Replace("[/need material]","[need material]\n10159623 100\n[/need material]"),
            shopBeadText.Replace("[/need material]","")})
        {
            Check.True(changedPrice!=shopBeadText);
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(shopBead,changedPrice,shopBeadHash,shopCardText,shopCardHash));
        }
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(shopBead,shopBeadText,Hash,shopCardText,shopCardHash));
        var variant=new LocalMythologyState(template.MythologyHash!,4,2,8,3,5);
        var target=new LocalItemAsset(Guid.NewGuid(),template,1,3,25,new(2979811,template.MaximumDurability){Mythology=variant},LocalMythologyRules.Raw(variant),[]);
        var bead=new LocalItemAsset(Guid.NewGuid(),templates.Get(beadId)!,1,0,113,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var character=new LocalCharacter(1,0,"Synthetic",0,100,0,5,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,0,0,Hash)
        {
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}},
            Worn=[target]
        };
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[target,bead]};
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,3,25,0,SourceSlot:113,Selection:0);

        LocalAssetsRules.Validate(before,account);
        Check.True(!LocalEquipmentCraftRules.Ordinary(target));
        var result=LocalEquipmentCraftRules.Plan(account,before,command,catalog,templates,0);
        var changed=result.Assets.Items.Single();
        Check.Equal(target.InstanceId,changed.InstanceId);
        Check.Equal(target.Template,changed.Template);
        Check.Equal(target.Attributes with {Enchantment=card},changed.Attributes);
        Check.True(target.Raw119.AsSpan()[114..].SequenceEqual(changed.Raw119.AsSpan()[114..]));
        Check.Equal(card,BinaryPrimitives.ReadUInt32LittleEndian(changed.Raw119.AsSpan(14,4)));
        Check.True(LocalEquipmentCraftRules.ValidateTransition(account,before,character,result.Assets,catalog,templates).SetEquals([target.InstanceId]));

        foreach(var invalid in new[]{target with {Raw119=target.Raw119.SetItem(114,0)},target with {Raw119=target.Raw119.SetItem(100,1)},
            target with {Attributes=target.Attributes with {Mythology=variant with {SourceHash=CardHash}}},
            target with {Attributes=target.Attributes with {Mythology=null},Raw119=ImmutableArray.CreateRange(new byte[119])},
            target with {Attributes=target.Attributes with {Locked=true}},target with {Attributes=target.Attributes with {ExpiresAt=1}}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before with {Items=[invalid,bead]},command,catalog,templates,0));
        return Task.CompletedTask;
    }
    private static async Task ActualShopBeadMySql()
    {
        const uint earring=100390336,beadId=10312677,card=10159184,rocks=10159623,unrelated=3242;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([earring,beadId]);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([earring,beadId,unrelated]);
        var mythology=new LocalOculusBossEquipmentCatalog(provider,templates);mythology.Prepare();
        var template=mythology.WithMythology(templates.Get(earring)!);
        var variant=new LocalMythologyState(template.MythologyHash!,4,2,8,3,5);
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        await fixture.Save(fixture.Account.Selected! with {Level=100});
        var grants=new LocalAssetGrant[]{
            new(template,1,new(2979811,template.MaximumDurability){Mythology=variant},LocalMythologyRules.Raw(variant)),
            new(templates.Get(beadId)!,2,new(0,0)),new(templates.Get(unrelated)!,17,new(0,0))};
        var seeded=LocalAssetsRules.PlanChange(fixture.Account,fixture.Assets,[],grants.ToImmutableArray(),new(Gold:12345));
        using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,seeded,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var bagTarget=fixture.Assets.Items.Single(item=>item.Template.TemplateId==earring);
        var equip=new LocalAssetMove(1,0,bagTarget.Slot,earring,0,3,25,0,0,uint.MaxValue,0,0);
        var worn=LocalAssetsRules.PlanContainerMove(fixture.Account,fixture.Assets,equip).Next;
        using(var write=await fixture.AssetsStore.PrepareAssetsAsync(fixture.Account,fixture.Assets,worn,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}

        var before=fixture.Assets;var target=before.Worn.Single();var bead=before.Items.Single(item=>item.Template.TemplateId==beadId);
        var other=before.Items.Single(item=>item.Template.TemplateId==unrelated);
        Check.True(before.Items.All(item=>item.Template.TemplateId!=rocks));
        var command=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Enchant,3,25,0,SourceSlot:bead.Slot,Selection:0);
        var executor=new LocalEquipmentCraftExecutor(fixture.AssetsStore,catalog,templates,new FoundationExecutor(),()=>0);
        var effect=await executor.ExecuteAsync(command,fixture.Context(),default);
        using var prepared=effect.Prepared??throw new InvalidOperationException("Matched C272 should prepare: "+effect.Outcome?.Status);
        Check.True(prepared.Commit() is null);
        var result=(LocalEquipmentCraftOutcome)prepared.Success.Outcome!;
        Check.True(result is {Apply:true,Result.Succeeded:true,Replay:not null});
        var committed=result.Assets!;
        fixture.Account=result.Account;fixture.Assets=committed;
        Check.Equal(before.Revision+1,committed.Revision);
        Check.Equal(before.Receipts.Count+1,committed.Receipts.Count);

        var context=fixture.Context();
        context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.Add(typeof(LocalEquipmentCraftReplay),result.Replay!)}};
        var replay=await executor.ExecuteAsync(command,context,default);
        Check.True(replay.Prepared is null);
        Check.Equal(result.Result,((LocalEquipmentCraftOutcome)replay.Outcome!).Result);
        await fixture.Reconnect(Guid.NewGuid());
        var saved=fixture.Assets;var changed=saved.Worn.Single();
        Check.Equal(target.InstanceId,changed.InstanceId);
        Check.Equal(target.Attributes with {Enchantment=card},changed.Attributes);
        Check.True(changed.Raw119.AsSpan(114,5).SequenceEqual(target.Raw119.AsSpan(114,5)));
        Check.Equal(card,BinaryPrimitives.ReadUInt32LittleEndian(changed.Raw119.AsSpan(14,4)));
        Check.True(LocalItemRules.Same(bead with {Count=1},saved.Items.Single(item=>item.InstanceId==bead.InstanceId)));
        Check.True(LocalItemRules.Same(other,saved.Items.Single(item=>item.InstanceId==other.InstanceId)));
        Check.True(saved.Items.All(item=>item.Template.TemplateId!=rocks));
        Check.Equal(before.Gold,saved.Gold);Check.Equal(before.Coin,saved.Coin);Check.Equal(before.Cera,saved.Cera);
        Check.Equal(committed.Receipts.Count,saved.Receipts.Count);
        var receipt=committed.Receipts.Values.Single(row=>!before.Receipts.ContainsKey(row.Key));
        Check.True(LocalItemRules.SameReceipt(receipt,saved.Receipts[receipt.Key]));
    }
    private static Task Templates()
    {
        const string material="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[item group name]\n`stuff etc`\n[stackable type]\n`[material]` 1\n";
        foreach(uint id in new uint[]{3242,10313057})
        {
            string definition=id==3242?material:material.Replace("[free]","[trade]").Replace("stuff etc","mineral stuff");
            Check.True(LocalPvfItemTemplates.Parse(id,false,definition,Hash) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121,AccountAfterFirstTrade:false});
            foreach(string bad in new[]{definition.Replace(id==3242?"[free]":"[trade]","[account]"),definition.Replace(id==3242?"stuff etc":"mineral stuff","another group"),definition.Replace("\n1\n","\n2\n")})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,bad,Hash));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(9999,false,material,Hash));
        string bead=Bead+"[trade limit]\n1 `[account]`\n[stack limit]\n1000\n";
        var template=LocalPvfItemTemplates.Parse(7001,false,bead,Hash);
        Check.True(template is {PvfGiftItem:true,AccountAfterFirstTrade:true,StackLimit:1000,FirstBagSlot:65});
        Check.Equal(template,LocalPvfGiftItemTemplates.Parse(7001,false,bead,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(7001,false,bead.Replace("1 `[account]`","2 `[account]`"),Hash));
        return Task.CompletedTask;
    }
}
