namespace Serve100.Protocol;
public static class LocalSevenBuffPackets
{
    // Common adapter consumes success/U16 error, then03389E53 consumes one
    // additional local-error byte. This response is four bytes, not three.
    public static byte[] Unsupported()=>[0,0,0,0];
    public static void ReadApplied(ReadOnlySpan<byte> body)
    {if(!ReadKnownReport(body))throw new ProtocolException("This service report belongs to a different effect owner");}
    public static bool ReadKnownReport(ReadOnlySpan<byte> body)
    {
        // 037E5DDA..5E1C: action1 U16,74B zero-initialized structure
        // with only its leading U16 set to the service slot3.
        if(body.Length!=76||body[1]!=0||body[3]!=0)
            throw new ProtocolException("Character service report requires the native76-byte body");
        foreach(byte value in body[4..])if(value!=0)throw new ProtocolException("Seven-buff opaque report bytes differ from the native sender");
        if(body[0]==1&&body[2]==3)return true;
        // Matched037E5160 and037EA590 report HP/MP under separate owners.
        // Recognize their real grammar without consuming the slot3 allowance.
        if(body[2]==4&&body[0] is 1 or 4)return false;
        throw new ProtocolException("Unverified character service action or slot");
    }
}
