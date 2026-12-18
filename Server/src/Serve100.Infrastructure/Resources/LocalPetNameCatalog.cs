using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Owned by this host's DI container. At most32768 definitions; no player state or background work.
public sealed class LocalPetNameCatalog : ILocalPetNameCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private readonly Dictionary<uint,(string Hash,string Name)?> _names=[];
    public LocalPetNameCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalPetNameCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public string? DefaultName(uint templateId,string resourceHash)
    {
        lock(_gate)
        {
            if(!_names.TryGetValue(templateId,out var definition))
            {
                if(_names.Count>=32768)return null;
                definition=Read(templateId);_names.Add(templateId,definition);
            }
            return definition is {} found && string.Equals(found.Hash,resourceHash,StringComparison.OrdinalIgnoreCase)?found.Name:null;
        }
    }
    private (string Hash,string Name)? Read(uint id)
    {
        try
        {
            if(_resources.TryResolve("equipment",id) is not {} path)return null;
            var script=new GiftResourceScript(_resources.Text(path));
            if(script.Section("equipment type")!="`[creature]` 0")return null;
            string name=script.Section("name").Trim('`');
            if(name.Length==0)return null;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            // Match the existing complete factory's default-name capacity exactly.
            while(encoding.GetByteCount(name)>29)name=name[..^1];
            return(_resources.Hash(path),name);
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException or EncoderFallbackException)
        {return null;} // Optional display metadata: retain the exact saved nickname on unavailable resources.
    }
}
