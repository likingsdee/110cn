using System.Security.Cryptography;
using System.Text;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // Lost Land's two blocks occupy disjoint cells of the same native maze.
    // Bind this policy to the verified 110CN source so other repeated blocks
    // keep their existing meaning, including older versions of this dungeon.
    private static string? Client110LostLandMaps(string source, string maze)
    {
        string normalized = Grammar(@"\s+").Replace(source, " ").Trim();
        string sourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        if (sourceHash != "EDF04D0D0A9DCE379DFE4A15C5547D0708A38D8B27DBF48581EB031E23324041")
            return null;

        var blocks = Matches(maze, @"^\[map specification\][ \t]*\r?\n(.*?)^\[/map specification\]")
            .Select(match => match.Groups[1].Value.Trim()).ToArray();
        if (blocks is not [var primary, var extension])
            throw new InvalidDataException("110CN Lost Land requires both native map specifications");

        return primary + "\n" + extension;
    }
}
