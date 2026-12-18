using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWeiyangDungeonCatalog
{
    private static readonly string[] Roles=["common","follower","villain","boss"];
    private static ImmutableArray<LocalWeiyangBuffResource> ParseBuffs(Document doc)
    {
        string[] tokens=Tokens(doc.Text);int at=0;var rows=ImmutableArray.CreateBuilder<LocalWeiyangBuffResource>();var ids=new HashSet<int>();
        while(at<tokens.Length)
        {
            int first=at,id=Nonnegative(Integer(tokens[at++]));
            if(at>=tokens.Length||!ids.Add(id)||rows.Count>=1024)throw new InvalidDataException("Weiyang buff identity is incomplete or repeated");
            string kind=tokens[at++];
            if(kind=="Multi")
            {
                if(at>=tokens.Length)throw new InvalidDataException("Weiyang multi buff count is absent");
                int count=Integer(tokens[at++]);if(count is <1 or >32)throw new InvalidDataException("Weiyang multi buff count is invalid");
                for(int i=0;i<count;i++)
                {
                    if(at+3>tokens.Length||string.IsNullOrWhiteSpace(tokens[at++]))throw new InvalidDataException("Weiyang multi buff operands are incomplete");
                    _=Long(tokens[at++]);_=Long(tokens[at++]);
                }
                if(at>=tokens.Length)throw new InvalidDataException("Weiyang multi buff tail is absent");_=Long(tokens[at++]);
            }
            else
            {
                if(string.IsNullOrWhiteSpace(kind)||at+3>tokens.Length)throw new InvalidDataException("Weiyang buff operands are incomplete");
                _=Long(tokens[at++]);_=Long(tokens[at++]);_=Long(tokens[at++]);
            }
            rows.Add(new(id,kind,tokens.Skip(first+1).Take(at-first-1).ToImmutableArray(),doc.Source));
        }
        if(rows.Count==0)throw new InvalidDataException("Weiyang instance buff dictionary is empty");return rows.ToImmutable();
    }
    private static ImmutableArray<LocalWeiyangCompassOptionGroup> ParseCompassOptions(Document doc,HashSet<int> knownBuffs)
    {
        string body=Block(doc.Text,"compass");var groups=Blocks(body,"group");
        if(groups.Length is 0 or >128)throw new InvalidDataException("Weiyang compass option groups are empty or exceed capacity");
        if(!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ims)^\s*\[group\][ \t]*\r?\n?.*?^\s*\[/group\][ \t]*","")))
            throw new InvalidDataException("Weiyang compass option source has an unsupported or incomplete group");
        var result=ImmutableArray.CreateBuilder<LocalWeiyangCompassOptionGroup>();
        foreach(string group in groups)
        {
            string[] tokens=Tokens(group);
            if(tokens.Length<3||tokens.Length%2!=1||tokens.Length>513)throw new InvalidDataException("Weiyang compass option group is incomplete");
            var entries=ImmutableArray.CreateBuilder<LocalWeiyangBuffWeight>();
            foreach(var row in tokens.Skip(1).Chunk(2))
            {
                int id=Nonnegative(Integer(row[0]));if(!knownBuffs.Contains(id))throw new InvalidDataException("Weiyang compass option references an unknown buff");
                entries.Add(new(id,Weight(row[1])));
            }
            result.Add(new(Weight(tokens[0]),entries.ToImmutable()));
        }
        return result.ToImmutable();
    }
    // 本服 110 两套辟邪玉各自从稀有档调出至多一半权重，按原比例补给神器及以上。
    // 不增加每组总量，不开放原本不出货的品级，两个交易类型的权重互不挪用。
    internal static void BoostJadeQuality(ImmutableArray<LocalWeiyangDropEntry>.Builder entries)
    {
        foreach(uint first in new uint[]{400410171,400410178})
        {
            int rare=-1;ulong high=0;
            for(int i=0;i<entries.Count;i++)
            {
                var entry=entries[i];
                if(entry.ItemId==first)rare=i;
                else if(entry.ItemId>first&&entry.ItemId<=first+3)high=checked(high+entry.Weight);
            }
            if(rare<0||high==0)continue;
            ulong bonus=Math.Min(high,entries[rare].Weight)/2;
            if(bonus==0)continue;
            entries[rare]=entries[rare] with {Weight=entries[rare].Weight-bonus};
            ulong cumulative=0,paid=0;
            for(int i=0;i<entries.Count;i++)
            {
                var entry=entries[i];
                if(entry.ItemId<=first||entry.ItemId>first+3||entry.Weight==0)continue;
                cumulative+=entry.Weight;
                ulong target=(ulong)((UInt128)cumulative*bonus/high);
                entries[i]=entry with {Weight=checked(entry.Weight+(target-paid))};
                paid=target;
            }
        }
    }

    private static LocalWeiyangDropResources ParseDrops(Document doc,byte floor,Func<uint,bool> knownItem,bool boostJades)
    {
        var roles=ImmutableArray.CreateBuilder<LocalWeiyangMonsterDropGroups>();string remaining=doc.Text;
        foreach(string role in Roles)
        {
            string body=Block(doc.Text,role);var groups=ImmutableArray.CreateBuilder<LocalWeiyangDropGroup>();
            remaining=Regex.Replace(remaining,@"(?ims)^\s*\["+role+@"\][ \t]*\r?\n?.*?^\s*\[/"+role+@"\][ \t]*","");
            // Preserve group order and explicitly empty groups. The solo group is
            // a separate source, never folded into the general group.
            var matches=Regex.Matches(body,@"(?ims)^\s*\[(group(?: single play)?)\][ \t]*\r?\n?(.*?)^\s*\[/\1\][ \t]*");
            if(matches.Count is 0 or >32)throw new InvalidDataException("Weiyang monster drop groups are missing or exceed capacity");
            if(!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ims)^\s*\[(group(?: single play)?)\][ \t]*\r?\n?.*?^\s*\[/\1\][ \t]*","")))
                throw new InvalidDataException("Weiyang monster drop source has an unsupported or incomplete group");
            foreach(Match match in matches)
            {
                string[] tokens=Tokens(match.Groups[2].Value);
                if(tokens.Length%2!=0||tokens.Length>1024)throw new InvalidDataException("Weiyang drop item/weight pair is incomplete");
                var entries=ImmutableArray.CreateBuilder<LocalWeiyangDropEntry>();
                foreach(var row in tokens.Chunk(2))
                {
                    uint item=Identity(Long(row[0]));if(!knownItem(item))throw new InvalidDataException("Weiyang drop references an unknown item");
                    entries.Add(new(item,Weight(row[1])));
                }
                if(boostJades)BoostJadeQuality(entries);
                groups.Add(new(match.Groups[1].Value.ToLowerInvariant(),entries.ToImmutable()));
            }
            roles.Add(new(role,groups.ToImmutable()));
        }
        if(!string.IsNullOrWhiteSpace(remaining))throw new InvalidDataException("Unknown Weiyang drop role declaration");
        return new(floor,roles.ToImmutable(),doc.Source);
    }
    private static LocalWeiyangMapResource ParseMap(Document doc,uint id)
    {
        var values=Tokens(Block(doc.Text,"event monster position",true));
        if(values.Length%3!=0||values.Length>3*256)throw new InvalidDataException("Weiyang event position triples are incomplete or exceed capacity");
        var positions=values.Chunk(3).Select(row=>new LocalWeiyangEventPosition(Integer(row[0]),Integer(row[1]),Integer(row[2]))).ToImmutableArray();
        return new(id,positions,Block(doc.Text,"monster",true),doc.Source);
    }
    private static LocalWeiyangDungeonResource ParseDungeon(Document doc,uint id,Func<uint,LocalWeiyangMapResource> map,Func<uint,bool> knownMonster)
    {
        string text=doc.Text;string[] type=Tokens(Field(text,"dungeon type"));
        if(type.Length!=1||!type[0].StartsWith("miang devil palace",StringComparison.Ordinal))throw new InvalidDataException("Weiyang dungeon type is absent");
        var mazes=Regex.Split(text,@"(?im)^\s*\[maze info\][ \t]*\r?$").Skip(1).ToArray();
        if(mazes.Length is 0 or >256)throw new InvalidDataException("Weiyang maze count is invalid");
        var prepared=ImmutableArray.CreateBuilder<LocalWeiyangMazeResource>();
        foreach(string maze in mazes)
        {
            string[] size=Tokens(Field(maze,"size"));if(size.Length!=2)throw new InvalidDataException("Weiyang maze size is incomplete");
            int width=Integer(size[0]),height=Integer(size[1]);if(width is <1 or >256||height is <1 or >256||width*height>65536)throw new InvalidDataException("Weiyang maze size exceeds bounds");
            var greed=Tokens(Field(maze,"greed"));if(greed.Length!=1)throw new InvalidDataException("Weiyang maze gate declaration is invalid");
            string grid=Regex.Replace(greed[0],@"\s","");
            if(grid.Length!=width*height&&grid.Length!=2*width*height||grid.Any(c=>c is <'A' or >'P'))throw new InvalidDataException("Weiyang maze gate grid differs from its size");
            uint? chance=OptionalScalar(maze,"maze chance rate") is {} rate?(uint)Nonnegative(rate):null;
            string[] specs=Tokens(Block(maze,"map specification"));int at=0;var placements=ImmutableArray.CreateBuilder<LocalWeiyangMapPlacement>();
            while(at<specs.Length)
            {
                string kind=specs[at++];if(kind is not ("map" or "boss" or "layered")||at+3>specs.Length)throw new InvalidDataException("Weiyang map placement is incomplete");
                byte x=Byte(Integer(specs[at++]),0,width-1),y=Byte(Integer(specs[at++]),0,height-1);
                var maps=ImmutableArray.CreateBuilder<LocalWeiyangMapResource>();
                while(at<specs.Length&&specs[at] is not ("map" or "boss" or "layered"))maps.Add(map(Identity(Long(specs[at++]))));
                if(maps.Count is 0 or >256||placements.Count>=256)throw new InvalidDataException("Weiyang map placement count exceeds bounds");
                placements.Add(new(kind,x,y,maps.ToImmutable()));
            }
            if(placements.Count==0)throw new InvalidDataException("Weiyang maze has no map placements");
            ImmutableArray<LocalWeiyangGridPoint> Points(string tag)
            {
                string[] raw=Tokens(Block(maze,tag));if(raw.Length is 0 or >512||raw.Length%2!=0)throw new InvalidDataException("Weiyang start or boss coordinate pairs are incomplete");
                return raw.Chunk(2).Select(row=>
                {
                    byte x=Byte(Integer(row[0]),0,width-1),y=Byte(Integer(row[1]),0,height-1);
                    if(!placements.Any(p=>p.X==x&&p.Y==y))throw new InvalidDataException("Weiyang start or boss has no map placement");return new LocalWeiyangGridPoint(x,y);
                }).ToImmutableArray();
            }
            prepared.Add(new((byte)prepared.Count,chance,width,height,grid,placements.ToImmutable(),Points("start map"),Points("boss map")));
        }
        string countsBody=Block(text,"miang devil palace monster count"),poolsBody=Block(text,"miang devil palace monster list");
        var counts=ImmutableDictionary.CreateBuilder<string,int>();var pools=ImmutableDictionary.CreateBuilder<string,ImmutableArray<uint>>();
        foreach(string role in Roles)
        {
            if(OptionalScalar(countsBody,role) is {} count)counts.Add(role,Nonnegative(count));
            var codes=Fields(poolsBody,role).SelectMany(Tokens).Select(token=>Identity(Long(token))).ToImmutableArray();
            if(codes.Length>256||codes.Any(code=>!knownMonster(code)))throw new InvalidDataException("Weiyang dynamic monster template is unknown or exceeds capacity");
            if(!codes.IsEmpty)pools.Add(role,codes);
            if(counts.GetValueOrDefault(role)>0&&codes.IsEmpty)throw new InvalidDataException("Weiyang dynamic monster count has no source pool");
        }
        // Special/trial dungeons omit the altar pool instead of declaring an
        // empty block. Absence is not an instruction to invent altar maps.
        var alter=Tokens(Block(text,"miang devil palace alter map list",true)).Select(Long).ToImmutableArray();
        if(alter.Length>512)throw new InvalidDataException("Weiyang altar declaration exceeds capacity");
        string clear=Block(text,"dungeon clear result",true);
        string hash=Digest(doc.Sha256+"\n"+string.Join('\n',prepared.SelectMany(m=>m.Maps).SelectMany(p=>p.Resources)
            .Select(row=>row.Source).Distinct().OrderBy(source=>source.Path,StringComparer.Ordinal).Select(source=>source.Path+"\n"+source.Sha256)));
        // Actual 400000896 repeats the same party limit twice. Retain its
        // unambiguous value, but do not choose an order policy for conflicts.
        int[] party=Fields(text,"limit party count").Select(Integer).Distinct().ToArray();
        if(party.Length>1||party.Any(value=>value<=0))throw new InvalidDataException("Conflicting Weiyang party limits");
        int[] coins=Fields(text,"coin limit").Select(Integer).Distinct().ToArray();
        if(coins.Length>1||coins.Any(value=>value is <0 or >ushort.MaxValue))throw new InvalidDataException("Conflicting or unbounded Weiyang coin limits");
        return new(id,type[0],Byte(Scalar(text,"minimum required level"),1),Byte(Scalar(text,"basis level"),1),Byte(Scalar(text,"designate dungeon difficulty")),
            party.Length==0?null:party[0],UShort(Scalar(text,"use fatigue only start dungeon")),UShort(Scalar(text,"minimum enter fatigue")),
            OptionalScalar(clear,"reward card"),OptionalScalar(clear,"result board"),Regex.IsMatch(text,@"(?im)^\s*\[disable clear reward\]"),
            prepared.ToImmutable(),counts.ToImmutable(),pools.ToImmutable(),alter,doc.Source,hash)
            {SourceCoinLimit=coins.Length==0?null:coins[0]};
    }
}
