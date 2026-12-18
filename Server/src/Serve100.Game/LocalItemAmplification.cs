namespace Serve100.Game;

/// <summary>Complete acquisition state, distinct from the native visible
/// unidentified sentinel. Does not select an ability or enable drop rolls.</summary>
public static class LocalItemAmplificationRules
{
    public static bool Complete(byte type,ushort value)=>type==0?value==0
        :(type is >=1 and <=4 or >=0x81 and <=0x84)&&value>0;
    public static byte VisibleType(byte type)=>(type&0x80)!=0?(byte)0x80:type;
    public static ushort VisibleValue(byte type,ushort value)=>(type&0x80)!=0?(ushort)0:value;
}
