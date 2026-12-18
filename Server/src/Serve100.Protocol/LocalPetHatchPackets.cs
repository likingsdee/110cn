namespace Serve100.Protocol;

public static class LocalPetHatchPackets
{
    public const ushort Opcode=102;
    // AF044 UI04AA3D70 resolves list and slot; captured native request076400 is list7/slot100.
    public static (byte List,ushort Slot) Read(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);byte list=reader.U8();ushort slot=reader.U16();reader.End();return(list,slot);}
    // 033AF680 unconditionally pops list7 pending; no success payload. Zero error reaches the no-dialog return in04D6C980.
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,0,0];
}
