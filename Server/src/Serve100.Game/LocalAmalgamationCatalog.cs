using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAmalgamationAffix(byte Id,int Weight);

public sealed record LocalOzmaFilmVariants(byte First, byte Second, byte Third)
{
    public static bool SupportsSlot(int slot) => slot is 15 or 17 or 18 or 19 or 23;

    internal bool Valid => First != 0 && Second != 0 && Third != 0
        && First != Second && First != Third && Second != Third;

    public static LocalOzmaFilmVariants? From(ImmutableArray<byte> ids)
    {
        if (ids.IsDefault || ids.Length != 3) return null;
        var variants = new LocalOzmaFilmVariants(ids[0], ids[1], ids[2]);
        return variants.Valid ? variants : null;
    }

    public bool Contains(byte option) => option != 0 && (option == First || option == Second || option == Third);

    public byte Option(uint seed) => (seed % 3) switch { 0 => First, 1 => Second, _ => Third };
}

public sealed record LocalAmalgamationQuote(byte Group,ImmutableDictionary<uint,uint> Materials,
    ImmutableArray<LocalAmalgamationAffix> First,ImmutableArray<LocalAmalgamationAffix> Second,string ResourceHash)
{
    public uint RerollMaterialId { get; init; }
    public uint RerollMaterialCount { get; init; }
    public string? RerollResourceHash { get; init; }
}

public interface ILocalAmalgamationCatalog
{
    ImmutableArray<byte> OzmaFilmOptions(uint sourceTemplate) => [];
    bool IsAmalgamationRerollBox(uint templateId)=>false;
    LocalAmalgamationQuote QuoteAmalgamation(uint sourceTemplate,uint targetTemplate)
        =>throw new InvalidDataException("Equipment amalgamation resources are unavailable");
}
