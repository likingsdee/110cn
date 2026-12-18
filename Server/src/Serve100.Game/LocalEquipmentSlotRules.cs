namespace Serve100.Game;

public static class LocalEquipmentSlotRules
{
    // The matched PVF terminal quests are the durable unlock facts. Deriving
    // this projection also repairs characters that used tickets before actor
    // synchronization carried the mask, without another debit or saved owner.
    // Native earring is bit4, not bit2 (PVF reward argument2 is an ordinal).
    public static byte UnlockMask(LocalQuestState quests)
    {
        byte mask=0;
        if(quests.Cleared.GetValueOrDefault((ushort)649)!=0)mask|=0x01;
        if(quests.Cleared.GetValueOrDefault((ushort)650)!=0)mask|=0x02;
        if(quests.Cleared.GetValueOrDefault((ushort)2636)!=0)mask|=0x10;
        return mask;
    }
}
