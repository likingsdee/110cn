using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private static ImmutableDictionary<int,ImmutableDictionary<uint,string>> PrepareCreatureQuestTemplates(PvfResourceProvider provider)
    {
        var species=new Dictionary<int,ImmutableDictionary<uint,string>.Builder>();
        // Native creature equipment has its own resource directory. Freeze the
        // small mapping once during preparation; request handlers never read PVF.
        foreach(var entry in provider.ReadCommerceIndex("equipment").Entries)
        {
            if(entry.Key is <=0 or >uint.MaxValue
                ||!entry.Value.Replace('\\','/').Contains("/creature/",StringComparison.OrdinalIgnoreCase))continue;
            string text=provider.ReadText(entry.Value,provider.BudgetPolicy.MaxScriptBytes);
            var script=new GiftResourceScript(text);
            if(!script.Section("equipment type").StartsWith("`[creature]`",StringComparison.Ordinal)
                ||script.Section("sub type")!="0")continue; // Eggs cannot satisfy an equipped-pet qualification.
            var value=LocalGameplayResourceText.Integers(script.Section("creature species"));
            if(value.Length!=1||value[0]<0)continue;
            if(!species.TryGetValue(value[0],out var rows))species.Add(value[0],rows=ImmutableDictionary.CreateBuilder<uint,string>());
            rows.Add((uint)entry.Key,provider.Probe(entry.Value).Sha256);
        }
        return species.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value.ToImmutable());
    }
}
