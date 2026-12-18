using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public static class LocalRaidOzmaGuideNavigation
{
    public static bool ReadSourceFlag(byte raidType,LocalRaidMode mode,uint dungeon,string text)
    {
        if(raidType!=7||!(mode==LocalRaidMode.Guide&&dungeon==400001553||mode==LocalRaidMode.Normal&&dungeon==100000603))return false;
        const RegexOptions options=RegexOptions.Multiline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
        if(text.Length>1024*1024||Regex.Matches(text,@"^\s*\[move map even enemy\]\s*$",options,TimeSpan.FromSeconds(1)).Count!=1
            ||!Regex.IsMatch(text,@"^\s*\[move map even enemy\][ \t]*\r?\n[ \t]*1[ \t]*\r?$",options,TimeSpan.FromSeconds(1)))
            throw new InvalidDataException($"Ozma {mode} {dungeon} requires its one actual positive move-map-even-enemy source declaration");
        return true;
    }
}
