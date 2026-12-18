using System.Text.RegularExpressions;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalAvatarCloneCatalog(PvfResourceProvider provider):ILocalAvatarCloneCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalAvatarCloneTemplate> _templates=ImmutableDictionary<uint,LocalAvatarCloneTemplate>.Empty;
    public LocalAvatarCloneTemplate? Get(uint id)
    {
        if(Volatile.Read(ref _templates).TryGetValue(id,out var found))return found;
        if(_resources.TryResolve("equipment",id) is not {} path)return null;
        try
        {
            var parsed=Parse(id,_resources.Text(path),_resources.Hash(path));
            lock(_gate)
            {
                if(_templates.TryGetValue(id,out found))return found;
                Volatile.Write(ref _templates,_templates.Add(id,parsed));
                return parsed;
            }
        }
        catch(InvalidDataException){return null;}
    }
    public void Prepare(IEnumerable<uint> ids)
    {
        var requested=ids.Where(x=>x!=0).Distinct().ToArray();
        if(requested.Length>4)throw new InvalidDataException("Clone move has too many resource identities");
        lock(_gate)foreach(uint id in requested)
        {
            if(_templates.ContainsKey(id))continue;
            if(_templates.Count>=32768)throw new InvalidDataException("Clone avatar resource cache is full");
            string path=_resources.Resolve("equipment",id);
            Volatile.Write(ref _templates,_templates.Add(id,Parse(id,_resources.Text(path),_resources.Hash(path))));
        }
    }
    public static LocalAvatarCloneTemplate Parse(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] parts=["hat","hair","face","coat","pants","shoes","breast","waist","skin","aurora","weapon"];
        var type=Regex.Match(script.Section("equipment type").Trim(),@"^`\[([^\]]+) avatar\]`(?:\s+0)?$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int slot=type.Success?Array.IndexOf(parts,type.Groups[1].Value):-1;
        if(id is 0 or uint.MaxValue||slot<0||hash.Length!=64||hash.Any(x=>!Uri.IsHexDigit(x)))
            throw new InvalidDataException("Clone avatar requires a complete ordinary avatar part resource");
        bool clone=Regex.IsMatch(script.Section("item category"),@"(?:^|\s)`clear avatar`(?:\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return new(id,hash,(ushort)slot,clone);
    }
}
