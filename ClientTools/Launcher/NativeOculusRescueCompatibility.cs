// The verified native call is mandatory; the former compatibility code is removed.
internal static class NativeOculusRescueCompatibility
{
    internal const int CellRva=0x25CAD46;
    internal const string CellBytes="E875770000";
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        if(read(CellRva,5)?.SequenceEqual(Convert.FromHexString(CellBytes))!=true)
            throw new InvalidDataException("Native Oculus rescue requires its original call.");
    }
    internal static int SelfTest()
    {
        var site=SceneCompatSites.Values.Single(row=>row.Rva==CellRva);
        if(site.Expected!=CellBytes||site.Stub.Length!=0||site.Target!=0x25D24C0)
            throw new InvalidDataException("Native rescue must occupy an unpatched reserved slot");
        ValidateOriginal((rva,count)=>rva==CellRva&&count==5?Convert.FromHexString(CellBytes):null);
        Reject(()=>ValidateOriginal((_,_)=>null));
        Reject(()=>ValidateOriginal((_,_)=>new byte[5]));
        Console.WriteLine("PASS Native Oculus rescue original call required; compatibility creator/default writer removed; modified bytes rejected; no game process used.");
        return 0;
    }
    private static void Reject(Action action)
    {try{action();}catch(InvalidDataException){return;}throw new Exception("Modified native rescue call accepted");}
}
