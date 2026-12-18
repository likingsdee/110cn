using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalEmblemUpgradeTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem upgrade1788 parses native29-byte fields and exact ACK bodies",Packets);
        yield return("Emblem upgrade catalog reads the bright emblem destination groups",CatalogRules);
        yield return("Emblem upgrade commits one material and ticket and replaces only the selected equipment socket",Transaction);
        yield return("Emblem upgrade rejects wrong property socket ticket and malformed requests without debit",Rejections);
    }
    private sealed class Catalog:ILocalEmblemUpgradeCatalog
    {
        public bool TryResolve(uint embedded,uint material,out uint destination)
        {
            destination=0;
            if(embedded is not (2500031u or 2500032u or 2500033u)||material is not (2500032u or 2500034u))return false;
            if(embedded is 2500033&&material==2500034){destination=490706339;return true;}
            if(embedded is 2500031 or 2500032&&material==2500032){destination=490706338;return true;}
            return false;
        }
        public int EmblemColor(uint template)=>template is 490706338 or 490706339 or 2500032 or 2500034?1:0;
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>wornSlot==17?[1]:[];
        public bool IsTicket(uint template)=>template==490706394;
    }
    private sealed class SocketCatalog:ILocalEmblemCatalog
    {
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>wornSlot==17?[1]:[];
        public int EmblemColor(uint template)=>template is 2500032 or 2500031 or 490706338?1:0;
        public bool IsEquipmentSocketDevice(LocalItemTemplate template)=>template.TemplateId==2749124;
    }
    private static LocalItemTemplate TargetTemplate=>new(100230670,LocalItemKind.Equipment,9,64,17,1,50,100,ushort.MaxValue,Hash){WornSlotIsNative=true};
    private static LocalItemTemplate MaterialTemplate=>new(2500032,LocalItemKind.Stackable,289,360,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate TicketTemplate=>new(490706394,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate DeviceTemplate=>new(2749124,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
    private static Task Packets()
    {
        var body=new byte[32];body[0]=0xA5;BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13),10);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17),1);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21),90);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(25),75);
        var request=LocalEmblemUpgradePackets.Read(body);
        Check.Equal(10,request.TargetSlot);Check.Equal(1,request.Socket);Check.Equal(90,request.MaterialSlot);Check.Equal(75,request.TicketSlot);
        Check.Bytes([1,0,0,0,0,10,0,0,0],LocalEmblemUpgradePackets.Accepted(10));Check.Bytes([0,4,0],LocalEmblemUpgradePackets.Rejected());
        var logical=body[..29];Check.Equal(10,LocalEmblemUpgradePackets.Read(logical).TargetSlot);
        foreach(var bad in new[]{body[..28],body[..31],body.Append((byte)1).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalEmblemUpgradePackets.Read(bad));
        return Task.CompletedTask;
    }
    private static Task CatalogRules()
    {
        var mappings=LocalEmblemUpgradeCatalog.ParseText("[bright emblem info]\n2 490706338 2500031 2500032 1 490706339 2500034\n[/bright emblem info]");
        Check.Equal(3,mappings.Count);Check.Equal(490706338u,mappings[2500031u]);Check.Equal(490706339u,mappings[2500034u]);
        foreach(string bad in new[]{"[bright emblem info]\n[/bright emblem info]",
            "[bright emblem info]\n2 490706338 2500031\n[/bright emblem info]",
            "[bright emblem info]\n1 490706338 2500031 2500031\n[/bright emblem info]",
            "[bright emblem info]\n1 490706338 2500031 bad\n[/bright emblem info]"})
            Check.Throws<InvalidDataException>(()=>LocalEmblemUpgradeCatalog.ParseText(bad));
        return Task.CompletedTask;
    }
    private static async Task<(Fixture F,LocalItemAsset Target,LocalItemAsset Material,LocalItemAsset Ticket)> Seed()
    {
        var f=await New("emblem-upgrade");var grants=new[]{
            new LocalAssetGrant(TargetTemplate,1,new LocalItemAttributes(700001,50)),
            new LocalAssetGrant(MaterialTemplate,2,new(0,0)),
            new LocalAssetGrant(TicketTemplate,1,new(0,0)),
            new LocalAssetGrant(DeviceTemplate,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        await f.Save(f.Account.Selected!,granted);
        var schema=new SocketCatalog();long now=2000000000;
        var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==100230670);
        var device=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==2749124);
        var socketPlan=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,new LocalEquipmentSocketCommand(1,target.Slot,0,device.Slot),schema,now);
        using(var write=await f.AssetsStore.PrepareEquipmentSocketAsync(f.Account,f.Assets,socketPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==100230670);
        var material=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==2500032);
        var emblemPlan=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,new LocalEquipmentEmblemCommand(2,target.Slot,0,
            [new LocalEmblemSlot(material.Slot,1,0)]),schema,now);
        using(var write=await f.AssetsStore.PrepareEquipmentEmblemAsync(f.Account,f.Assets,emblemPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        return(f,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==100230670),
            LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==2500032),
            LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==490706394));
    }
    private static async Task Transaction()
    {
        var(f,target,material,ticket)=await Seed();long now=2000000000;
        var request=new LocalEmblemUpgradeCommand(1,target.Slot,0,material.Slot,ticket.Slot);
        var plan=LocalEmblemUpgradeRules.Plan(f.Account,f.Assets,request,new Catalog(),now);
        LocalEmblemUpgradeRules.ValidatePlan(f.Account,f.Assets,plan);
        Check.Equal(2500032u,plan.OldEmblem);Check.Equal(490706338u,plan.NewEmblem);
        Check.Equal(490706338,BinaryPrimitives.ReadInt32LittleEndian(LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==100230670).Raw119.AsSpan(61,4)));
        Check.Equal(0u,LocalItemRules.All(plan.Assets).SingleOrDefault(row=>row.Template.TemplateId==2500032)?.Count??0);
        Check.Equal(0u,LocalItemRules.All(plan.Assets).SingleOrDefault(row=>row.Template.TemplateId==490706394)?.Count??0);
        var executor=new LocalEmblemUpgradeExecutor(f.AssetsStore,new Catalog(),new FoundationExecutor(),()=>now);
        var outcome=(LocalEmblemUpgradeOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.Equal(LocalEmblemUpgradeStatus.Used,outcome.Result);
        Check.Equal(490706338,BinaryPrimitives.ReadInt32LittleEndian(LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==100230670).Raw119.AsSpan(61,4)));
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.TemplateId is not (2500032 or 490706394)));
    }
    private static async Task Rejections()
    {
        var(f,target,material,ticket)=await Seed();var catalog=new Catalog();long now=2000000000;
        var request=new LocalEmblemUpgradeCommand(1,target.Slot,0,material.Slot,ticket.Slot);
        Check.Throws<InvalidDataException>(()=>LocalEmblemUpgradeRules.Plan(f.Account,f.Assets,request with {Socket=1},catalog,now));
        Check.Throws<InvalidDataException>(()=>LocalEmblemUpgradeRules.Plan(f.Account,f.Assets,request with {MaterialSlot=ticket.Slot},catalog,now));
        Check.Throws<InvalidDataException>(()=>LocalEmblemUpgradeRules.Plan(f.Account,f.Assets,request with {TicketSlot=material.Slot},catalog,now));
        var wrong=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==2500032?row with {Template=row.Template with {TemplateId=2500034}}:row));
        Check.Throws<InvalidDataException>(()=>LocalEmblemUpgradeRules.Plan(f.Account,wrong,request,catalog,now));
        var noTicket=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==490706394?row with {Attributes=row.Attributes with {Locked=true}}:row));
        Check.Throws<InvalidDataException>(()=>LocalEmblemUpgradeRules.Plan(f.Account,noTicket,request,catalog,now));
        var result=(LocalEmblemUpgradeOutcome)f.Apply(await new LocalEmblemUpgradeExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now)
            .ExecuteAsync(request with {Socket=1},f.Context,default)).Outcome!;
        Check.Equal(LocalEmblemUpgradeStatus.Rejected,result.Result);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==2500032).Count);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==490706394).Count);
    }
}


