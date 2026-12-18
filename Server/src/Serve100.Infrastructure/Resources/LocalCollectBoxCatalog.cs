using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalCollectBoxCatalog(PvfResourceProvider provider):ILocalCollectBoxes
{
    private readonly Lazy<ImmutableArray<LocalCollectBoxDefinition>> definitions=new(()=>
        Parse(provider.ReadText("localization/collectbox/collectboxinfo.etc",1024*1024),provider.BudgetPolicy.IsClient110));
    public IReadOnlyList<LocalCollectBoxDefinition> Boxes=>definitions.Value;

    public static ImmutableArray<LocalCollectBoxDefinition> Parse(string text,bool isClient110=false)
    {
        var boxes=ImmutableArray.CreateBuilder<LocalCollectBoxDefinition>();
        foreach(Match match in Regex.Matches(text,@"(?is)\[collect box info\](.*?)\[/collect box info\]"))
        {
            string block=match.Groups[1].Value;
            string Field(string name)=>Regex.Match(block,@"(?im)^\["+Regex.Escape(name)+@"\]\s*([^\r\n]*)").Groups[1].Value.Trim();
            int[] Numbers(string name)=>Field(name).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                .Select(v=>int.Parse(v,CultureInfo.InvariantCulture)).ToArray();
            long? Date(string name)=>Field(name).Trim('`') is {Length:>0} date
                ?new DateTimeOffset(DateTime.ParseExact(date,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture),TimeSpan.FromHours(8)).ToUnixTimeSeconds():null;
            byte index=checked((byte)Numbers("index").Single());
            var grid=Numbers("item position info");
            if(index==0||grid.Length<2||grid[0]<1||grid[1]<1||grid.Length!=2+2L*grid[0]*grid[1]||grid.Length>512)
                throw new InvalidDataException("Invalid collection box grid");
            var slots=grid.Skip(2).Where((_,i)=>i%2==0).ToImmutableArray();
            if(slots.Where(i=>i>0).Distinct().Count()!=slots.Count(i=>i>0))
                throw new InvalidDataException("Duplicate collection slot");
            var extensions=ImmutableDictionary.CreateBuilder<uint,uint>();
            var extension=Regex.Match(block,@"(?is)\[extend item\](.*?)\[/extend item\]").Groups[1].Value
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<extension.Length;i+=2)
            {
                if(i+1>=extension.Length||!uint.TryParse(extension[i],out uint id)||!uint.TryParse(extension[i+1],out uint count)
                    ||id==0||count==0)throw new InvalidDataException("Invalid collection extension item");
                extensions.Add(id,count);
            }
            long? baseline=Date("base expiration date"),maximum=Date("max expiration date");
            if(baseline>maximum)throw new InvalidDataException("Invalid collection expiry range");
            // Identify the supported collection boxes by their PVF UI resources as well as the index.
            // 100-cap strictly keeps 2021 Box#10/11; 110CN also unlocks 2022 (#12/#13), 2023 (#14/#15) and 2024 Spring (#16).
            string image=Field("UI Back Image");
            bool enabled=index switch
            {
                10=>image.Contains("interface2/CollectBox/chn_2021Newyear.img",StringComparison.OrdinalIgnoreCase),
                11=>image.Contains("interface2/CollectBox/210708_MidSummerParty.img",StringComparison.OrdinalIgnoreCase),
                12 when isClient110=>image.Contains("interface2/CollectBox/220120_NewYear_PKG_chn.img",StringComparison.OrdinalIgnoreCase),
                13 when isClient110=>image.Contains("interface2/CollectBox/220714_Summer_PKG_chn.img",StringComparison.OrdinalIgnoreCase),
                14 when isClient110=>image.Contains("interface2/CollectBox/230112_NewyearPKG.img",StringComparison.OrdinalIgnoreCase),
                15 when isClient110=>image.Contains("interface2/CollectBox/230706_WaterBoomPKG.img",StringComparison.OrdinalIgnoreCase),
                16 when isClient110=>image.Contains("interface2/CollectBox/240111_2024newyear.img",StringComparison.OrdinalIgnoreCase),
                _=>false
            };
            var tags=grid.Skip(3).Where((_,i)=>i%2==0).ToImmutableArray();
            boxes.Add(new(index,slots,enabled,baseline,maximum,extensions.ToImmutable()){OptionTags=tags});
        }
        if(boxes.Count==0||boxes.Select(b=>b.Index).Distinct().Count()!=boxes.Count)
            throw new InvalidDataException("Missing or duplicate collection boxes");
        return boxes.OrderBy(b=>b.Index).ToImmutableArray();
    }
}
