using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Read-only parameters for the character-owned ordinary luck policy.</summary>
public sealed record LocalDungeonLuckParameters(string Hash,int PointsPerFatigue,
    int PointsPerPlayInterval,int PlayIntervalMinutes,ImmutableArray<LocalDungeonLuckParameters.Band> Bands,
    ImmutableArray<LocalDungeonLuckParameters.DeductionBand> RareDeduction,
    ImmutableArray<LocalDungeonLuckParameters.DeductionBand> UniqueDeduction,
    ImmutableArray<int> GapPairs) : ILocalDungeonLuckPolicy
{
    public const string Path="etc/(r)serverparameter.etc";
    public const string Policy="PVFLuckParameters/v1;native-upper-bound-rows;three-gap-lower-bounds;no-level-extrapolation;event-points-excluded";
    public sealed record Band(int Minimum,int Maximum,int PartsPer10000);
    public sealed record DeductionBand(int MinimumLevel,int MaximumLevel,ImmutableArray<int> PartsPer10000);
    private static readonly string[] Tags=["point per fatigue","point per play time","luck point",
        "luck point deduction rare","luck point deduction unique","luck point deduction gap"];

    public static LocalDungeonLuckParameters Prepare(PvfResourceProvider resources)
        =>Parse(resources.ReadText(Path,1024*1024),resources.Probe(Path).Sha256);

    public static LocalDungeonLuckParameters Parse(string text,string sourceHash)
    {
        if(sourceHash.Length!=64||!sourceHash.All(Uri.IsHexDigit))throw Invalid("source hash");
        var matches=Regex.Matches(text,@"(?m)^\[([^\r\n\[\]]+)\][ \t]*\r?$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var sections=new Dictionary<string,int[]>(StringComparer.Ordinal);
        for(int i=0;i<matches.Count;i++)
        {
            string tag=matches[i].Groups[1].Value;
            if(!Tags.Contains(tag,StringComparer.Ordinal))continue;
            string body=text[(matches[i].Index+matches[i].Length)..(i+1<matches.Count?matches[i+1].Index:text.Length)];
            string[] tokens=body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length==0||tokens.Length>4096)throw Invalid(tag+" size");
            var values=new int[tokens.Length];
            for(int j=0;j<tokens.Length;j++)
                if(!int.TryParse(tokens[j],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out values[j]))throw Invalid(tag+" integer");
            if(!sections.TryAdd(tag,values))throw Invalid(tag+" duplicate");
        }
        if(sections.Count!=Tags.Length)throw Invalid("required sections missing");
        int[] fatigue=sections[Tags[0]],time=sections[Tags[1]],luck=sections[Tags[2]],gaps=sections[Tags[5]];
        if(fatigue.Length!=1||fatigue[0]<0||time.Length!=2||time[0]<0||time[1]<0)throw Invalid("accrual parameters");
        if(luck.Length%3!=0)throw Invalid("luck row width");
        var bands=ImmutableArray.CreateBuilder<Band>();int prior=-1;
        for(int i=0;i<luck.Length;i+=3)
        {
            if(luck[i]<0||luck[i+1]<luck[i]||luck[i+1]<=prior||luck[i+2]<0)throw Invalid("luck row interval");
            bands.Add(new(luck[i],luck[i+1],luck[i+2]));prior=luck[i+1];
        }
        var rare=Deduction(sections[Tags[3]]);var unique=Deduction(sections[Tags[4]]);
        if(gaps.Length!=8)throw Invalid("gap pair count");
        for(int i=0;i<8;i+=2)
            if(gaps[i]<gaps[i+1]||i>0&&gaps[i]>=gaps[i-1])throw Invalid("gap pair order");
        string identity=Policy+"\n"+sourceHash.ToUpperInvariant()+"\n"+string.Join("\n",Tags.Select(tag=>tag+":"+string.Join(' ',sections[tag])));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),fatigue[0],time[0],time[1],
            bands.ToImmutable(),rare,unique,gaps.ToImmutableArray());
    }

    private static ImmutableArray<DeductionBand> Deduction(int[] values)
    {
        if(values.Length%6!=0)throw Invalid("deduction row width");
        var result=ImmutableArray.CreateBuilder<DeductionBand>();int prior=0;
        for(int i=0;i<values.Length;i+=6)
        {
            if(values[i]<0||values[i+1]<values[i]||values[i+1]>255||values[i+1]<=prior
                ||values.Skip(i+2).Take(4).Any(value=>value<0))throw Invalid("deduction row interval or fraction");
            result.Add(new(values[i],values[i+1],values.Skip(i+2).Take(4).ToImmutableArray()));prior=values[i+1];
        }
        return result.ToImmutable();
    }

    // N9 and the older server loader consume the first column but store only
    // the upper bound and value. Do not reinterpret the first column as an
    // additional runtime guard or extrapolate the final row to a higher level.
    public int LookupMultiplier(int points)
    {
        if(points<0)throw Invalid("negative points");
        return Bands.FirstOrDefault(row=>points<=row.Maximum)?.PartsPer10000??0;
    }

    // This is a table lookup, not a decision to deduct from a live character.
    // The older UseLuckPoint accepts equipment rarity2; its complete N9 caller,
    // arithmetic and durable acquisition order must be wired separately.
    public int LookupRareDeduction(int characterLevel,int absoluteGradeDifference)
    {
        if(characterLevel is <1 or >255||absoluteGradeDifference<0)throw Invalid("deduction input");
        var row=RareDeduction.FirstOrDefault(row=>characterLevel<=row.MaximumLevel);
        if(row is null)return 0;
        for(int i=0;i<3;i++)if(absoluteGradeDifference>=GapPairs[i*2+1])return row.PartsPer10000[i];
        return row.PartsPer10000[3];
    }
    private static InvalidDataException Invalid(string reason)=>new("PVF ordinary luck: "+reason);
}
