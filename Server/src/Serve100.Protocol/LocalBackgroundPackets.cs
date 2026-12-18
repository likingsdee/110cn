namespace Serve100.Protocol;

public sealed record LocalBackgroundSelection(byte Group,ushort Id);
public sealed record LocalBackgroundWireEntry(byte Group,ushort Id,int ExpiresAt);
public static class LocalBackgroundPackets
{
    public const ushort SelectOpcode=1724,SnapshotOpcode=1767;
    public static LocalBackgroundSelection ReadSelection(ReadOnlySpan<byte> body)
    {
        if(body.Length!=3)throw new ProtocolException("Background selection requires one group and one short ID");
        var reader=new PacketReader(body);byte group=reader.U8();ushort id=reader.U16();reader.End();
        if(group>1||id>short.MaxValue)throw new ProtocolException("Background group or signed ID is unsupported");
        return new(group,id);
    }
    public static byte[] Snapshot(byte selectedGroup,ushort selectedId,IReadOnlyList<LocalBackgroundWireEntry> owned)
    {
        if(selectedGroup>1||selectedId>short.MaxValue||owned.Count>64
            ||owned.Any(row=>row is null||row.Group!=1||row.Id>short.MaxValue||row.ExpiresAt!=0)
            ||owned.Select(row=>row.Id).Distinct().Count()!=owned.Count
            ||selectedGroup==1&&!owned.Any(row=>row.Id==selectedId))
            throw new ProtocolException("Background projection is outside its verified permanent account catalog");
        var writer=new PacketWriter().U8(selectedGroup).U16(selectedId).U8(checked((byte)owned.Count));
        foreach(var row in owned)writer.U8(row.Group).U16(row.Id).I32(row.ExpiresAt);
        return writer.Bytes();
    }
}
