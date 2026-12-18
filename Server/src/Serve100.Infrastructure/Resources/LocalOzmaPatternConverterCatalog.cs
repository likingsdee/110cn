using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public static class LocalOzmaPatternConverterCatalog
{
    private const uint DeviceId=490021213;
    internal const string TablePath="etc/epicitemconverterozmaver.cos";

    public static (uint Device,int Count,ImmutableArray<uint> Patterns) Read(PvfResourceProvider pvf)
        =>Read(new CommerceResourceTexts(pvf));
    internal static (uint Device,int Count,ImmutableArray<uint> Patterns) Read(CommerceResourceTexts resources)
    {
        var item=new GiftResourceScript(resources.Text(resources.Resolve("stackable",DeviceId)));
        if(item.Section("stackable type")!="`[town and dungeon]` 0"
            ||item.Section("action type")!="`[ozma dedicated converter]`"
            ||item.Section("action usable place")!="`[village]` `[seria room]` `[dont use assult]`")
            throw new InvalidDataException("Ozma converter lacks its town-only native action");
        var patterns=Parse(resources.Text(TablePath));
        foreach(uint id in patterns)
            if(resources.TryResolve("stackable",id) is null)throw new InvalidDataException("Ozma converter pattern is absent");
        return (DeviceId,3,patterns);
    }

    internal static ImmutableArray<uint> Parse(string definition)
    {
        // The COS is an indented text resource with inline tags and one optional terminating NUL.
        const string grammar=@"\A\s*\[epic item converter table\]\s*\[group\]\s*\[index\]\s+3\s*\[material count\]\s+3\s*\[type\]\s+`stackable`\s*\[item list\]\s*(?<id>[1-9]\d*)\s+(?<id>[1-9]\d*)\s+(?<id>[1-9]\d*)\s*\[/item list\]\s*\[/group\]\s*\[/epic item converter table\]\s*\x00?\z";
        var match=Regex.Match(definition,grammar,RegexOptions.CultureInvariant);
        if(!match.Success)throw new InvalidDataException("Ozma converter requires its complete three-pattern group");
        var ids=match.Groups["id"].Captures.Select(c=>uint.TryParse(c.Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
            &&id!=DeviceId?id:throw new InvalidDataException("Invalid Ozma converter pattern")).ToImmutableArray();
        if(ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Repeated Ozma converter pattern");
        return ids;
    }
}
