using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalGuildCatalog(PvfResourceProvider resources):ILocalGuildCatalog
{
    private LocalGuildDefinition? _definition;
    public LocalGuildDefinition Definition=>_definition??=Parse(resources.ReadText("etc/guild.etc",1024*1024));
    public static LocalGuildDefinition Parse(string text)
    {
        var values=Regex.Matches(text,@"(?im)^\s*\[guild create cost\]\s*\r?\n\s*(\d+)\s*(?:\r?\n|$)");
        if(values.Count!=1||!uint.TryParse(values[0].Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint gold)||gold==0)
            throw new InvalidDataException("Guild creation resource must contain exactly one positive gold cost");
        return new(gold,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
}
