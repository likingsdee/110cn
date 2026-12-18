using System.Collections.Immutable;

namespace Serve100.Game;

// Optional receipt projection over the existing special asset owner. No UID
// allocator, inventory or transaction is introduced here.
public static class LocalSpecialReceiptRules
{
    public static bool Same(ImmutableArray<LocalSpecialAsset> a,ImmutableArray<LocalSpecialAsset> b)
        =>a.IsDefault?b.IsDefault:!b.IsDefault&&a.Length==b.Length&&a.Zip(b).All(p=>LocalSpecialAssetsRules.Same(p.First,p.Second));
    public static void ValidatePending(ImmutableArray<LocalSpecialAsset> rows)
    {
        if(rows.IsDefault)return;
        if(rows.IsEmpty||rows.Length>255||rows.Any(r=>r.InstanceId!=Guid.Empty||LocalSpecialAssetsRules.DetailIdentity(r)!=Guid.Empty))
            throw new InvalidDataException("Special receipt requires pending acquisition identities");
        LocalSpecialAssetsRules.Validate(new(rows),pending:true);
    }
    public static bool Matches(ImmutableArray<LocalSpecialAsset> pending,ImmutableArray<LocalSpecialAsset> actual)
    {
        if(pending.IsDefault)return actual.IsDefault;
        try
        {
            ValidatePending(pending);
            if(actual.IsDefault)return false;
            return LocalSpecialAssetsRules.MatchesSpecialMaterialization(
                LocalGameplayProfile.Empty with {SpecialAssets=new(pending)},
                LocalGameplayProfile.Empty with {SpecialAssets=new(actual)});
        }
        catch(InvalidDataException){return false;}
    }
    public static ImmutableArray<LocalSpecialAsset> Materialize(ImmutableArray<LocalSpecialAsset> pending,
        LocalGameplayProfile planned,LocalGameplayProfile actual)
    {
        if(pending.IsDefault)return default;
        ValidatePending(pending);
        foreach(var row in pending)
            if(!planned.SpecialAssets.Items.Any(p=>LocalSpecialAssetsRules.Same(p,row)))
                throw new InvalidDataException("Special receipt is not part of the frozen acquisition plan");
        var result=pending.Select(row=>actual.SpecialAssets.Items.Single(p=>p.Location==row.Location&&p.Slot==row.Slot)).ToImmutableArray();
        if(!Matches(pending,result))throw new InvalidDataException("Special receipt differs from committed acquisition");
        return result;
    }
}
