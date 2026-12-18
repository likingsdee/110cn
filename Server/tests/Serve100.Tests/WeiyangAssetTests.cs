using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangAssetTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang assets use native containers and preserve old JSON",Containers);
        yield return ("Weiyang saved template and option facts survive JSON value equality",RoundTrip);
        yield return ("Weiyang incomplete or misplaced instances cannot enter ordinary acquisition",Invalid);
        yield return ("Weiyang complete moves preserve identity and enforce native color slots",Moves);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("Actual PVF Weiyang creation metadata prepares all registered odd and compass templates",Actual);}
    private static LocalItemTemplate Template(LocalItemKind kind=LocalItemKind.WeiyangOdd)=>new(101,kind,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
        {WeaponQualification=LocalWeaponQualification.None,Weiyang=kind==LocalItemKind.WeiyangOdd?new(0,2,"[sealing]"):new(0,2,"",1,201)};
    private static LocalItemAsset Odd()=>new(Guid.NewGuid(),Template(),1,47,0,
        new(1,0){WeiyangOdd=new(new(6,-30,0),null,null,null)},ImmutableArray.Create(new byte[119]),[]);
    private static LocalAssetsSnapshot Assets(params LocalItemAsset[] rows)=>new(Guid.NewGuid(),1,1,0,[]){Items=rows.ToImmutableArray()};
    private static Task Containers()
    {
        var row=Odd();var assets=Assets(row);
        Check.True(LocalItemRules.ValidTemplate(row.Template));
        Check.True(!LocalItemRules.ValidTemplate(row.Template with{GuardianGem=true}));
        Check.True(LocalItemRules.Position(row,assets));
        Check.True(LocalItemRules.SharedLocation(48));Check.True(!LocalItemRules.SharedLocation(47));
        Check.Equal((byte)47,LocalItemRules.BagLocation(row.Template));
        Check.Equal((ushort)99,LocalItemRules.BagLastSlot(row.Template,assets));
        var ordinary=new LocalItemTemplate(102,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('B',64));
        Check.True(!JsonSerializer.Serialize(ordinary).Contains("Weiyang",StringComparison.Ordinal));
        Check.True(!JsonSerializer.Serialize(new LocalItemAttributes(0,0)).Contains("Weiyang",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
    private static Task RoundTrip()
    {
        var row=Odd();var restored=JsonSerializer.Deserialize<LocalItemAsset>(JsonSerializer.Serialize(row))!;
        Check.True(LocalItemRules.Same(row,restored));
        LocalItemRules.Validate(restored,Assets(restored));
        Check.Equal(-30,restored.Attributes.WeiyangOdd!.First!.Value);
        Check.True(LocalWeiyangAssetRules.SupportedNew(row));
        Check.True(!LocalItemRules.OrdinaryNew(row));
        Check.True(LocalItemRules.SupportedNew(row));
        return Task.CompletedTask;
    }
    private static Task Invalid()
    {
        var row=Odd();var assets=Assets(row);
        foreach(byte list in new byte[]{0,2,3,12,44,45,48})Check.True(!LocalItemRules.Position(row with {Location=list},assets));
        Check.True(!LocalItemRules.Position(row with {Slot=100},assets));
        Check.True(LocalItemRules.Position(row with {Slot=200},assets));
        Check.True(!LocalItemRules.Position(row with {Slot=201},assets));
        var virtualRow=row with {Template=row.Template with {FirstBagSlot=100,LastBagSlot=199,Weiyang=new(1,2,"[sealing]",MountingMask:2)},
            Attributes=row.Attributes with {WeiyangOdd=new(new(6,50,1),null,null,null)},Slot=100};
        Check.True(LocalItemRules.ValidTemplate(virtualRow.Template));
        foreach(ushort slot in new ushort[]{100,199,201,203})Check.True(LocalItemRules.Position(virtualRow with {Slot=slot},assets));
        foreach(ushort slot in new ushort[]{0,99,200,204,208,209})Check.True(!LocalItemRules.Position(virtualRow with {Slot=slot},assets));
        Check.True(!LocalItemRules.ValidTemplate(row.Template with {Weiyang=null}));
        Check.True(!LocalItemRules.ValidTemplate(row.Template with {Weiyang=row.Template.Weiyang! with {NativeSubType=2}}));
        Check.True(!LocalWeiyangAssetRules.SupportedNew(row with {Attributes=row.Attributes with {WeiyangOdd=null}}));
        Check.True(!LocalWeiyangAssetRules.SupportedNew(row with {Attributes=row.Attributes with {WeiyangOdd=new(new(135,1,0),null,null,null)}}));
        Check.True(!LocalWeiyangAssetRules.SupportedNew(row with {Attributes=row.Attributes with {WeiyangOdd=new(new(6,0,0),null,null,null)}}));
        Check.True(!LocalWeiyangAssetRules.SupportedNew(row with {Raw119=row.Raw119.SetItem(80,1)}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangAssetRules.RequireUnchanged(assets,assets with {Items=[]}));
        var normal=row with {Template=new(103,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64)),Location=0,Slot=65};
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(normal,Assets(normal)));
        return Task.CompletedTask;
    }
    private static Task Moves()
    {
        var row=Odd();var assets=Assets(row);var owner=assets.Owner;
        var character=new LocalCharacter(1,0,"未央",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('A',64));
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var request=new LocalAssetMove(1,47,0,row.Template.TemplateId,1,47,200,0,0,uint.MaxValue,0,0);
        var plan=LocalWeiyangMoveRules.Plan(account,assets,request);
        Check.Equal(row.InstanceId,plan.Assets.Items.Single().InstanceId);Check.Equal((ushort)200,plan.Assets.Items.Single().Slot);
        Check.True(LocalItemRules.Same(row,plan.Assets.Items.Single() with {Slot=row.Slot}));
        LocalWeiyangMoveRules.Validate(account,assets,plan);
        var sealedSource=row with {Attributes=row.Attributes with {Binding=1},Raw119=row.Raw119.SetItem(13,1)};
        var unseal=LocalWeiyangMoveRules.Plan(account,assets with {Items=[sealedSource]},request).Assets.Items.Single();
        Check.Equal(row.InstanceId,unseal.InstanceId);Check.Equal((byte)0,unseal.Attributes.Binding);Check.Equal((byte)0,unseal.Raw119[13]);
        Check.Equal(row.Attributes.WeiyangOdd,unseal.Attributes.WeiyangOdd);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Plan(account,assets,request with {DestinationSlot=201}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Plan(account,assets,request with {DestinationList=3}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Plan(account,assets,request with {SourceTemplate=999}));
        var locked=assets with {Items=[row with {Attributes=row.Attributes with {Locked=true}}]};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Plan(account,locked,request));
        var forged=plan with {Assets=plan.Assets with {Gold=1}};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangMoveRules.Validate(account,assets,forged));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var odd=new LocalWeiyangOddCatalog(provider);var dungeons=new LocalWeiyangDungeonCatalog(provider);
        var catalog=new LocalWeiyangAssetCatalog(provider,odd,dungeons);
        Check.Throws<InvalidOperationException>(()=>catalog.Get(400410171));
        Check.Equal(693,catalog.Prepare());Check.Equal(693,catalog.Prepare());
        foreach(var compass in dungeons.Compasses)
        {
            var template=catalog.Get(compass.ItemId)!;Check.True(LocalItemRules.ValidTemplate(template));
            Check.Equal(LocalItemKind.WeiyangCompass,template.Kind);Check.Equal(compass.DungeonId,template.Weiyang!.DungeonId);
        }
        Check.Equal((byte)0,catalog.Get(400410171)!.Weiyang!.NativeSubType);
        Check.Equal((ushort)100,catalog.Get(400410000)!.FirstBagSlot);
        Check.True(catalog.Get(400410010) is null);
        return Task.CompletedTask;
    }
}
