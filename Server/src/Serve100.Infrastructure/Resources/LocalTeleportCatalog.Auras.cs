using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalTeleportCatalog
{
    private ImmutableDictionary<uint,LocalAuraTeleportDefinition> _auras=ImmutableDictionary<uint,LocalAuraTeleportDefinition>.Empty;
    public string? AuraUnavailableReason {get;private set;}
    public LocalAuraTeleportDefinition? GetAura(uint id)=>_auras.GetValueOrDefault(id);
    private void PrepareAuraResources(PvfResourceProvider provider)
    {
        try
        {
            var entries=provider.ReadCommerceIndex("equipment").Entries.Where(row=>row.Value.Contains("/avatar/aura/",StringComparison.OrdinalIgnoreCase)
                ||row.Value.Contains("/at_avatar/aura/",StringComparison.OrdinalIgnoreCase)
                ||row.Value.Contains("aurora",StringComparison.OrdinalIgnoreCase)).Take(8193).ToArray();
            if(entries.Length>8192)throw new InvalidDataException("Aura teleport source catalog exceeds its preparation budget");
            foreach(var row in entries)PrepareAura(checked((uint)row.Key),provider.ReadText(row.Value,1048576),provider.Probe(row.Value).Sha256);
        }
        catch(Exception error) when(error is InvalidDataException or IOException or KeyNotFoundException or OverflowException or FormatException)
        {_auras=ImmutableDictionary<uint,LocalAuraTeleportDefinition>.Empty;AuraUnavailableReason=error.Message;}
    }
    public void PrepareAura(uint id,string text,string hash)
    {
        if(_destinations.IsDefaultOrEmpty||!text.Contains("[aura ability]",StringComparison.Ordinal))return;
        try
        {
            var definition=ParseAura(id,text,hash,_destinations,_destinationHash);
            if(_auras.Count>=8192&&!_auras.ContainsKey(id))throw new InvalidDataException("Aura teleport source catalog is full");
            _auras=_auras.SetItem(id,definition);
        }
        catch(InvalidDataException){/* Unrelated/party abilities do not authorize a solo teleport. */}
    }
    public static LocalAuraTeleportDefinition ParseAura(uint id,string text,string hash,ImmutableArray<LocalTownPoint> destinations,string destinationHash)
    {
        var script=new GiftResourceScript(text);
        var type=script.Section("equipment type");var ability=script.Fields.Where(field=>field.Name=="aura ability").ToArray();
        var match=ability.Length==1&&script.Fields.Count(field=>field.Name=="/aura ability")==1
            ?Regex.Match(ability[0].Value,@"^`\[(solo teleport|upgrade solo teleport)\]`\s+(\d+)$",RegexOptions.CultureInvariant):Match.Empty;
        if(id is 0 or >int.MaxValue||!Regex.IsMatch(type,@"^`\[aurora avatar\]`(?:\s+0)?$",RegexOptions.CultureInvariant)
            ||!match.Success||!uint.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint seconds)
            ||seconds==0||seconds>int.MaxValue/1000||hash.Length!=64||!hash.All(Uri.IsHexDigit)
            ||destinations.IsDefaultOrEmpty||destinations.Length>256||destinationHash.Length!=64||!destinationHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Aura solo teleport ability, cooldown or resource identity is unsupported");
        return new(id,hash,match.Groups[1].Value=="solo teleport"?(byte)2:(byte)3,seconds*1000,destinations,destinationHash);
    }
}
