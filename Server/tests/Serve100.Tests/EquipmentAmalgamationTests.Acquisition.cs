using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentAmalgamationTests
{
    internal static IEnumerable<(string,Func<Task>)> OzmaAcquisitionCases()
    {
        yield return("Ozma registered film ordinary grants initialize a stable declared variant and preserve previously selected IDs",OzmaOrdinaryAcquisition);
        yield return("Ozma film ordinary acquisition rejects unknown options opaque bytes and incompatible template qualifiers",OzmaAcquisitionRefusals);
        yield return("Ozma gift optional source gaps preserve ordinary rewards and independent resource catalogs",OzmaGiftSourceGaps);
        yield return("Ozma condensed chaos box exact acquisition contract grants eligibility without widening restricted gifts",CondensedChaosSourceContract);
    }
    private static LocalItemTemplate AcquisitionFilm()=>EquipmentSelectionTests.Items.Get(EquipmentSelectionTests.Pants)! with
        {WornSlot=15,OzmaFilmVariants=new(2,7,19)};
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) AcquisitionState()
    {
        var state=EquipmentSelectionTests.Fixture();
        var empty=EquipmentSelectionTests.Match(state.Account,LocalItemRules.WithItems(state.Assets,[]));
        return(empty.Account,empty.Assets);
    }
    private static Task OzmaOrdinaryAcquisition()
    {
        var (account,assets)=AcquisitionState();var film=AcquisitionFilm();
        foreach(uint quality in new uint[]{1,2,333,999999998})
        {
            var grant=new LocalAssetGrant(film,1,new(quality,45));
            var first=LocalAssetMutations.PlanGrant(account,assets,grant);
            var second=LocalAssetMutations.PlanGrant(account,assets,grant);
            var item=LocalItemRules.All(first).Single();
            Check.True(item.Raw119[114] is 2 or 7 or 19,"New Ozma film must carry an actual declared variant ID");
            Check.Bytes([0,0,0,0],item.Raw119.AsSpan(115,4).ToArray());
            Check.Bytes(item.Raw119.ToArray(),LocalItemRules.All(second).Single().Raw119.ToArray());
            Check.Equal(quality,item.Attributes.QualitySeed);Check.Equal(film,item.Template);
            Check.True(LocalItemRules.OrdinaryNew(item));Check.True(LocalItemRules.SupportedNew(item));
            var restored=JsonSerializer.Deserialize<LocalItemAsset>(JsonSerializer.Serialize(item))!;
            Check.True(LocalItemRules.Same(item,restored));Check.Equal(film,restored.Template);
        }
        foreach(byte selected in new byte[]{2,7,19})
        {
            var raw=new byte[119];raw[114]=selected;
            var granted=LocalAssetMutations.PlanGrant(account,assets,new LocalAssetGrant(film,1,new(123456,45),[..raw]));
            var item=LocalItemRules.All(granted).Single();
            Check.Equal(selected,item.Raw119[114]);Check.True(LocalItemRules.SupportedNew(item));
        }
        // Old untyped materials and unrelated equipment keep their exact core;
        // metadata is an acquisition capability, never an inferred target effect.
        var legacy=film with {OzmaFilmVariants=null};
        var plain=LocalAssetMutations.PlanGrant(account,assets,new LocalAssetGrant(legacy,1,new(123456,45)));
        Check.Equal((byte)0,LocalItemRules.All(plain).Single().Raw119[114]);
        Check.True(LocalItemRules.All(assets).IsEmpty);
        return Task.CompletedTask;
    }
    private static Task OzmaAcquisitionRefusals()
    {
        var (account,assets)=AcquisitionState();var film=AcquisitionFilm();
        foreach(var (offset,value) in new (int,byte)[]{(114,3),(115,7),(39,1)})
        {
            var raw=new byte[119];raw[114]=7;raw[offset]=value;
            Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,assets,
                new LocalAssetGrant(film,1,new(123456,45),[..raw])));
            Check.Equal(value,raw[offset]);
        }
        var unknown=film with {OzmaFilmVariants=null};var selectedRaw=new byte[119];selectedRaw[114]=7;
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,assets,
            new LocalAssetGrant(unknown,1,new(123456,45),[..selectedRaw])));
        var weapon=EquipmentSelectionTests.Items.Get(EquipmentSelectionTests.Weapon)! with {OzmaFilmVariants=new(2,7,19)};
        Check.True(!LocalItemRules.ValidTemplate(weapon));
        Check.True(!LocalItemRules.ValidTemplate(film with {MinimumLevel=99}));
        Check.True(!LocalItemRules.ValidTemplate(film with {WornSlotIsNative=false}));
        Check.True(!LocalItemRules.ValidTemplate(film with {WornSlot=16}));
        Check.True(!LocalItemRules.ValidTemplate(film with {MythologyHash=new('A',64),MythologyOptions=3}));
        Check.True(!LocalItemRules.ValidTemplate(film with {OzmaFilmVariants=new(0,7,19)}));
        Check.True(!LocalItemRules.ValidTemplate(film with {OzmaFilmVariants=new(2,2,19)}));
        return Task.CompletedTask;
    }
    internal static Task OzmaAcquisitionRegistration()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([400170163,100110736]);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([400170163,100110736]);
        var source=templates.Get(400170163)!;var unrelated=templates.Get(100110736)!;
        templates.PrepareGm(400170163);var gm=templates.GetGm(400170163)!;
        templates.RegisterOzmaFilmVariants(catalog,[400170163,100110736]);
        var expected=new LocalOzmaFilmVariants(1,2,3);
        Check.Equal(source with {OzmaFilmVariants=expected},templates.Get(400170163));
        Check.Equal(gm with {OzmaFilmVariants=expected},templates.GetGm(400170163));
        Check.Equal(unrelated,templates.Get(100110736));
        templates.RegisterGiftTemplates([source]);templates.Prepare([400170163]);templates.PrepareGm(400170163);
        Check.Equal(source with {OzmaFilmVariants=expected},templates.Get(400170163));
        Check.Equal(gm with {OzmaFilmVariants=expected},templates.GetGm(400170163));
        Check.Throws<InvalidDataException>(()=>templates.RegisterGiftTemplates([source with {OzmaFilmVariants=new(1,2,4)}]));
        var late=new LocalPvfItemTemplates(provider);late.Prepare([400170163]);
        late.RegisterOzmaFilmVariants(catalog,[400170163]);late.PrepareGm(400170163);
        Check.Equal(expected,late.GetGm(400170163)!.OzmaFilmVariants);
        var old=EquipmentSelectionTests.Asset(EquipmentSelectionTests.Pants,0,9) with {Template=source};
        Check.True(!LocalItemRules.Same(old,old with {Template=source with {OzmaFilmVariants=expected}}),
            "A same-hash metadata addition must not widen strict saved asset equality");
        return Task.CompletedTask;
    }
}
