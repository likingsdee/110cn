internal static class OculusExitCompatibility
{
    internal static readonly (int Rva,string Bytes)[] Entries=
    [
        (0x4D3302A,"E871815B01"),
        (0x4D32DE1,"E84AD60000"),
        (0x4D41FC3,"E868E4FFFF")
    ];
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        foreach(var entry in Entries)
            if(read(entry.Rva,5)?.SequenceEqual(Convert.FromHexString(entry.Bytes))!=true)
                throw new InvalidDataException("Native Oculus exit requires the original return display and input calls.");
    }
    internal static int SelfTest()
    {
        foreach(var entry in Entries)
        {
            var site=SceneCompatSites.Values.Single(row=>row.Rva==entry.Rva);
            if(site.Expected!=entry.Bytes||site.Stub.Length!=0)throw new InvalidDataException("Native return calls must occupy unpatched reserved slots");
        }
        ValidateOriginal((rva,_)=>Convert.FromHexString(Entries.Single(entry=>entry.Rva==rva).Bytes));
        foreach(bool absent in new[]{false,true})
        {
            bool rejected=false;
            try{ValidateOriginal((_,_)=>absent?null:new byte[5]);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Modified native return call accepted");
        }
        Console.WriteLine("PASS Native Oculus exit original calls required; fallback bridges and selector removed; no game process used.");return 0;
    }
}
