using System.IO;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Shared PVF path normalization and native regional-member fallback for town roads,
/// NPC placements, minimap navigation, and merchant script lookups.
/// </summary>
internal static class TownResourcePathResolver
{
    public static string Normalize(string path, string prefix, string suffix)
    {
        if (!TryNormalize(path, prefix, suffix, out string normalized))
            throw new InvalidDataException("Town path leaves its resource namespace");
        return normalized;
    }

    public static bool TryNormalize(string path, string prefix, string suffix, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        string candidate = path.Replace('\\', '/');
        bool externalNamespace =
            candidate.StartsWith("live/event/", StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith("contents/", StringComparison.OrdinalIgnoreCase)
            || (prefix.Equals("map", StringComparison.OrdinalIgnoreCase)
                && candidate.StartsWith("commonmap/", StringComparison.OrdinalIgnoreCase));
        if (!candidate.StartsWith(prefix + '/', StringComparison.OrdinalIgnoreCase) && !externalNamespace)
            candidate = prefix + '/' + candidate;
        if (!candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || candidate.Contains(':')
            || candidate.Any(char.IsControl)
            || candidate.Split('/').Any(part => part is "" or "." or ".."))
            return false;
        normalized = candidate;
        return true;
    }

    // Native resolver evidence: literal path first, then same-directory (r)<filename>.
    // Never fall through to a distinct (f) variant.
    public static string? RegionalResourceCandidate(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string normalized = path.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        string file = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        if (file.Length == 0
            || file.StartsWith("(r)", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("(f)", StringComparison.OrdinalIgnoreCase))
            return null;
        return slash >= 0 ? normalized[..(slash + 1)] + "(r)" + file : "(r)" + file;
    }

    public static string? ResolveText(string declaredPath, Func<string, string?> tryRead, out string resolvedPath)
    {
        ArgumentNullException.ThrowIfNull(declaredPath);
        ArgumentNullException.ThrowIfNull(tryRead);
        if (tryRead(declaredPath) is { } literal)
        {
            resolvedPath = declaredPath;
            return literal;
        }
        if (RegionalResourceCandidate(declaredPath) is { } regional && tryRead(regional) is { } fallback)
        {
            resolvedPath = regional;
            return fallback;
        }
        resolvedPath = declaredPath;
        return null;
    }

    public static string RegionMinimapFallback(string regionPath)
    {
        string normalized = Normalize(regionPath, "region", ".rgn");
        int slash = normalized.LastIndexOf('/');
        string file = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        string stem = file[..^".rgn".Length];
        if (stem.Length == 0) throw new InvalidDataException("Region path has an empty stem");
        return Normalize("minimap/" + stem + ".mm", "region", ".mm");
    }
}
