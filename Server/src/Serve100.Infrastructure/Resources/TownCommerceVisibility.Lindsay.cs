using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownCommerceVisibility
{
    private static readonly Regex IndentedVisibilityTag=new(
        @"(?im)^[ \t]+(?=\[(?:/?interact balloon message|visible trigger quest|hide trigger quest|upgrade|set invisible on proc|default npc visible)\])");

    private static bool HasDynamicNpcVisibility(string script,IReadOnlyList<GiftResourceScript.Field> fields)
    {
        // GiftResourceScript expects tags at column zero. Preserve the existing
        // visibility grammar for indented tags without changing other PVF readers.
        if(IndentedVisibilityTag.IsMatch(script))
            fields=new GiftResourceScript(IndentedVisibilityTag.Replace(script,"")).Fields;
        bool inBalloon=false;
        foreach(var field in fields)
        {
            switch(field.Name.ToLowerInvariant())
            {
                case "interact balloon message":
                    if(inBalloon)return true;
                    inBalloon=true;
                    break;
                case "/interact balloon message":
                    if(!inBalloon)return true;
                    inBalloon=false;
                    break;
                case "visible trigger quest" or "hide trigger quest":
                    // This condition selects the NPC's speech bubble. Map phases and quest
                    // visibility still decide whether the merchant itself is present.
                    if(!inBalloon)return true;
                    break;
                case "upgrade" or "set invisible on proc" or "default npc visible":
                    return true;
            }
        }
        return inBalloon;
    }
}
