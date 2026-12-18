using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCargoTransportCatalog
{
    private readonly LocalCommerceCatalog? _npcCommerce;
    public LocalCargoTransportCatalog(PvfResourceProvider resources,ILocalItemTemplates templates,LocalCommerceCatalog commerce)
        :this(resources,templates)=>_npcCommerce=commerce;
    public void RequireNpc(LocalCharacter character)
    {
        if(_npcCommerce is null)throw new InvalidDataException("NPC cargo transport scene policy is unavailable");
        _npcCommerce.RequireCargoTransport(character);
    }
}
