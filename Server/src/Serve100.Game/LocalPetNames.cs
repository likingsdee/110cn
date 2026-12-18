namespace Serve100.Game;

// Read-only resource facts. An absent or changed definition must never hide a saved nickname.
public interface ILocalPetNameCatalog
{
    string? DefaultName(uint templateId,string resourceHash);
}
