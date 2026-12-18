internal static class PartyVitalsSelfTests
{
    internal static int Run()
    {
        try
        {
            var entries=PartyVitalsCompatibility.Anchors;
            byte[]? Read(int rva,int size)=>Convert.FromHexString(entries.Single(row=>row.Rva==rva).Bytes);
            PartyVitalsCompatibility.Validate(Read);int passed=1;
            foreach(var entry in entries)
            {
                foreach(bool missing in new[]{false,true})
                {
                    byte[] changed=Convert.FromHexString(entry.Bytes);changed[0]^=1;
                    bool rejected=false;
                    try { PartyVitalsCompatibility.Validate((rva,size)=>rva==entry.Rva?(missing?null:changed):Read(rva,size)); }
                    catch(InvalidDataException){rejected=true;}
                    if(!rejected)throw new Exception("Modified or missing original entry accepted");
                    passed++;
                }
            }
            Console.WriteLine($"PartyVitalsSelfTests {passed}/{passed}; native entries required; runtime installer removed; no game process used");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
