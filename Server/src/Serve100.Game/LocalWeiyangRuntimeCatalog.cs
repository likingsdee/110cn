namespace Serve100.Game;

// Prepared before admission. Both lookups are immutable memory reads and never
// resolve resource files inside the serialized gameplay owner or writer.
public interface ILocalWeiyangRuntimeCatalog
{
    LocalWeiyangStaticProjection GetStaticProjection(uint dungeon,byte maze);
    bool IsKnownMonster(uint code);
}
