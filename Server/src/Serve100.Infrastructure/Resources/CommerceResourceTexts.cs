using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Infrastructure.Resources;

/// <summary>Catalog preparation owns reads; the frozen gameplay catalog never opens PVF in a writer transaction.</summary>
internal sealed class CommerceResourceTexts
{
    private readonly PvfResourceProvider? _provider;
    private readonly Dictionary<string,string> _syntheticTexts=new(StringComparer.OrdinalIgnoreCase);
    private readonly ResourceReadCache<string,string> _texts;
    private readonly object _indexGate=new();
    private readonly Dictionary<string,IReadOnlyDictionary<long,string>> _indices=new(StringComparer.OrdinalIgnoreCase);
    public CommerceResourceTexts(PvfResourceProvider provider)
    {
        _provider=provider;
        bool isClient110=provider.BudgetPolicy.IsClient110;
        int maxEntry=isClient110?provider.BudgetPolicy.MaxCommerceTextBytes:2*1024*1024;
        long textBudget=isClient110?64L*1024*1024:8L*1024*1024;
        int textEntries=isClient110?32768:4096;
        _texts=new(textBudget,textEntries,8,static text=>text.Length,maxEntry,StringComparer.OrdinalIgnoreCase);
    }
    private readonly ResourceBudgetPolicy? _syntheticPolicy;
    internal ResourceBudgetPolicy BudgetPolicy=>_provider?.BudgetPolicy??_syntheticPolicy??ResourceBudgetPolicy.Default100;
    internal bool SharesSourceWith(CommerceResourceTexts other)
        =>ReferenceEquals(this,other)||_provider is not null&&ReferenceEquals(_provider,other._provider);
    internal ResourceReadCacheInfo TextCacheInfo=>_texts.Info;
    public CommerceResourceTexts(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,ResourceBudgetPolicy? budgetPolicy=null)
    {
        _syntheticPolicy=budgetPolicy;
        _texts=new(8*1024*1024,4096,8,static text=>text.Length,2*1024*1024,StringComparer.OrdinalIgnoreCase);
        foreach(var row in texts)_syntheticTexts.Add(row.Key,row.Value.Replace("\r",""));
        foreach(var row in indices)_indices.Add(row.Key,row.Value);
    }
    public IReadOnlyDictionary<long,string> Index(string category)
    {
        lock(_indexGate)
        {
        if(_indices.TryGetValue(category,out var rows))return rows;
        if(_provider is null)throw new InvalidDataException("Synthetic catalog index is absent: "+category);
        if(_indices.Count>=8)throw new InvalidDataException("Commerce index cache exceeds category budget");
        try{return _indices[category]=_provider.ReadCommerceIndex(category).Entries;}
        catch(InvalidDataException ex){throw new IOException("PVF commerce index could not be loaded: "+category,ex);}
        }
    }
    public string Resolve(string category,long id)=>TryResolve(category,id)??throw new InvalidDataException("PVF commerce template is absent");
    public IReadOnlyDictionary<long,string> OptionalIndex(string category)=>_provider is null&&!_indices.ContainsKey(category)
        ?ImmutableDictionary<long,string>.Empty:Index(category);
    public string? TryResolve(string category,long id)=>Index(category).GetValueOrDefault(id);
    /// <summary>把 PVF 文本里的本地化引用（&lt;table::key&gt;）解析成显示名；非引用原样返回。</summary>
    public string LocalizedText(string value)
    {
        if(_provider is null)return value;
        return _provider.LocalizedText(value);
    }
    public string Text(string path)
    {
        if(_provider is null)return _syntheticTexts.TryGetValue(path,out var value)?value:throw new InvalidDataException("Synthetic catalog text is absent: "+path);
        try{return _texts.Get(path,()=>_provider.ReadCommerceText(path).Replace("\r",""));}
        catch(InvalidDataException ex){throw new IOException("PVF commerce text could not be loaded: "+path,ex);}
    }
    public string? OptionalText(string path)
    {
        if(_provider is null)return _syntheticTexts.GetValueOrDefault(path);
        try{return Text(path);}catch(FileNotFoundException){return null;}
        catch(IOException ex) when(ex.InnerException is FileNotFoundException){return null;}
    }
    internal string NpcVisibilityText(string path)=>_provider?.ReadNpcVisibilityText(path).Replace("\r","")??Text(path);
    internal T Cached<T>(string category,string key,Func<T> factory,bool replaceCategory=false) where T:class
        =>_provider is null?factory():_provider.Cached(category,key,factory,replaceCategory);
    internal static string KeyHash(IEnumerable<uint> ids)=>PvfResourceProvider.KeyHash(ids);
    internal ImmutableDictionary<uint,string> PreviousTicketStackHashes(string path)
        =>_provider?.PreviousTicketStackHashes(path)??ImmutableDictionary<uint,string>.Empty;
    internal (string? Original,string? FirstSolo) PreviousSoloWeaponHashes(string path)
        =>BudgetPolicy.IsClient110 && _provider is not null && path.Contains("/weapon/",StringComparison.OrdinalIgnoreCase)
            ? _provider.PreviousSoloWeaponHashes(path) : default;
    public string Hash(string path)
    {
        if(_provider is null)return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Text(path))));
        try{return _provider.ReadRawSha256Cached(path);}
        catch(InvalidDataException ex){throw new IOException("PVF commerce resource hash could not be loaded: "+path,ex);}
    }
    public IReadOnlyList<LocalItemRequirementToken> WeaponRequirementTokens(string path)
        =>_provider?.ReadWeaponRequirementTokens(path)??throw new InvalidDataException("Native weapon qualification tokens are absent");
    public static string Section(string text,string tag)
    {
        text=text.Replace("\r","");
        string header="["+tag+"]";int headerStart=-1,contentStart=-1;
        for(int at=0;at<=text.Length;)
        {
            int lineEnd=text.IndexOf('\n',at);if(lineEnd<0)lineEnd=text.Length;
            ReadOnlySpan<char> line=text.AsSpan(at,lineEnd-at).TrimEnd(" \t");
            if(line.Equals(header.AsSpan(),StringComparison.OrdinalIgnoreCase))
            {
                if(headerStart>=0)throw new InvalidDataException("Ambiguous commerce field: "+tag);
                headerStart=at;contentStart=lineEnd<text.Length?lineEnd+1:lineEnd;
            }
            if(lineEnd>=text.Length)break;at=lineEnd+1;
        }
        if(headerStart<0)return "";
        for(int at=contentStart;at<=text.Length;)
        {
            int lineEnd=text.IndexOf('\n',at);if(lineEnd<0)lineEnd=text.Length;
            if(text.AsSpan(at,lineEnd-at).TrimStart(" \t").StartsWith("[",StringComparison.Ordinal))
                return text.Substring(contentStart,at-contentStart);
            if(lineEnd>=text.Length)break;at=lineEnd+1;
        }
        return text[contentStart..];
    }
    public static string Block(string text,string tag)
    {
        text=text.Replace("\r","");
        using var blocks=ReadBlocks(text,tag).GetEnumerator();
        if(!blocks.MoveNext())return Section(text,tag);
        string result=blocks.Current;
        if(blocks.MoveNext())throw new InvalidDataException("Ambiguous commerce block: "+tag);
        return result;
    }
    internal static IEnumerable<string> Blocks(string text,string tag)=>ReadBlocks(text.Replace("\r",""),tag);
    private static IEnumerable<string> ReadBlocks(string text,string tag)
    {
        // Native field names are ASCII; invariant Regex also folds Kelvin sign to K.
        // Search an equal-length view, preserving the original body and Section fallback.
        string search=text.Replace('K','K');tag=tag.Replace('K','K');
        string open="["+tag+"]",close="[/"+tag+"]";
        for(int at=0;at<text.Length;)
        {
            int start=LinePrefix(search,open,at);
            if(start<0)yield break;
            int content=start+open.Length,end=LinePrefix(search,close,content);
            if(end<0)yield break;
            // Match the old greedy \s* before its lazy body, including inline whitespace.
            while(content<end&&char.IsWhiteSpace(text[content]))content++;
            yield return text[content..end];
            at=end+close.Length;
        }
    }
    private static int LinePrefix(string text,string prefix,int at)
    {
        while(at<text.Length)
        {
            int found=text.IndexOf(prefix,at,StringComparison.OrdinalIgnoreCase);
            if(found<0)return -1;
            if(found==0||text[found-1]=='\n')return found;
            at=found+1;
        }
        return -1;
    }

    public static double[] Numbers(string text)
    {
        var values=new List<double>();
        for(int at=0;at<text.Length;)
        {
            bool negative=text[at]=='-'&&at+1<text.Length&&char.IsDigit(text[at+1]);
            if(!negative&&!char.IsDigit(text[at])){at++;continue;}
            int start=at;if(negative)at++;
            while(at<text.Length&&char.IsDigit(text[at]))at++;
            if(at<text.Length&&text[at]=='.'&&at+1<text.Length&&char.IsDigit(text[at+1]))
            {
                at++;while(at<text.Length&&char.IsDigit(text[at]))at++;
            }
            string literal=text[start..at];
            if(!double.TryParse(literal,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double value))
                throw new InvalidDataException("PVF numeric declaration is invalid");
            values.Add(value);
        }
        return values.ToArray();
    }
    public static double Number(string text,string tag,double fallback=0)=>Numbers(Section(text,tag)).FirstOrDefault(fallback);
    // Equipment skill containers have their own [value] (for example, skill levels).
    // They are not the item's monetary value. Keep duplicate monetary fields invalid.
    public static double ItemValue(string text)
        =>ItemValue(new GiftResourceScript(text));
    internal static double ItemValue(GiftResourceScript script)
    {
        var fields=script.Fields;
        string? value=null,price=null;bool skills=false;
        foreach(var field in fields)
        {
            if(field.Name=="all skill item container")
            {
                if(skills)throw new InvalidDataException("Nested equipment skill container");
                skills=true;continue;
            }
            if(field.Name=="/all skill item container")
            {
                if(!skills)throw new InvalidDataException("Unmatched equipment skill container");
                skills=false;continue;
            }
            if(skills)continue;
            if(field.Name is not ("value" or "price"))continue;
            ref string? target=ref (field.Name=="value"?ref value:ref price);
            if(target is not null)throw new InvalidDataException("Ambiguous commerce field: "+field.Name);
            target=field.Value;
        }
        if(skills)throw new InvalidDataException("Unterminated equipment skill container");
        return Numbers(value??"").FirstOrDefault(Numbers(price??"").FirstOrDefault(-1));
    }
}
