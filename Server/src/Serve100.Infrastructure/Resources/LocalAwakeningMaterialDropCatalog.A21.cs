// A21 generator and drop selection port: see THIRD_PARTY_NOTICES.md and
// Licenses/ServerS4A21-MIT.txt for source attribution and license.
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed record LocalAwakeningIndependentEntry(uint Monster,uint Item,ImmutableArray<int> Probabilities,int Difficulty);
internal sealed record LocalIndependentInlinePool(ImmutableArray<int> Header,ImmutableArray<(uint Id,uint Weight)> Items);
internal sealed record LocalAwakeningIndependentResource(string Hash,int RecordCount,int ReplacementCount,
    ImmutableArray<LocalAwakeningIndependentEntry> Seals)
{
    internal ImmutableArray<LocalIndependentInlinePool> InlinePools {get;init;}=[];
}

// Same three-step generator and modulo sampling as the explicitly requested A21 port.
internal struct LocalAwakeningLcg(uint seed)
{
    private uint _seed=seed;
    internal int Next(int maximum)
    {
        if(maximum<=0)throw new ArgumentOutOfRangeException(nameof(maximum));
        uint a=unchecked(_seed*1103515245u+12345u),b=unchecked(a*1103515245u+12345u),c=unchecked(b*1103515245u+12345u);
        _seed=c;
        int value=(((int)((a>>16)&0x7ff)<<10)^(int)((b>>16)&0x3ff))<<10|(int)((c>>16)&0x3ff);
        return value%maximum;
    }
}

public sealed partial class LocalAwakeningMaterialDropCatalog
{
    internal static LocalAwakeningIndependentResource ParseIndependent(string source)
    {
        if(source.Length>1024*1024)throw new InvalidDataException("Independent-drop resource exceeds its bounded parser");
        var matches=Regex.Matches(source,@"\G\s*(\[[^\]\r\n]+\]|-?\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(source[consumed..]))throw new InvalidDataException("Independent-drop token is malformed");
        string[] tokens=matches.Select(match=>match.Groups[1].Value).ToArray();int cursor=0,records=0,replacements=0;
        string Peek()=>cursor<tokens.Length?tokens[cursor]:throw new InvalidDataException("Independent-drop resource is truncated");
        void Tag(string expected)
        {if(Peek()!=expected)throw new InvalidDataException("Independent-drop tag mismatch: "+expected);cursor++;}
        int Number()
        {
            if(!int.TryParse(Peek(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Independent-drop integer is malformed");
            cursor++;return value;
        }
        bool Seal(int value)=>value is 3051 or 3052;
        ImmutableArray<(uint Id,uint Weight)> Pairs(string close)
        {
            var pairs=ImmutableArray.CreateBuilder<(uint,uint)>();
            while(Peek()!=close)
            {
                int item=Number(),weight=Number();
                if(item<0||weight<0||Seal(item)||pairs.Count>=4096)
                    throw new InvalidDataException("Unsupported seal pool or malformed independent-drop pair");
                pairs.Add(((uint)item,(uint)weight));
            }
            if(pairs.Count==0)throw new InvalidDataException("Independent-drop list is empty");
            Tag(close);return pairs.ToImmutable();
        }
        var seals=ImmutableArray.CreateBuilder<LocalAwakeningIndependentEntry>();
        var inline=ImmutableArray.CreateBuilder<LocalIndependentInlinePool>();
        Tag("[independent drop]");
        while(Peek()!="[/independent drop]")
        {
            if(++records>4096)throw new InvalidDataException("Independent-drop record capacity exceeded");
            int[] row=new int[17];for(int i=0;i<row.Length;i++)row[i]=Number();
            if(row[0] is not (0 or 1)||row[1]<=0||row[2]<0||row.Skip(3).Take(12).Any(value=>value<0)
                ||row[15] is <-1 or >4||row[16] is not (0 or 1 or 2 or 5))
                throw new InvalidDataException("Independent-drop header is unsupported");
            if(row[16] is 1 or 5)
            {
                Tag("[list]");var items=Pairs("[/list]");
                if(row[16]==1)inline.Add(new(row.ToImmutableArray(),items));
            }
            if(row[16]==2&&Peek()=="[list]")
            {
                // This owner does not award external-list outcomes, but must
                // consume their reference IDs before parsing the next row.
                Tag("[list]");int count=0;
                while(Peek()!="[/list]")
                    if(Number()<0||++count>256)throw new InvalidDataException("External independent-list references are invalid");
                Tag("[/list]");if(count==0)throw new InvalidDataException("External independent-list references are empty");
            }
            if(row[16]==5)
            {
                replacements++;Tag("[replace list]");Tag("[dungeon condition]");
                int count=Number();if(count is <1 or >256)throw new InvalidDataException("Replacement dungeon count is invalid");
                for(int i=0;i<count;i++)if(Number()<=0)throw new InvalidDataException("Replacement dungeon identity is invalid");
                // All nine current100 replacement rows have this condition mode.
                // They contain no seals; parse their complete pool without executing it.
                if(Number()!=1||Number()!=2)throw new InvalidDataException("Replacement condition mode changed");
                Pairs("[/replace list]");
            }
            if(row[16]==2||!Seal(row[2]))continue;
            if(row[0]!=0||row[16]!=0||row[13]!=0||row[14]!=0||row.Skip(8).Take(5).Any(value=>value!=1)
                ||row.Skip(3).Take(5).Any(value=>value>1000000))
                throw new InvalidDataException("Seal independent entry requires direct unrestricted single-item quantities");
            if(seals.Any(entry=>entry.Monster==(uint)row[1]&&entry.Item==(uint)row[2]))
                throw new InvalidDataException("Duplicate seal independent entry");
            seals.Add(new((uint)row[1],(uint)row[2],row.Skip(3).Take(5).ToImmutableArray(),row[15]));
        }
        Tag("[/independent drop]");if(cursor!=tokens.Length)throw new InvalidDataException("Independent-drop trailing data");
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))),records,replacements,seals.ToImmutable())
            {InlinePools=inline.ToImmutable()};
    }

    internal static ImmutableArray<uint> Sample(LocalAwakeningMaterialResource world,LocalAwakeningIndependentResource independent,
        uint monster,byte level,byte difficulty,uint seed)
        =>Sample(world,independent,null,monster,level,difficulty,seed);

    internal static ImmutableArray<uint> Sample(LocalAwakeningMaterialResource world,LocalAwakeningIndependentResource independent,
        IReadOnlyDictionary<uint,LocalItemTemplate>? templates,uint monster,byte level,byte difficulty,uint seed)
    {
        var random=new LocalAwakeningLcg(seed);var result=ImmutableArray.CreateBuilder<uint>(3);
        foreach(var entry in independent.Seals)
        {
            if(entry.Monster!=monster||entry.Difficulty>=0&&entry.Difficulty!=difficulty)continue;
            int probability=entry.Probabilities[Math.Min((int)difficulty,4)];
            // Current owner is solo. A21 uses count[Clamp(partyCount,1,4)-1];
            // every admitted seal entry has all five counts pinned to one.
            if(probability>0&&probability>random.Next(1000000))result.Add(entry.Item);
        }
        // A21's level stream is defined for 1..199; the PVF row 200 is kept
        // as a resource sentinel and is not an eligible monster level.
        if(level is <1 or >199)return result.ToImmutable();
        var row=world.AllRows[level-1];int total=0;
        for(int i=2;i<row.Columns.Length;i+=2)total=checked(total+(int)row.Columns[i+1]);
        if(total<=0||total<=random.Next(100000))return result.ToImmutable();
        int draw=random.Next(total),cumulative=0;
        for(int i=2;i<row.Columns.Length;i+=2)
        {
            if(row.Columns[i+1]==0)continue;
            cumulative=checked(cumulative+(int)row.Columns[i+1]);
            if(draw>=cumulative)continue;
            uint item=row.Columns[i];
            // A missing template is an unsupported PVF outcome. Preserve the
            // native single draw and discard it; never reroll to bias the
            // world-drop table. The legacy overload keeps its old seal-only
            // behavior for synthetic receipt tests.
            if(templates is null ? item is 3051 or 3052 : templates.ContainsKey(item))result.Add(item);
            break;
        }
        return result.ToImmutable();
    }
}
