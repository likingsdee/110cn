namespace Serve100.Game;

// Native100 inventory38 owns two56-slot pages: medals0..55 and guardian gems56..111.
public static class LocalMedalInventory
{
    public const byte Location=38;
    public const ushort FirstSlot=0,LastSlot=55;
    public const ushort FirstGemSlot=56,LastGemSlot=111;
    public static bool IsMedal(LocalItemTemplate template)
        =>template is {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:32};
    public static bool Slot(ushort slot)=>slot<=LastSlot;
    public static bool IsGuardianGem(LocalItemTemplate template)=>template.GuardianGem;
    public static bool Owns(LocalItemTemplate template)=>IsMedal(template)||IsGuardianGem(template);
    public static bool Slot(LocalItemTemplate template,ushort slot)=>IsMedal(template)?Slot(slot)
        :IsGuardianGem(template)&&slot is >=FirstGemSlot and <=LastGemSlot;
    public static bool GuardianGemId(uint id)=>id is >=90001 and <=90123&&id%10 is >=1 and <=3;
    public static bool ValidGuardianGem(LocalItemTemplate template)=>template is
        {Kind:LocalItemKind.Stackable,StackLimit:1000,FirstBagSlot:65,LastBagSlot:120,
            MinimumLevel:1,UsableJobs:ushort.MaxValue,WornSlotIsNative:false,CashPackage:false,CashPackageReward:false,
            PvfGiftItem:false,AccountAfterFirstTrade:false,InitialSealed:false,ResourceExpiration:null,
            FateCollection:false,AccountCommonInventory:false,PetConsumable:false,CharmEnergy:false,
            RelativeLifetimeSeconds:0,DailyDeletion:false,WeeklyDeletionDay:null,FatigueTimeMonthlyDeletion:false}
        &&GuardianGemId(template.TemplateId)&&template.TradePolicy is null;
    // Keep historical template metadata and receipts intact. The native
    // destination is derived here, not from their old ordinary-bag interval.
    public static bool GrantDestination(LocalItemTemplate template,byte location,ushort slot)
        =>location==Location&&Owns(template)&&Slot(template,slot)
            ||location==0&&LocalSharedMaterialRules.GrantSlot(template,slot);
}
