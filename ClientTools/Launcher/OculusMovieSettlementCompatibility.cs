using static Native;

// Native server flow only; the old runtime patch installer has been removed.
internal static class OculusMovieSettlementCompatibility
{
    internal static readonly (int Rva,string Bytes)[] Entries =
    [
        (0x33D9D10,"488BC4574881EC00010000"),
        (0x2B55BA0,"40534883EC20")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var entry in Entries)
            if(read(entry.Rva,entry.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(entry.Bytes))!=true)
                throw new InvalidDataException("洞察剧情与结算入口版本不匹配。");
    }
}

internal static partial class Program
{
    static bool OculusMovieReady(Target target)=>target.NativeOculusMovieVerified;
    static void CheckNativeOculusMovie(Target target)
    {
        if(!target.SceneCompat)return;
        foreach(var (rva,bytes) in OculusMovieSettlementCompatibility.Entries)
        {
            var actual=Read(target.Handle,target.Base+rva,bytes.Length/2);
            if(actual is null)return;
            if(!actual.SequenceEqual(Convert.FromHexString(bytes)))
                throw new InvalidDataException("Native Oculus movie verification requires the original unpatched entries.");
        }
        if(target.NativeOculusMovieVerified)return;
        target.NativeOculusMovieVerified=true;
        Log("OCULUS_NATIVE_MOVIE_VERIFIED pid="+target.Process.Id+"; original N31 and movie-update bytes verified; movie settlement memory patch disabled; UI=NOT_OBSERVED");
    }
}
