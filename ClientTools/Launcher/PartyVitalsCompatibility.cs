using static Native;

// Native server flow only; the old runtime patch installer has been removed.
internal static class PartyVitalsCompatibility
{
    internal const int Site=0x36811FB,End=0x3681208;
    internal const string Original="E8B02B90008B983C0400008BFB";
    internal static readonly (int Rva,string Bytes)[] Anchors=
    [
        (Site,Original),
        (0x3F83DB0,"488D4150C3"),
        (0x3F83230,"488B81D0060000C3"),
        (0x3C76390,"4883EC28488B01BA03000000FF90880F0000"),
        (0x3C77970,"4883EC28488B01BA03000000FF90880F0000"),
        (0x5079770,"4D3BC17C038BC2C3"),
        (0x5079720,"660F6ED2660F6ED9")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var (rva,bytes) in Anchors)
            if(read(rva,bytes.Length/2)?.SequenceEqual(Convert.FromHexString(bytes))!=true)
                throw new InvalidDataException("队伍血蓝条入口版本不匹配。");
    }
}

internal static partial class Program
{
    static bool PartyVitalsReady(Target target)=>target.NativePartyVitalsVerified;
    static void CheckNativePartyVitals(Target target)
    {
        if(!target.SceneCompat)return; // Wait for the paired native image/layout to finish loading.
        var bytes=Read(target.Handle,target.Base+PartyVitalsCompatibility.Site,PartyVitalsCompatibility.Original.Length/2);
        if(bytes is null)return;
        if(!bytes.SequenceEqual(Convert.FromHexString(PartyVitalsCompatibility.Original)))
            throw new InvalidDataException("Native party vitals verification requires the original unpatched HUD entry.");
        if(target.NativePartyVitalsVerified)return;
        PartyVitalsCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
        target.NativePartyVitalsVerified=true;
        Log("PARTY_NATIVE_VITALS_VERIFIED pid="+target.Process.Id+"; original HUD bytes verified; party vitals memory patch disabled; UI=NOT_OBSERVED");
    }
}
