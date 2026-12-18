using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalRubyProjection
{
    internal static IEnumerable<(ushort Opcode,byte[] Body)> Packets(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var progress=LocalRubyCurse.Progress(assets,DateTimeOffset.UtcNow);
        uint dungeon=run.Definition?.Id??LocalRubyCurse.Ids[Math.Min(progress.Cleared,(byte)59)];
        // Hidden clear must retain its native kind for the Ruby-box window.
        // Native3B8F658 derives the return floor from progress for a hidden run.
        if(progress.Cleared<60&&(run.Definition is null||run.DungeonCleared&&run.Definition.RubyResources is not null
            &&!LocalRubyRoutes.Hidden(run.Definition.Id)))
            dungeon=LocalRubyCurse.Next(assets,9700,DateTimeOffset.UtcNow);
        yield return(1736,LocalRubyPackets.Progress(progress.Cleared));
        yield return(1737,LocalRubyPackets.Floor(dungeon,progress.Cleared,LocalRubyRoutes.Hidden(dungeon)));
        if(run.Definition?.RubyResources is not null||run.RubyViewWeek!=0)
        {
            var treasury=LocalRubyTreasure.Read(assets,DateTimeOffset.UtcNow);
            yield return(1738,LocalRubyPackets.Treasury(treasury.Boxes,treasury.Claimed));
        }
    }
}
