using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalMarriageResources
{
    public static LocalMarriageBonuses Read(PvfResourceProvider provider)=>Parse(
        provider.ReadText("etc/weddingsystem.etc",1024*1024),
        provider.ReadText("decoration/coupleroomiteminfo.etc",1024*1024));

    internal static LocalMarriageBonuses Parse(string wedding,string room)
    {
        var ring=HighestTier(wedding,"wedding ring buff",0,byte.MaxValue);
        var housing=HighestTier(room,"couple room buff",1,int.MaxValue);
        return new((byte)ring.Threshold,(uint)housing.Threshold,ring.Effects,housing.Effects);
    }

    private static (int Threshold,ImmutableDictionary<string,int> Effects) HighestTier(string source,string section,int minimum,int maximum)
    {
        string body=CommerceResourceTexts.Block(source,section);
        var tokens=Regex.Matches(body,@"`[^`\r\n]*`|\S+");
        int position=0,previous=minimum-1;
        var effects=ImmutableDictionary.CreateBuilder<string,int>(StringComparer.Ordinal);
        InvalidDataException Invalid()=>new($"Invalid marriage buff table [{section}] at token {position}");
        int Number()=>position<tokens.Count&&int.TryParse(tokens[position++].Value,NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,out int value)?value:throw Invalid();
        while(position<tokens.Count)
        {
            int threshold=Number(),count=Number();
            if(threshold<=previous||threshold>maximum||count<=0||count>(tokens.Count-position)/2)throw Invalid();
            effects.Clear();
            for(int i=0;i<count;i++)
            {
                string name=tokens[position++].Value;
                if(name.Length<3||name[0]!='`'||name[^1]!='`'||string.IsNullOrWhiteSpace(name[1..^1])||
                    !effects.TryAdd(name[1..^1],Number()))throw Invalid();
            }
            previous=threshold;
        }
        if(effects.Count==0)throw Invalid();
        return (previous,effects.ToImmutable());
    }
}
