using System.Text;

namespace Serve100.Protocol;

public sealed record Client110FriendRow(byte Server, ushort OnlineUid, string Name, byte Level, uint Job,
    byte GrowType, byte Status);
public sealed record Client110FriendRequest(byte Server, string Name);

public static class Client110FriendPackets
{
    public const ushort AddOpcode = 290;
    public const ushort RemoveOpcode = 119;
    public const ushort ListNoticeOpcode = 273;
    public const int MaximumNameBytes = 19;
    public const int MaximumRows = 64;
    private static readonly Encoding NameEncoding = CreateNameEncoding();

    public static Client110FriendRequest ReadAdd(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        _ = reader.U16(); // Online UID hint; character identity is resolved by the name and group.
        byte server = reader.U8();
        string name = ReadName(ref reader);
        reader.End();
        return new(server, name);
    }

    public static Client110FriendRequest ReadRemove(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        string first = ReadName(ref reader);
        byte server = reader.U8();
        string last = ReadName(ref reader);
        reader.End();
        return (first.Length, last.Length) switch
        {
            (0, > 0) when server == 0 => new(server, last),
            (> 0, 0) when server != 0 => new(server, first),
            _ => throw new ProtocolException("Invalid 110CN friend removal fields")
        };
    }

    public static byte[] FriendList(bool full, IReadOnlyList<Client110FriendRow> rows)
    {
        if (rows.Count > MaximumRows)
            throw new ProtocolException("Too many 110CN friends");
        var writer = new PacketWriter().I32(full ? 0 : 1).I32(rows.Count);
        foreach (var row in rows)
        {
            // Neutral values for optional invitation, group and channel-detail fields.
            writer.U8(row.Server).U16(row.OnlineUid).Block(EncodeName(row.Name))
                .U8(row.Level).U32(row.Job).U8(row.GrowType).U8(0).U32(0).U8(0)
                .U8(row.Status).U32(0);
        }
        return writer.Bytes();
    }

    public static byte[] FriendRemoved(byte server, string name)
        => new PacketWriter().I32(2).I32(1).U8(server).Block(EncodeName(name)).Bytes();

    public static byte[] AddReply(bool accepted) => accepted ? [1] : [0, 4, 0];

    public static byte[] RemoveReply(string? removed)
        => removed is null ? [0, 75, 0] : new PacketWriter().U8(1).U32(1).Block(EncodeName(removed)).Bytes();

    private static string ReadName(ref PacketReader reader)
    {
        try
        {
            string name = NameEncoding.GetString(reader.Block(MaximumNameBytes));
            if (name.Contains('\0')) throw new ProtocolException("Invalid 110CN friend name");
            return name;
        }
        catch (DecoderFallbackException)
        {
            throw new ProtocolException("Invalid 110CN friend name encoding");
        }
    }

    private static byte[] EncodeName(string name)
    {
        try
        {
            var bytes = NameEncoding.GetBytes(name);
            if (bytes.Length is < 1 or > MaximumNameBytes || name.Contains('\0'))
                throw new ProtocolException("Invalid 110CN friend name");
            return bytes;
        }
        catch (EncoderFallbackException)
        {
            throw new ProtocolException("Invalid 110CN friend name encoding");
        }
    }

    private static Encoding CreateNameEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
}
