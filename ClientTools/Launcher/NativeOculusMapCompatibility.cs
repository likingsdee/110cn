// The verified native call is mandatory; the former compatibility code is removed.
internal static class NativeOculusMapCompatibility
{
    internal const int TailRva=0x25CAD76;
    internal const string TailBytes="E82504D203";
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        if(read(TailRva,5)?.SequenceEqual(Convert.FromHexString(TailBytes))!=true)
            throw new InvalidDataException("Native Oculus map requires its original call.");
    }
    internal static int SelfTest()
    {
        var site=SceneCompatSites.Values.Single(row=>row.Rva==TailRva);
        if(site.Expected!=TailBytes||site.Stub.Length!=0||site.Target!=0x62EB1A0)
            throw new InvalidDataException("Native map must occupy an unpatched reserved slot");
        ValidateOriginal((rva,count)=>rva==TailRva&&count==5?Convert.FromHexString(TailBytes):null);
        Reject(()=>ValidateOriginal((_,_)=>null));
        Reject(()=>ValidateOriginal((_,_)=>new byte[5]));
        Console.WriteLine("PASS Native Oculus map original call required; compatibility creator/default writer removed; modified bytes rejected; no game process used.");
        return 0;
    }
    private static void Reject(Action action)
    {try{action();}catch(InvalidDataException){return;}throw new Exception("Modified native map call accepted");}
}
