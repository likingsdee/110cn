using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Acquisition/storage only; original disguise and legacy-opening effects stay in the resource.</summary>
public static class LocalPvfCashDisguiseTemplates
{
    public static bool IsSupported(uint id)=>id is 490708126 or 490708133 or 490708134;
    internal static void RequireDefinition(uint id,string definition)
    {
        string type=id switch {490708126=>"`[random disguise]` 0",490708133=>"`[random upgradable legacy]` 1",490708134=>"`[material]` 1",
            _=>throw new InvalidDataException("Disguise grant template is not supported")};
        if(CommerceResourceTexts.Section(definition,"stackable type").Trim()!=type
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[account]`"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1")
            throw new InvalidDataException("Disguise grant requires the matched account-bound resource shape");
        foreach(Match tag in Regex.Matches(definition,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$"))
            if(Regex.IsMatch(tag.Groups[1].Value,@"(?i)expiration|expiry|usable period|avatar|creature|artifact|package|contract|required skill|purchase|limit count"))
                throw new InvalidDataException("Disguise grant requires unsupported acquisition metadata");
    }
    public static LocalItemTemplate Parse(uint id,string definition,string hash)
    {
        RequireDefinition(id,definition);
        string raw=CommerceResourceTexts.Section(definition,"stack limit").Trim();
        uint limit=uint.MaxValue;
        if(raw.Length!=0 && (!uint.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out limit)||limit==0))
            throw new InvalidDataException("Disguise grant stack limit is invalid");
        // Native stack enums 0x31 (disguise) and 0x1C (legacy) use the consumption range;
        // the numeric parameter after the PVF type name does not select the bag category.
        bool material=id==490708134;
        var result=new LocalItemTemplate(id,LocalItemKind.Stackable,(ushort)(material?121:65),(ushort)(material?176:120),ushort.MaxValue,limit,0,1,ushort.MaxValue,hash);
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Disguise grant template is invalid");
        return result;
    }
}
