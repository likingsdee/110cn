internal static class ItemRawCompatibility
{
    internal const int ReaderRva=0x5078CC0,ClassifierRva=0x30D8D90,FailureCounterRva=0x5078620;
    internal static readonly int[] Sites=[0x33E9385,0xB79B86];
    // C1B772 native type lookup, both resource families, raw cursor and remaining counter.
    internal static readonly (int Rva,string Bytes)[] Signatures=
    [
        (ReaderRva,"48895C24084889742410574883EC20488B1DEA5A58058BF2448BC2488BD3E81D664001"),
        (FailureCounterRva,"4883EC28290D8A6158057967"),
        (ClassifierRva,"40574883EC208BF9E883ADA40084C00F85AB010000"),
        (0x30D8DF2,"488B0D8FE0150741B0018BD7E88D71EE01488BD84885C0"),
        (0x30D8E57,"83BBD8070000250F85CF000000488B5C2430B82F0000004883C4205FC3"),
        (0x30D8E74,"488B0D15E0150741B0018BD7E80B71EE01488BD84885C0"),
        (0x30D8EF1,"83BBBC070000447510488B5C2430B8300000004883C4205FC3")
    ];
    internal static void ValidateRegistry(IReadOnlyList<(int Rva,string Expected,string Stub,int Target)> sites)
    {
        var readers=sites.Where(site=>site.Stub==Stubs.ItemRaw119).ToArray();
        if(readers.Length!=Sites.Length||Sites.Any(rva=>readers.Count(site=>site.Rva==rva)!=1)
            ||readers.Any(site=>site.Target!=ReaderRva))
            throw new InvalidDataException("Legacy item rows are limited to ground drops and compass details");
    }
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        var failures=new List<string>();
        foreach(var (rva,bytes) in Signatures)
        {
            var actual=read(rva,bytes.Length/2);
            if(actual?.SequenceEqual(Convert.FromHexString(bytes))!=true)
                failures.Add($"rva={rva:X} expected={bytes} actual={(actual is null?"UNREADABLE":Convert.ToHexString(actual))}");
        }
        if(failures.Count>0)
            throw new InvalidDataException("Native item raw classifier/cursor version mismatch: "+string.Join("; ",failures));
    }
    internal static byte[] Build(long image)=>Bind(Convert.FromHexString(Stubs.ItemRaw119),image);
    internal static byte[] Bind(byte[] template,long image)
    {
        var code=template.ToArray();
        if(code.Length>SceneCompatLayout.SlotBytes)throw new InvalidDataException("Item raw code exceeds its existing scene slot");
        foreach(var (marker,rva,expectedCount) in new[]{(0x1111111111111111L,ReaderRva,2),(0x2222222222222222L,0xA5FE7B4,3),
            (0x3333333333333333L,0xA5FE7C0,1),(0x4444444444444444L,ClassifierRva,1),(0x5555555555555555L,FailureCounterRva,1)})
        {
            byte[] pattern=BitConverter.GetBytes(marker),address=BitConverter.GetBytes(checked(image+rva));int count=0;
            for(int offset=0;offset<=code.Length-8;offset++)
                if(code.AsSpan(offset,8).SequenceEqual(pattern)){address.CopyTo(code,offset);offset+=7;count++;}
            if(count!=expectedCount)throw new InvalidDataException("Item raw native address placeholder mismatch");
        }
        return code;
    }
}
