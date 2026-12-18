using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen raid lobby sources. NPC locations anchor an explicit local
/// spawn policy; they are not claimed to be native player arrival coordinates.</summary>
public sealed class LocalRaidLobbyCatalog(PvfResourceProvider resources,LocalRaidResourceCatalog raids) : ILocalRaidLobbyCatalog
{
    public const string QuestPath="etc/enterablespecialchannel.etc";
    private const int Budget=1024*1024;
    private readonly object _gate=new();
    private ImmutableArray<LocalRaidLobbyDefinition> _lobbies;
    public ImmutableArray<LocalRaidLobbyDefinition> Lobbies
    {get{lock(_gate)return _lobbies.IsDefault?throw new InvalidOperationException("Raid lobbies must be prepared before use"):_lobbies;}}
    public LocalRaidLobbyDefinition? Get(byte raidType)=>Lobbies.FirstOrDefault(row=>row.RaidType==raidType);
    public int Prepare()
    {
        lock(_gate)
        {
            if(!_lobbies.IsDefault)return _lobbies.Length;
            raids.Prepare();var townIndex=resources.ReadIndex("town",Budget);var npcIndex=resources.ReadIndex("npc",Budget);
            string quests=resources.ReadText(QuestPath,Budget);
            var ready=ImmutableArray.CreateBuilder<LocalRaidLobbyDefinition>();
            foreach(var raid in raids.Definitions)
            {
                var sources=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase){{raid.Path,raid.Hash}};
                string Read(string path)
                {string text=resources.ReadText(path,Budget);sources[path]=resources.Probe(path).Sha256;return text;}
                sources[QuestPath]=resources.Probe(QuestPath).Sha256;
                if(!townIndex.Entries.TryGetValue(checked((int)raid.WaitingTown),out string? townPath))
                    throw new InvalidDataException("Raid town is missing from its native index");
                byte recruitArea=raid.Type==1?(byte)3:(byte)1;
                byte waitArea=raid.Type==1?(byte)4:(byte)2;
                string town=Read(townPath);var recruit=Area(town,recruitArea);var waiting=Area(town,waitArea);
                if(raid.WaitingArea!=waitArea||recruit.Level!=waiting.Level||raid.WaitingNpcs.Length!=2)
                    throw new InvalidDataException("Raid lobby and waiting declarations disagree");
                uint recruitNpc=raid.WaitingNpcs[0],startNpc=raid.WaitingNpcs[1];
                string Npc(uint id)
                {
                    if(!npcIndex.Entries.TryGetValue(checked((int)id),out string? path))
                        throw new InvalidDataException("Raid lobby NPC is missing from its index");
                    return Read(path);
                }
                string first=Npc(recruitNpc),second=Npc(startNpc);
                if(raid.Type==0)
                {
                    if(Role(second,"start raid")!=0)
                        throw new InvalidDataException("Raid lobby NPC roles do not match Anton");
                }
                else if(raid.Type==1)
                {
                    if(Role(first,"create raid")!=1||Role(second,"start raid")!=1)
                        throw new InvalidDataException("Raid lobby NPC roles do not match Luke");
                }
                else
                {
                    uint createValue=raid.Type is 2 or 3?1U:raid.Type;
                    if(Role(first,"create raid")!=createValue||Role(first,"enter raid zone")!=raid.Type
                        ||Role(second,"start raid")!=raid.Type)
                        throw new InvalidDataException("Raid lobby NPC roles do not match its declared raid");
                }
                // Preserve/check phase variants as dependencies even though the
                // recruiting projection uses the base map before admission.
                foreach(string path in waiting.Variants)
                {
                    var placements=TownNpcPlacements.Read(Read(path));
                    if(placements.Count(row=>row.Id==startNpc)!=1)
                        throw new InvalidDataException("Raid waiting variant lacks its unique start NPC");
                }
                var recruitPoint=Spawn(checked((ushort)raid.WaitingTown),recruitArea,Read(recruit.Map),recruitNpc);
                var waitPoint=Spawn(checked((ushort)raid.WaitingTown),waitArea,Read(waiting.Map),startNpc);
                var singleWaitPoint=raid.Type==2?Spawn(checked((ushort)raid.WaitingTown),33,Read(Area(town,33).Map),startNpc):null;
                var deck=raid.Type==3?Spawn(checked((ushort)raid.WaitingTown),3,Read(Area(town,3).Map),20480):null;
                var tailStart=raid.Type==3?DungeonStartArea(checked((ushort)raid.WaitingTown),4,resources.ReadText(AreaMap(town,4),Budget)):null;
                var headStart=raid.Type==3?DungeonStartArea(checked((ushort)raid.WaitingTown),5,resources.ReadText(AreaMap(town,5),Budget)):null;
                string key=raid.Type switch {0=>"anton",1=>"luke",2=>"fiendwar",3=>"prey",6=>"siroco",_=>"ozma"};
                byte channelType=raid.Type switch {0=>(byte)23,1=>(byte)32,2=>(byte)45,3=>(byte)50,6=>(byte)67,_=>(byte)76};
                ushort quest=Quest(quests,key);
                string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
                    sources.Select(row=>row.Key.ToLowerInvariant()+":"+row.Value)))));
                byte maxParties=PartyLimit(raid.NativeRules,checked((byte)raid.Type),raid.MaximumMembers);
                var definition=new LocalRaidLobbyDefinition(checked((byte)raid.Type),channelType,
                    recruit.Level,quest,recruitPoint,waitPoint,recruitNpc,startNpc,raid.MinimumMembers,raid.MaximumMembers,
                    !raid.SingleEntryCost.IsEmpty,!raid.HardEntryCost.IsEmpty,hash)
                    {PreyDeck=deck,PreyTailStartArea=tailStart,PreyHeadStartArea=headStart,SingleWaitingPoint=singleWaitPoint,
                        MaximumParties=maxParties,
                        HardMaximumParties=raid.HardMaximumParties>0?raid.HardMaximumParties:maxParties,
                        NormalEntryCosts=raid.EntryCost.Select(cost=>new LocalRaidEntryCost(cost.Item,cost.Count)).ToImmutableArray(),
                        SingleEntryCosts=raid.SingleEntryCost.Select(cost=>new LocalRaidEntryCost(cost.Item,cost.Count)).ToImmutableArray(),
                        HardEntryCosts=raid.HardEntryCost.Select(cost=>new LocalRaidEntryCost(cost.Item,cost.Count)).ToImmutableArray()};
                if(!LocalRaidLobbyRules.Valid(definition))throw new InvalidDataException("Raid lobby exceeds supported native identity bounds");
                ready.Add(definition);
            }
            _lobbies=ready.ToImmutable();return _lobbies.Length;
        }
    }
    internal sealed record LobbyArea(string Map,byte Level,ImmutableArray<string> Variants);
    internal static byte PartyLimit(string text,byte type,byte maximumMembers)
    {
        int declarations=Matches(text,@"^\s*\[RAID PARTY MAX\]").Count;
        var rows=Matches(text,@"^\s*\[RAID PARTY MAX\]\s*(\d+)\s*(?=\[|$)");
        // Prey has no RAID PARTY MAX declaration: the local policy allocates
        // its resource member capacity in four-slot groups. Siroco/Ozma use
        // their explicit native declaration (8 / 3 in the matched source).
        if(declarations==0&&type is 0 or 1 or 2 or 3&&maximumMembers is >0 and <=40)return checked((byte)((maximumMembers+3)/4));
        if(declarations!=1||rows.Count!=1||!byte.TryParse(rows[0].Groups[1].Value,out byte result)||result is 0 or >10)
            throw new InvalidDataException("Raid party count is missing, ambiguous or outside the native group bound");
        return result;
    }
    internal static string AreaMap(string text,byte id)
    {
        var areas=Matches(text,@"^\s*\[area\]\s*(\d+)\s+`([^`]+)`(.*?)^\s*\[/area\]")
            .Where(row=>uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)&&value==id).ToArray();
        if(areas.Length!=1)throw new InvalidDataException("Raid town has a missing or duplicate deck area");
        return MapPath(areas[0].Groups[2].Value);
    }
    internal static LocalTownRectangle DungeonStartArea(ushort town,byte area,string map)
    {
        var sections=Matches(map,@"^\s*\[dungeon start area\]\s*\r?\n\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*(?=\[|\z)");
        if(sections.Count!=1||!ushort.TryParse(sections[0].Groups[1].Value,out ushort x)||!ushort.TryParse(sections[0].Groups[2].Value,out ushort y)
            ||!ushort.TryParse(sections[0].Groups[3].Value,out ushort w)||!ushort.TryParse(sections[0].Groups[4].Value,out ushort h)
            ||w==0||h==0||x+w>short.MaxValue||y+h>short.MaxValue)
            throw new InvalidDataException("Raid deck map lacks a valid dungeon start area rectangle");
        return new(town,area,x,y,w,h);
    }
    internal static LobbyArea Area(string text,byte id)
    {
        var areas=Matches(text,@"^\s*\[area\]\s*(\d+)\s+`([^`]+)`(.*?)^\s*\[/area\]")
            .Where(row=>uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)&&value==id).ToArray();
        if(areas.Length!=1)throw new InvalidDataException("Raid town has a missing or duplicate lobby area");
        var area=areas[0];var levels=Matches(area.Groups[3].Value,@"^\s*\[need level\]\s*(\d+)\s*(?=\[|$)");
        if(levels.Count!=1||!byte.TryParse(levels[0].Groups[1].Value,out byte level))
            throw new InvalidDataException("Raid lobby has no unambiguous minimum level");
        var phases=Matches(area.Groups[3].Value,@"^\s*\[phase\](.*?)^\s*\[/phase\]");
        if(phases.Count>1)throw new InvalidDataException("Raid lobby has duplicate phase declarations");
        var variants=phases.Count==0?ImmutableArray<string>.Empty:
            Regex.Matches(phases[0].Groups[1].Value,"`([^`]+)`").Select(row=>MapPath(row.Groups[1].Value)).ToImmutableArray();
        return new(MapPath(area.Groups[2].Value),level,variants);
    }
    internal static string MapPath(string path)
    {
        path=path.Replace('\\','/');
        if(!path.StartsWith("map/",StringComparison.OrdinalIgnoreCase)&&!path.StartsWith("commonmap/",StringComparison.OrdinalIgnoreCase))path="map/"+path;
        if(path.Length>512||path.Contains(':')||path.Any(char.IsControl)||!path.EndsWith(".map",StringComparison.OrdinalIgnoreCase)
            ||path.Split('/').Any(row=>row is "" or "." or ".."))throw new InvalidDataException("Raid map path leaves its resource namespace");
        return path;
    }
    internal static ushort Quest(string text,string key)
    {
        var sections=Matches(text,@"^\s*\[entarable quest by channel\](.*?)^\s*\[/entarable quest by channel\]");
        if(sections.Count!=1)throw new InvalidDataException("Raid channel quest section is absent or ambiguous");
        var values=Matches(sections[0].Groups[1].Value,@"^\s*\["+Regex.Escape(key)+@"\]\s*(\d+)\s*(?=\[|$)");
        if(values.Count!=1||!ushort.TryParse(values[0].Groups[1].Value,out ushort quest)||quest is 0 or >=30000)
            throw new InvalidDataException("Raid channel quest is absent or exceeds its bound");
        return quest;
    }
    internal static LocalTownPoint Spawn(ushort town,byte area,string map,uint npc)
    {
        var placements=TownNpcPlacements.Read(map).Where(row=>row.Id==npc).ToArray();
        if(placements.Length!=1||placements[0].X<80)throw new InvalidDataException("Raid lobby has no unique representable NPC anchor");
        // Local policy: 80px left of the declared NPC, same Y, direction5.
        // NPC facing is not repurposed as the player's direction.
        return new(town,area,checked((ushort)(placements[0].X-80)),placements[0].Y,5);
    }
    private static uint Role(string text,string tag)
    {
        var sections=Matches(text,@"^\s*\[role\](.*?)^\s*\[/role\]");
        if(sections.Count!=1)throw new InvalidDataException("Raid NPC role section is missing or ambiguous");
        var rows=Matches(sections[0].Groups[1].Value,@"`\["+Regex.Escape(tag)+@"\]`\s+(\d+)(?=\s|$)");
        return rows.Count==1&&uint.TryParse(rows[0].Groups[1].Value,out uint value)?value:
            throw new InvalidDataException("Raid NPC role is missing or ambiguous: "+tag);
    }
    private static MatchCollection Matches(string text,string pattern)
    {
        if(text.Length is 0 or >Budget)throw new InvalidDataException("Raid lobby resource exceeds its preparation budget");
        return Regex.Matches(text,pattern,RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    }
}
