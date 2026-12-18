using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalOculusGuideBinding(long Week,ushort CharacterId,string EntryInput,bool Legacy=false);

/// <summary>Account-wide guide eligibility, committed with the real admission.
/// Historical bindings survive character deletion; normal/single do not bind.</summary>
public static class LocalOculusGuideBindingRules
{
    public const int Limit=4;
    public static bool Same(LocalAssetsSnapshot a,LocalAssetsSnapshot b)
        =>!a.OculusGuideBindings.IsDefault&&!b.OculusGuideBindings.IsDefault
            &&a.OculusGuideBindings.SequenceEqual(b.OculusGuideBindings);

    public static void Validate(ImmutableArray<LocalOculusGuideBinding> bindings)
    {
        if(bindings.IsDefault)throw new InvalidDataException("Oculus guide bindings are absent");
        var keys=new HashSet<(long,ushort)>();
        foreach(var binding in bindings)
        {
            var entry=Parse(binding.EntryInput);
            if(binding.CharacterId==0||binding.CharacterId!=entry.CharacterId||binding.Week!=entry.Week||entry.Mode!=2
                ||entry.Dungeon!=LocalOculusRewardRules.Guide||entry.RunId==Guid.Empty||entry.Owner==Guid.Empty||entry.Epoch<=0
                ||entry.Policy is not (LocalOculusEntryRules.Policy or "OfficialSharedOculusEntryCnSchedule/v1")
                ||binding.Week<LocalOculusEntryRules.Periods(entry.EnteredAt).Week||!keys.Add((binding.Week,binding.CharacterId)))
                throw new InvalidDataException("Oculus guide binding differs from its unique frozen admission");
        }
        foreach(var week in bindings.GroupBy(row=>row.Week))
            if(week.Count(row=>!row.Legacy)>Math.Max(0,Limit-week.Count(row=>row.Legacy)))
                throw new InvalidDataException("Oculus guide account has more than four new weekly bindings");
    }

    public static void EnsureCanEnter(LocalAssetsSnapshot assets,ushort mode,long week)
    {
        if(mode!=2)return;
        Validate(assets.OculusGuideBindings);
        long latest=assets.OculusGuideBindings.Select(row=>row.Week).DefaultIfEmpty(week).Max();
        if(week<latest)throw new InvalidDataException("Oculus guide binding clock precedes its committed account week");
        var current=assets.OculusGuideBindings.Where(row=>row.Week==week).ToArray();
        if(current.Length>=Limit&&!current.Any(row=>row.CharacterId==assets.CharacterId))
            throw new InvalidDataException("The account already bound four Oculus guide characters this week");
    }

    public static ImmutableArray<LocalOculusGuideBinding> Plan(LocalAssetsSnapshot assets,LocalOculusEntryReceipt entry)
    {
        if(entry.Policy==LocalOculusEntryRules.UnlimitedPolicy)return assets.OculusGuideBindings;
        EnsureCanEnter(assets,entry.Mode,entry.Week);
        if(entry.Mode!=2||assets.OculusGuideBindings.Any(row=>row.Week==entry.Week&&row.CharacterId==entry.CharacterId))
            return assets.OculusGuideBindings;
        if(entry.CharacterId!=assets.CharacterId)throw new InvalidDataException("Oculus guide binding changes the admitted character");
        return assets.OculusGuideBindings.Add(new(entry.Week,entry.CharacterId,JsonSerializer.Serialize(entry)));
    }

    // The store invokes this inside its existing asset transaction as well as
    // validating the before snapshot and account CAS. Other asset writes cannot
    // add, remove or change a binding, even if their gameplay plan is well formed.
    public static void ValidateTransition(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        var entries=LocalReceiptChanges.NewReceipts(before,next).Where(receipt=>receipt.Key.StartsWith("oculus-entry:run:",StringComparison.Ordinal))
            .Select(receipt=>new KeyValuePair<string,LocalRewardReceipt>(receipt.Key,receipt)).ToArray();
        var expected=before.OculusGuideBindings;
        if(entries.Length>1)throw new InvalidDataException("Oculus admission cannot bind multiple new runs");
        if(entries.Length==1)
        {
            var source=entries[0];var entry=Parse(source.Value.Input);
            if(source.Key!=LocalOculusEntryRules.RunKey(entry.RunId)||source.Value.Result!="admitted"
                ||entry.CharacterId!=before.CharacterId||entry.Owner!=before.Owner||entry.Epoch!=before.Epoch)
                throw new InvalidDataException("Oculus guide binding lacks the current committed admission plan");
            expected=Plan(before,entry);
        }
        if(next.OculusGuideBindings.IsDefault||!expected.SequenceEqual(next.OculusGuideBindings))
            throw new InvalidDataException("Oculus guide bindings may only change with their admitted run");
    }

    private static LocalOculusEntryReceipt Parse(string input)
    {
        try
        {
            var result=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(input)
                ??throw new InvalidDataException("Oculus binding entry is absent");
            if(JsonSerializer.Serialize(result)!=input)throw new InvalidDataException("Oculus binding entry is not canonical");
            return result;
        }
        catch(JsonException error){throw new InvalidDataException("Oculus binding entry is malformed",error);}
    }
}
