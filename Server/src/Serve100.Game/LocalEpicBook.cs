using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalAssetsSnapshot
{
    public ImmutableDictionary<uint,int> EpicPieces {get;init;}=ImmutableDictionary<uint,int>.Empty;
}

public sealed record LocalEpicBookSelection(ushort Slot,byte Category,byte Subcategory,uint Piece,DateTimeOffset At);

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareEpicBookSelectionAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalEpicBookSelection selection,
        ILocalCommerceCatalog catalog,LocalChannelTownScene? scene,CancellationToken token)
        =>throw new NotSupportedException("Epic book selections require an atomic account update");
}

public static class LocalEpicBookRules
{
    public static bool Same(LocalAssetsSnapshot a,LocalAssetsSnapshot b)=>ReferenceEquals(a.EpicPieces,b.EpicPieces)
        ||a.EpicPieces.Count==b.EpicPieces.Count&&a.EpicPieces.All(row=>b.EpicPieces.TryGetValue(row.Key,out int n)&&row.Value==n);

    public static void Verify(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        LocalEpicBookSelection selection,ILocalCommerceCatalog catalog)
    {
        var source=before.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==selection.Slot)
            ??throw new InvalidDataException("Epic book gift source is absent");
        var definition=catalog.FindGiftBox(source.Template.TemplateId)
            ??throw new InvalidDataException("Epic book gift is absent from the prepared catalog");
        var plan=LocalGiftBoxRules.Plan(account,before,source.Slot,[new(selection.Piece,0)],definition,selection.At,selection.Category,selection.Subcategory);
        if(plan.Rewards is not [{EpicPiece:true}]||!LocalItemRules.SameAssets(plan.Assets,next)
            ||!LocalItemRules.SameProfile(character.Gameplay,plan.Character.Gameplay))
            throw new InvalidDataException("Epic book credit must match its source debit and selected reward");
    }
}
