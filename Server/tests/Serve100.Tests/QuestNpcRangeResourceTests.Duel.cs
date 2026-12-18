using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class QuestNpcRangeResourceTests
{
    private static Task DuelDialogueResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare([2670,2671,2675]);
        string town=resources.ReadText("town/fair_pvp.twn",1024*1024),townHash=resources.Probe("town/fair_pvp.twn").Sha256;
        foreach(var (id,npc,area) in new (ushort,uint,ushort)[]{(2670,157,0),(2671,323,4),(2675,323,4)})
        {
            var q=quests.Get(id)!;Check.True(LocalQuestDuelDialogue.Supported(q));
            Check.Equal(npc,checked((uint)q.Data.Single()));
            // Existing active records keep their objective hash: no migration
            // or re-acceptance is required when the scene gate is introduced.
            string path=resources.ReadIndex("quest",1024*1024).Entries[id];
            Check.Equal(LocalQuestCatalog.Parse(id,resources.ReadText(path,1024*1024)).Hash,q.Hash);
            var placement=TownNpcPlacements.FreezeTarget(town,townHash,
                map=>(resources.ReadText(map,1024*1024),resources.Probe(map).Sha256),npc,10,area);
            Check.True(LocalQuestDuelDialogue.AtNpc(q,new(LocalChannelKind.RankedDuel,true,
                new(placement.Town,placement.Area,placement.X,placement.Y,5))));
        }
        return Task.CompletedTask;
    }
}
