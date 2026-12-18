using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalIndependentDropCatalog
{
    private sealed class ExternalListReader(PvfResourceProvider resources)
    {
        private ResourceIndex? _index;
        private string? _indexHash;
        private readonly Dictionary<uint,(string Text,string Hash)> _loaded=[];
        internal (string Text,string Hash) Resolve(uint id)
        {
            if(_loaded.TryGetValue(id,out var loaded))return loaded;
            _index??=resources.ReadIndependentDropIndex();
            _indexHash??=resources.Probe(_index.SourcePath).Sha256;
            if(!_index.Entries.TryGetValue(id,out string? path))
                throw new InvalidDataException("Independent-drop external reference is absent from its PVF index: "+id);
            string text=resources.ReadText(path,1024*1024),hash=resources.Probe(path).Sha256;
            // Bind both the native path lookup and the referenced file bytes.
            hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                "IndependentExternalSource/v1\n"+_indexHash+"\n"+id.ToString(CultureInfo.InvariantCulture)+"|"+path+"|"+hash)));
            loaded=(text,hash);_loaded.Add(id,loaded);return loaded;
        }
    }

    private static ImmutableArray<Candidate> ReadExternalList(string text,string hash)
    {
        if(text.Length>1024*1024||hash.Length!=64||!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Independent-drop external source exceeds bounds or lacks byte identity");
        var section=Regex.Match(text,@"\A\s*\[list\]\s*(?<body>[\s\S]*?)\s*\[/list\]\s*\z",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!section.Success)throw new InvalidDataException("Independent-drop external file requires one complete list");
        string[] tokens=section.Groups["body"].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is 0 or >8192||tokens.Length%2!=0)
            throw new InvalidDataException("Independent-drop external item/weight pairs are incomplete");
        var result=ImmutableArray.CreateBuilder<Candidate>(tokens.Length/2);
        for(int at=0;at<tokens.Length;at+=2)
        {
            if(!int.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out int item)||item<=0
                ||!int.TryParse(tokens[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out int weight)||weight<0)
                throw new InvalidDataException("Independent-drop external item/weight pair is invalid");
            // Retain repeated rows and zero weights without normalizing them.
            result.Add(new((uint)item,(uint)weight));
        }
        return result.ToImmutable();
    }
}
