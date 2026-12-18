using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Host prepares on demand; Game reads immutable definitions without PVF I/O.</summary>
public sealed class LocalGmApcCatalog(PvfResourceProvider provider)
{
    private IReadOnlyDictionary<long,string>? _index;
    private ImmutableDictionary<uint,LocalGmApcDefinition> _prepared=ImmutableDictionary<uint,LocalGmApcDefinition>.Empty;
    public LocalGmApcDefinition? Get(uint code)=>_prepared.GetValueOrDefault(code);
    public void Prepare(uint code)
    {
        if(_prepared.ContainsKey(code))return;
        _index??=provider.ReadIndex("aicharacter",1024*1024).Entries;
        if(code is 0 or >80000||!_index.TryGetValue(code,out string? path))throw new InvalidDataException("APC编号不存在，请使用aicharacter资源编号");
        // Verify the referenced script can be decoded, not merely an index row.
        if(string.IsNullOrWhiteSpace(provider.ReadText(path,1024*1024)))throw new InvalidDataException("APC资源为空");
        _prepared=_prepared.Add(code,new(code,provider.Probe(path).Sha256));
    }
}
