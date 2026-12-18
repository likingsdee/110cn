using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private readonly Dictionary<uint,LocalRaidConverterDefinition> _raidConverters=[];

    public LocalRaidConverterDefinition? FindRaidConverter(uint device)
    {
        if(device is not (490021213 or 490021300))return null;
        lock(_enchantGate)
        {
            if(_raidConverters.TryGetValue(device,out var existing))return existing;
            ImmutableHashSet<uint> inputs;
            ImmutableDictionary<ushort,ImmutableArray<uint>> groups;
            bool equipment=device==490021300;
            if(equipment)
            {
                var siroco=LocalSirocoConverterCatalog.Read(_resources);
                inputs=siroco.InputIds;
                groups=siroco.Outcomes;
            }
            else
            {
                var ozma=LocalOzmaPatternConverterCatalog.Read(_resources);
                inputs=ozma.Patterns.ToImmutableHashSet();
                groups=ImmutableDictionary<ushort,ImmutableArray<uint>>.Empty.Add(3,ozma.Patterns);
            }
            var outcomes=groups.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value.Select(id=>
            {
                string path=_resources.Resolve(equipment?"equipment":"stackable",id);
                var template=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,equipment,_resources.Text(path),_resources.Hash(path));
                if(template.Kind!=(equipment?LocalItemKind.Equipment:LocalItemKind.Stackable)||template.ResourceExpiration is not null
                    ||template.RelativeLifetimeSeconds!=0||template.WeeklyDeletionDay is not null||template.DailyDeletion
                    ||template.AccountCommonInventory)throw new InvalidDataException("Unsupported raid converter output instance");
                return template;
            }).ToImmutableArray());
            var result=new LocalRaidConverterDefinition(device,_resources.Hash(_resources.Resolve("stackable",device)),inputs,outcomes);
            _raidConverters.Add(device,result);
            return result;
        }
    }
}
