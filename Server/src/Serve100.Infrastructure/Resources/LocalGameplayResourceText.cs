using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal static class LocalGameplayResourceText
{
    // Resource grammar uses hundreds of tags; Regex's process-wide 15-entry
    // cache otherwise reparses these patterns for nearly every field.
    private sealed record BlockPatterns(Regex Open,Regex Close);
    private static readonly ResourceReadCache<(string Tag,string Culture),BlockPatterns> Patterns=
        new(256,256,4,static _=>1);
    private static readonly Regex NextField=new(@"(?m)^[ \t]*\[/?[^\]\r\n]+\]");
    public static string[] Blocks(string text,string tag)
    {
        BlockPatterns Create()=>new(new Regex(@"(?im)^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*"),
            new Regex(@"(?im)^[ \t]*\[/"+Regex.Escape(tag)+@"\][ \t]*"));
        var patterns=tag.Length<=256?Patterns.Get((tag,CultureInfo.CurrentCulture.Name),Create):Create();
        var starts=patterns.Open.Matches(text);
        var result=new List<string>();
        foreach(Match start in starts)
        {
            int at=start.Index+start.Length;
            // Match the same sliced input (including its start-of-input anchor)
            // without copying the entire remainder for every field.
            ReadOnlySpan<char> tail=text.AsSpan(at);
            var close=patterns.Close.EnumerateMatches(tail);
            var next=NextField.EnumerateMatches(tail);
            int length=close.MoveNext()?close.Current.Index:next.MoveNext()?next.Current.Index:tail.Length;
            result.Add(tail[..length].Trim().ToString());
        }
        return result.ToArray();
    }
    public static string Section(string text,string tag)
    {
        var blocks=Blocks(text,tag);
        if(blocks.Length>1)throw new InvalidDataException("Repeated PVF declaration: "+tag);
        return blocks.Length==0 ? "" : blocks[0];
    }
    public static string Tag(string text)=>text.Trim(' ','\t','\r','\n','`','[',']').ToLowerInvariant();
    public static ImmutableArray<int> Integers(string text)
    {
        if(string.IsNullOrWhiteSpace(text))return [];
        return Regex.Matches(text,@"\S+").Select(m=>int.TryParse(m.Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)
            ? n : throw new InvalidDataException("Unsupported PVF integer declaration")).ToImmutableArray();
    }
    public static int Scalar(string text,string tag,int fallback)
    {
        var values=Integers(Section(text,tag));
        return values.Length==0 ? fallback : values.Length==1 ? values[0] : throw new InvalidDataException("PVF scalar has extra values: "+tag);
    }
    public static ImmutableDictionary<int,string> List(string text,string category)
    {
        var result=ImmutableDictionary.CreateBuilder<int,string>();
        foreach(Match row in Regex.Matches(text,@"(-?\d+)\s+`([^`]+)`"))
        {
            int id=int.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);string path=Path(row.Groups[2].Value,category);
            if(!result.TryAdd(id,path))throw new InvalidDataException("Duplicate PVF list identity");
        }
        if(result.Count==0)throw new InvalidDataException("Empty PVF list");return result.ToImmutable();
    }
    public static string Path(string path,string category)
    {
        string value=path.Replace('\\','/');
        if(!value.StartsWith(category+"/",StringComparison.OrdinalIgnoreCase))value=category+"/"+value;
        if(value.Contains(':') || value.Any(char.IsControl) || value.Split('/').Any(p=>p is "" or "." or ".."))
            throw new InvalidDataException("PVF path leaves its declared namespace");return value;
    }
}
