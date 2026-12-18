using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// etc/brightemblem_chn.etc declares destination first, followed by all source aliases.
public sealed class LocalEmblemUpgradeCatalog(PvfResourceProvider provider,LocalEmblemSocketCatalog sockets):ILocalEmblemUpgradeCatalog
{
    public const string SourcePath="etc/brightemblem_chn.etc";
    public const uint TicketTemplate=LocalEmblemUpgradeRules.TicketTemplate;
    private readonly IReadOnlyDictionary<uint,uint> _destinations=ParseText(provider.ReadText(SourcePath,1024*1024));
    public int MappingCount=>_destinations.Count;
    public bool TryResolve(uint embedded,uint material,out uint destination)
    {
        destination=0;
        if(!_destinations.TryGetValue(embedded,out uint first)||!_destinations.TryGetValue(material,out uint second)||first!=second)
            return false;
        destination=first;return true;
    }
    public int EmblemColor(uint template)=>sockets.EmblemColor(template);
    public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>sockets.EquipmentSocketTypes(wornSlot);
    public bool IsTicket(uint template)=>template==TicketTemplate;
    public static IReadOnlyDictionary<uint,uint> ParseText(string text)
    {
        var section=Regex.Match(text,@"\[bright emblem info\](?<body>[\s\S]*?)\[/bright emblem info\]",RegexOptions.IgnoreCase);
        if(!section.Success)throw new InvalidDataException("Bright emblem upgrade resource has no info block");
        if(Regex.Replace(section.Groups["body"].Value,@"\d+|\s+","").Length!=0)
            throw new InvalidDataException("Bright emblem upgrade resource has unsupported tokens");
        var values=Regex.Matches(section.Groups["body"].Value,@"\d+").Select(match=>checked((uint)uint.Parse(match.Value))).ToArray();
        var destinations=new Dictionary<uint,uint>();int at=0,groups=0;
        while(at<values.Length)
        {
            if(values.Length-at<2)throw new InvalidDataException("Bright emblem upgrade group is truncated");
            uint count=values[at++],destination=values[at++];
            if(count is 0 or >256||destination==0||count>values.Length-at)
                throw new InvalidDataException("Bright emblem upgrade group is invalid");
            for(uint i=0;i<count;i++)
            {
                uint source=values[at++];
                if(source==0||source==destination||!destinations.TryAdd(source,destination))
                    throw new InvalidDataException("Bright emblem upgrade source is invalid or repeated");
            }
            groups++;
        }
        if(groups==0||groups>256||destinations.Count==0)
            throw new InvalidDataException("Bright emblem upgrade catalog is empty or exceeds its bound");
        return destinations;
    }
}

