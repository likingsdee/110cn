using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalQuestsRules
{
    // Before the ordered-terminal town route was connected, 3054 could be claimed
    // with an empty RunId. Keep that immutable claim; only the parent needs its source.
    private static Guid RequireLegacyTownTerminalRun(LocalCharacter character,LocalAssetsSnapshot assets,
        LocalQuestDefinition parent,LocalQuestDefinition terminal,LocalQuestCompletionReceipt claimed,LocalAccountSnapshot account)
    {
        if(parent.Id!=3146||!parent.Children.SequenceEqual(new ushort[]{3157,3054})||!parent.DestinationDungeons.Contains(3)
            ||terminal.Id!=3054||terminal.Parent!=parent.Id||terminal.Kind!=LocalQuestKind.ClearMap
            ||!terminal.Data.SequenceEqual(new[]{76136})||!terminal.DestinationDungeons.Contains(3)
            ||claimed.ParentQuestId!=0||claimed.TerminalQuestId!=0||claimed.ExperienceAward!=0
            ||claimed.GoldAward!=0||claimed.DiscardedGoldAward!=0||!claimed.Rewards.IsEmpty
            ||!assets.Receipts["quest:3054"].Grants.IsEmpty)
            throw new InvalidDataException("Legacy terminal claim has no supported historical source recovery");
        // The caller has already validated every predecessor's typed claim and clear flag.
        long first=assets.Receipts["quest:3157"].Revision,last=assets.Receipts["quest:3054"].Revision;
        var runs=new HashSet<Guid>();
        foreach(var pair in assets.Receipts)
        {
            if(!pair.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                ||pair.Value.Revision<=first||pair.Value.Revision>=last)continue;
            LocalDungeonDeathReceiptInput? input;LocalDungeonDeathReceiptResult? result;
            try
            {
                input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(pair.Value.Input);
                result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(pair.Value.Result);
            }
            catch(JsonException){continue;}
            if(input is not {Dungeon:3,RunId:var run}||run==Guid.Empty||input.Maps.IsDefault
                ||!input.Maps.Contains(76136u)||result?.RoomCleared!=true)continue;
            // Reuse full account/character, native body, resource, attribution and
            // boss-cleanup dependency validation; a clear flag alone is insufficient.
            HistoricalDeath(pair.Key,pair.Value,assets,account,character,terminal,run,
                input.MazeIndex,input.RoomX,input.RoomY,76136);
            runs.Add(run);
        }
        if(runs.Count!=1)throw new InvalidDataException("Legacy terminal claim lacks one unambiguous earlier room completion source");
        return runs.Single();
    }
}
