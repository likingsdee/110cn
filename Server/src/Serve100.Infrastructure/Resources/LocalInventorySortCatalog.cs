using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// DI-owned immutable metadata. Reads are prepared before entering the session owner.
public sealed class LocalInventorySortCatalog : ILocalInventorySortCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private ImmutableDictionary<(uint,bool),(string Hash,LocalInventorySortMetadata? Value)> _entries=ImmutableDictionary<(uint,bool),(string,LocalInventorySortMetadata?)>.Empty;
    public LocalInventorySortCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)) { }
    internal LocalInventorySortCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public void Prepare(IEnumerable<LocalInventorySortSource> sources)
    {
        lock(_gate)
        {
            var next=_entries.ToBuilder();
            foreach(var source in sources.Distinct())
            {
                var key=(source.TemplateId,source.Equipment);if(next.ContainsKey(key)||next.Count>=32768)continue;
                try
                {
                    string path=_resources.Resolve(source.Equipment?"equipment":"stackable",source.TemplateId);
                    string hash=_resources.Hash(path);
                    next[key]=(hash,Parse(_resources.Text(path)));
                }
                catch(Exception e) when(e is InvalidDataException or IOException){next[key]=("",null);}
            }
            Volatile.Write(ref _entries,next.ToImmutable());
        }
    }
    public LocalInventorySortMetadata? Get(LocalInventorySortSource source)
    {
        var snapshot=Volatile.Read(ref _entries);
        return snapshot.TryGetValue((source.TemplateId,source.Equipment),out var found)
            &&string.Equals(source.ResourceHash,found.Hash,StringComparison.OrdinalIgnoreCase)?found.Value:null;
    }
    public static LocalInventorySortMetadata Parse(string text)
    {
        var script=new GiftResourceScript(text);int grade=0;
        foreach(var field in script.Fields.Where(f=>f.Name=="rarity"))
            if(!int.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out grade)||grade is <0 or >9)
                throw new InvalidDataException("Sort rarity is invalid");
        string type=script.Section("equipment type");if(type.Length==0)type=script.Section("stackable type");
        var match=Regex.Match(type,@"^`\[([^\]\r\n`]+)\]`(?:\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success||match.Groups[1].Value.Length>96)throw new InvalidDataException("Sort type is missing or exceeds its bound");
        ushort? color=null;
        if(match.Groups[1].Value=="avatar emblem")
        {
            string target=script.Section("avatar emblem target type");
            var sockets=Regex.Matches(target,@"`\[([ABCDSM]) socket\]`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(sockets.Count is <1 or >6||sockets.Select(x=>x.Value).Distinct().Count()!=sockets.Count
                ||Regex.Replace(target,@"`\[([ABCDSM]) socket\]`","",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Trim().Length!=0)
                throw new InvalidDataException("Sort emblem color is invalid");
            color=0;foreach(Match socket in sockets)color=(ushort)(color.Value|(socket.Groups[1].Value switch
            {"A"=>1,"B"=>2,"C"=>4,"D"=>8,"S"=>16,"M"=>0xFFEF,_=>throw new InvalidDataException("Unknown emblem color")}));
        }
        return new(grade,match.Groups[1].Value.ToLowerInvariant(),color);
    }
}
