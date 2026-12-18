namespace Serve100.Game;

// Exact indexed controller and scene identities. These do not grant admission,
// prove dynamic form birth, or turn a source offset into authoritative actor HP.
public static class LocalRaidSirocoModeSource
{
    public static uint Controller(LocalRaidMode mode)=>mode switch
    {
        LocalRaidMode.Normal=>109011200,LocalRaidMode.Guide=>109012005,LocalRaidMode.Hard=>109011826,
        _=>throw new InvalidDataException("No verified Siroco controller for this mode")
    };
    public static uint BossMap(LocalRaidMode mode,uint dungeon)=>(mode,dungeon) switch
    {
        (LocalRaidMode.Normal,100000269)=>100000862,(LocalRaidMode.Normal,100000270)=>100000864,(LocalRaidMode.Normal,100000271)=>100000866,
        (LocalRaidMode.Guide,100000411)=>100001690,
        (LocalRaidMode.Hard,100000367)=>100001497,(LocalRaidMode.Hard,100000368)=>100001499,(LocalRaidMode.Hard,100000369)=>100001501,
        _=>throw new InvalidDataException("No verified Siroco final scene for this mode/dungeon")
    };
    public static bool IsFinal(LocalRaidMode mode,uint dungeon)=>mode switch
    {
        LocalRaidMode.Normal=>dungeon is 100000269 or 100000270 or 100000271,
        LocalRaidMode.Guide=>dungeon==100000411,
        LocalRaidMode.Hard=>dungeon is 100000367 or 100000368 or 100000369,
        _=>false
    };
}
