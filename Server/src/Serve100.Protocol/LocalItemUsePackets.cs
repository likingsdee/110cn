namespace Serve100.Protocol;

public static class LocalItemUsePackets
{
    // Native list0 ordinary consumables and shortcut sources use the same U16 slot.
    public static bool ConsumableSlot(ushort slot)=>slot is >=3 and <=8 or >=65 and <=120;
}
