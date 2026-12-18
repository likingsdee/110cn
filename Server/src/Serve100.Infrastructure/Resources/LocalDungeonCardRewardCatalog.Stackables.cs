using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCardRewardCatalog
{
    internal static bool NeedsStackableCandidates(string clear)
    {
        var weights=ParseUnsigned(clear,"drop item type prob",4);ulong total=0;
        foreach(uint weight in weights)total+=weight;
        // Uncovered fixed10000 outcomes default to type1 in the reference.
        // With complete equipment/creature weights, preserve the old snapshot
        // and avoid preparing an unreachable stackable source.
        return weights[0]>0||weights[2]>0||total<10000;
    }
    internal static bool MatchesCardType(LocalDungeonDropCandidate row,int itemType)
        =>itemType switch {1=>!row.Equipment,2=>row.Equipment,3=>!row.Equipment&&row.Recipe,4=>row.Equipment&&row.Creature,_=>false};

    internal static ImmutableArray<LocalDungeonDropCandidate> PrepareStackableCandidates(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        var rows=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>();
        foreach(var entry in resources.ReadCommerceIndex("stackable").Entries.OrderBy(row=>row.Key))
        {
            if(entry.Key<=2)continue;
            try
            {
                var row=LocalDungeonDropCatalog.ParseStackable(checked((uint)entry.Key),resources.ReadText(entry.Value,Budget),resources.Probe(entry.Value).Sha256);
                if(row.CreationWeight>0)rows.Add(row);
            }
            catch(InvalidDataException){ }
            if(rows.Count>16384)throw new InvalidDataException("Card stackable source exceeds its prepared candidate capacity");
        }
        // Reuse the same complete acquisition owner as native ground recipes
        // and throws. Unsupported weighted rows remain present without reroll.
        items.RegisterGiftTemplates(rows.Where(row=>row.Template?.PvfGiftItem==true).Select(row=>row.Template!));
        foreach(var batch in rows.Where(row=>row.Template is not null).Select(row=>row.Id).Chunk(32))items.Prepare(batch);
        return rows.Select(row=>LocalDungeonDropCatalog.PreparedCandidate(row,items)).ToImmutableArray();
    }
}
