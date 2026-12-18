// Shared by the allocating launcher and the independently validating resource tool.
internal static class SceneCompatLayout
{
    internal const int SlotBytes=0x200,AllocationBytes=0x10000;
    internal const int ActorRaw8Offset=64*SlotBytes,Experience32Offset=67*SlotBytes;
    // Reserved slots keep the independently paired experience offsets stable.
    // Empty code is mandatory here: these original calls are never patched.
    internal static readonly int[] OriginalOnlyRvas=
    [0x34071BD,0x34071CD,0x34075A8,0x34075C7,0x34075E6,0x3407605,0x3407627,
     0x3407648,0x340766A,0x340768C,0x34076AE,0x34076D0,0x3408354,0x3408373,
     0x3408392,0x34083B1,0x34083D0,0x34083F6,0x3408418,0x34080F6,0x34088B0,
     0x25CAD46,0x25CAD76,0x4D3302A,0x4D32DE1,0x4D41FC3,0x33EEE0F,0x33EE201,
     0x34022A7,0x3418486,0x33EE1D7,0x33EE1EB,0x33EE1F8];

    internal static void Validate(IReadOnlyList<(int Rva,string Expected,string Stub,int Target)> sites)
    {
        if(sites.Count>AllocationBytes/SlotBytes||sites.Select(site=>site.Rva).Distinct().Count()!=sites.Count
            ||sites.Any(site=>Convert.FromHexString(site.Stub).Length>SlotBytes
                ||(site.Stub.Length==0)!=OriginalOnlyRvas.Contains(site.Rva)))
            throw new InvalidDataException("Scene compatibility allocation exceeds its fixed layout");
        foreach(var anchor in new[]{(Call:0x375209B,Offset:ActorRaw8Offset),(Call:0x33FB3EB,Offset:Experience32Offset)})
        {
            var indices=Enumerable.Range(0,sites.Count).Where(index=>sites[index].Rva==anchor.Call).ToArray();
            if(indices.Length!=1||indices[0]*SlotBytes!=anchor.Offset)
                throw new InvalidDataException("Scene compatibility anchor differs from the paired experience layout");
        }
    }
}
