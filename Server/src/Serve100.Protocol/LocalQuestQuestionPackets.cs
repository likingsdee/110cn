using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalQuestAnswerDto(ushort Id,byte Answer);
public static class LocalQuestQuestionPackets
{
    // Native RVA0302CA8A..0302CADE: echo33,U16 quest,U8 zero,U8 answer.
    // This is distinct from the ordinary increment/zero trigger writer.
    public static LocalQuestAnswerDto ReadAnswer(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6||BinaryPrimitives.ReadUInt16LittleEndian(body)!=33||body[4]!=0)
            throw new ProtocolException("Question answer boundary mismatch");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),body[5]);
    }
    public static ushort ReadCandidateId(ReadOnlySpan<byte> body)
    {
        if(body.Length<4||BinaryPrimitives.ReadUInt16LittleEndian(body)!=33)
            throw new ProtocolException("Quest callback identity boundary mismatch");
        return BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
    }
}
