using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCardRewardCatalog
{
    private sealed record PreparedCreaturePool(ImmutableArray<LocalDungeonDropCandidate> Values);
    internal static ImmutableArray<LocalDungeonDropCandidate> PrepareCreatureCandidates(PvfResourceProvider resources)
        =>resources.Cached("card-creatures","all",()=>new PreparedCreaturePool(ReadCreatureCandidates(resources))).Values;
    private static ImmutableArray<LocalDungeonDropCandidate> ReadCreatureCandidates(PvfResourceProvider resources)
    {
        var result=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>();
        // Equipment indexes contain ordinary, creature and unsupported entries.
        // Do not infer type from a local path or replace a selected missing item.
        ResourcePreparationBatch.Run(resources.ReadCommerceIndex("equipment").Entries,entry=>
        {
            try
            {
                // The ground owner already cached these exact pure candidates.
                // Inspect that typed fact before reopening every equipment text.
                var candidate=LocalDungeonDropCatalog.ReadEquipmentCandidate(resources,checked((uint)entry.Key),entry.Value);
                return candidate?.Creature==true&&candidate.CreationWeight>0?candidate:null;
            }
            catch(InvalidDataException){return null;}
        },candidate=>{if(candidate is not null)result.Add(candidate);});
        return result.ToImmutable();
    }
}
