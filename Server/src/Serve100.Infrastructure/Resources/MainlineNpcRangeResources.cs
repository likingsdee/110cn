using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Confirmed mainline NPC objectives with frozen placements and visibility inputs.
internal static class MainlineNpcRangeResources
{
    internal const string BoardHash = "7EDF83117E63E07B22C7BE24A34D96E0A0F9602509A9697C8484370538ED996E";
    internal const string MintaiHash = "82FFA8FFB03B05323AEE3C0804EFC030CEC4D51A3BCB5521DEABBDD59F9E850B";
    internal static bool IsKnown(ushort id) => id is 3224 or 3672 or 3281 or 6301 or 12302 or 12312 or 12314;
    internal static bool Supports(ushort id, ImmutableArray<int> data) => !data.IsDefault && (id switch
    {
        3224 => data.SequenceEqual(new[] { 15, 100, 100 }),
        3672 => data.SequenceEqual(new[] { 15, 50, 50 }),
        3281 => data.SequenceEqual(new[] { 39, 250, 250 }),
        6301 => data.SequenceEqual(new[] { 100000091, 100, 100 }),
        12302 or 12312 or 12314 => data.SequenceEqual(new[] { 100000374, 2000, 2000 }),
        _ => false
    });

    internal static LocalQuestNpcRangeTarget Prepare(PvfResourceProvider resources, LocalQuestDefinition quest)
    {
        if (!Supports(quest.Id, quest.Data)) throw new InvalidDataException("Unconfirmed NPC range objective");
        uint npcId = (uint)quest.Data[0];
        bool hiddenNpc = npcId is 100000091 or 100000374;
        ushort townId = npcId switch {15=>39,39=>43,100000091=>54,_=>40};
        ushort area = hiddenNpc ? (ushort)3 : (ushort)0;
        var towns = resources.ReadIndex("town", 1024 * 1024);
        var npcs = resources.ReadIndex("npc", 1024 * 1024);
        if (!towns.Entries.TryGetValue(townId, out string? townPath) || !npcs.Entries.TryGetValue(npcId, out string? npcPath))
            throw new InvalidDataException("NPC range town or NPC index entry is missing");
        townPath = LocalGameplayResourceText.Path(townPath, "town");
        npcPath = LocalGameplayResourceText.Path(npcPath, "npc");
        string npcHash = resources.Probe(npcPath).Sha256;
        string hiddenHash = resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256;
        string hidden=resources.ReadText(TownNpcPlacements.HiddenNpcPath, 1024 * 1024), npc=resources.ReadText(npcPath,1024*1024);
        string visibilityHash="";
        if(hiddenNpc)
        {
            MainlineHiddenNpcRangeResources.ValidateHidden(hidden,npc,npcHash,npcId);
            visibilityHash=MainlineHiddenNpcRangeResources.VisibilityHash(resources,npcId);
        }
        else TownNpcPlacements.ValidateVisibility(hidden,npc,npcHash,npcId,npcId==15?BoardHash:MintaiHash);
        string town=resources.ReadText(townPath,1024*1024),townHash=resources.Probe(townPath).Sha256;
        (string Text,string Hash) ReadMap(string path)=>(resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var target=npcId==100000374?MainlineHiddenNpcRangeResources.FreezeGrandis(town,townHash,ReadMap)
            :TownNpcPlacements.FreezeTarget(town,townHash,ReadMap,npcId,townId,area);
        if(npcId==100000091 && (target.X!=573||target.Y!=88))throw new InvalidDataException("Ron target moved outside the confirmed quest scene");
        return target with { ResourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            target.ResourceHash + "\n" + hiddenHash + "\n" + npcHash + (hiddenNpc?"\n"+visibilityHash:"")))),
            Visibility=hiddenNpc?new(quest.Id,visibilityHash):null };
    }
}
