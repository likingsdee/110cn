using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>Wire DTO for one S2C class0/433 combination group.</summary>
public sealed record LocalComboWireGroup(ushort RootSkillId,ushort[] ChildSkillIds);

/// <summary>
/// S2C class0/433 (dark knight combination skill bar)
/// notification.
///
/// Byte layout decoded from the unpacked client handler FUN_1433d4990:
///   U8 commit
///   U8 pageCount
///   per page: U8 pageIndex, U8 rootCount,
///             per root: U16 rootSkillId, U8 childCount, childCount x U16 childSkillId
///
/// pageIndex is a page selector on the client (FUN_143da0d40 writes
/// [client+0x8de8] with no range check, and FUN_143f7a270 indexes the page
/// array at 0x20 stride), so it must stay inside the client's page array. A
/// release build that walked pages 0..5 crashed at page index 5 reading an
/// out-of-range page vector, therefore every group is published on page 0.
///
/// commit != 0 makes the handler run FUN_143f79e40 (rebuild each page root's
/// children from the value PVF [combo set] copied into the skill object at
/// creation) and then refresh UI window 0x373. commit = 0 skips both.
/// </summary>
public static class LocalComboPackets
{
    public const ushort Opcode=433;
    /// <summary>The client's own upload of the six chains it currently shows.</summary>
    public const ushort UploadOpcode=500;
    public const byte CommitMarker=1;
    /// <summary>
    /// Commit off: FUN_143f79e40 (the PVF [combo set] rebuild) is skipped, so the
    /// child list carried by the body stays authoritative on the skill object.
    /// </summary>
    public const byte TrimMarker=0;
    public const byte DefaultPageIndex=0;

    /// <summary>
    /// One page carrying every group. The client attaches each root's child
    /// list to the live skill object (FUN_143f6e670; capacity defaults to 6 via
    /// FUN_1439da530) and then, with commit set, rebuilds them from PVF.
    /// </summary>
    public static byte[] Combinations(IReadOnlyList<LocalComboWireGroup> groups,
        byte commit=CommitMarker,byte pageIndex=DefaultPageIndex)
    {
        if(groups.Count==0 || groups.Count>byte.MaxValue)throw new ProtocolException("Invalid combination group count");
        var body=new List<byte>(4+groups.Count*5) {commit,1,pageIndex,checked((byte)groups.Count)};
        Span<byte> id=stackalloc byte[2];
        foreach(var group in groups)
        {
            if(group.ChildSkillIds.Length>byte.MaxValue)throw new ProtocolException("Invalid combination sequence length");
            BinaryPrimitives.WriteUInt16LittleEndian(id,group.RootSkillId);
            body.Add(id[0]);body.Add(id[1]);
            body.Add(checked((byte)group.ChildSkillIds.Length));
            foreach(ushort child in group.ChildSkillIds)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(id,child);
                body.Add(id[0]);body.Add(id[1]);
            }
        }
        return body.ToArray();
    }

    /// <summary>
    /// C2S class1/500: the client uploading the combination bar it currently
    /// shows. Captured body (49 bytes):
    ///   00 06  76 00 04 [2E 00 08 00 4D 00 6B 00]  77 00 03 [...]  ...  00
    /// -> U8 commit, U8 groupCount, then per group U16 root, U8 childCount,
    ///    childCount x U16 child. Note this is flat: unlike S2C 433 there is no
    ///    page index, so the group count is the second byte itself.
    /// The capture carries one trailing 00 after the last group, so trailing
    /// bytes are tolerated instead of failing the whole upload.
    /// </summary>
    public static LocalComboWireGroup[] ReadChains(ReadOnlySpan<byte> body)
    {
        if(body.Length<2)throw new ProtocolException("Combination chain body is truncated");
        int count=body[1],at=2;
        if(count==0 || count>MaximumGroups)throw new ProtocolException("Combination chain group count is out of range");
        var groups=new LocalComboWireGroup[count];
        for(int i=0;i<count;i++)
        {
            if(at+3>body.Length)throw new ProtocolException("Combination chain group is truncated");
            ushort root=BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
            int children=body[at+2];at+=3;
            if(children>MaximumChildren || at+children*2>body.Length)
                throw new ProtocolException("Combination chain sequence is out of range");
            var kids=new ushort[children];
            for(int k=0;k<children;k++)kids[k]=BinaryPrimitives.ReadUInt16LittleEndian(body[(at+k*2)..]);
            at+=children*2;
            groups[i]=new(root,kids);
        }
        return groups;
    }
    public static string DescribeChains(IReadOnlyList<LocalComboWireGroup> groups)=>
        string.Join(";",groups.Select(g=>g.RootSkillId+":"+string.Join(",",g.ChildSkillIds)));
    private const int MaximumGroups=6,MaximumChildren=6;
}
