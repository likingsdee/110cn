using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalOculusBossEquipmentCatalog
{
    internal static ImmutableDictionary<byte,ImmutableArray<(uint Id,uint Weight)>> ReadPools(string source,int selectedArea)
    {
        int area=0;var pools=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<(uint,uint)>>();
        foreach(Match block in Regex.Matches(source,@"\[drop area\]\s*(\d+)|\[drop epic item list\](.*?)\[/drop epic item list\]",
            RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            if(block.Groups[1].Success)
            {
                if(!int.TryParse(block.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out area))
                    throw new InvalidDataException("Oculus drop area is invalid");
                continue;
            }
            if(area!=selectedArea)continue;
            string[] tokens=block.Groups[2].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length==0||tokens.Length%2!=1||tokens.Length>16385)
                throw new InvalidDataException("Oculus pool requires a category and bounded item/weight pairs");
            int[] values=new int[tokens.Length];
            for(int i=0;i<values.Length;i++)
                if(!int.TryParse(tokens[i],NumberStyles.None,CultureInfo.InvariantCulture,out values[i])||values[i]<0)
                    throw new InvalidDataException("Oculus equipment pool has an invalid integer");
            if(values[0] is not (2 or 3))continue;
            var rows=ImmutableArray.CreateBuilder<(uint,uint)>((values.Length-1)/2);ulong sum=0;
            for(int i=1;i<values.Length;i+=2)
            {
                uint weight=(uint)values[i+1];sum+=weight;
                if(sum>uint.MaxValue)throw new InvalidDataException("Oculus equipment weight exceeds the bounded draw");
                rows.Add(((uint)values[i],weight));
            }
            // Native0555C15D accumulates every row, keyed by its cumulative
            // threshold, not item ID.0555C387..0555C40B keeps the first pool
            // for a repeated (area,category) key instead of joining its rows.
            if(!pools.ContainsKey((byte)values[0]))pools.Add((byte)values[0],rows.ToImmutable());
        }
        if(pools.Count!=2)throw new InvalidDataException("Oculus epic and mythology pool declarations are required");
        return pools.ToImmutable();
    }
}
