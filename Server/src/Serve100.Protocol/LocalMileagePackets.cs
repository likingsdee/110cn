namespace Serve100.Protocol;

public static class LocalMileagePackets
{
    public static byte[] Snapshot(int balance,int byCashshop,int today)
    {
        if(balance<0||byCashshop<0||today<0)throw new ProtocolException("Mileage snapshot fields must be nonnegative signed I32 values");
        return new PacketWriter(13).U8(0).I32(balance).I32(byCashshop).I32(today).Bytes();
    }
}
