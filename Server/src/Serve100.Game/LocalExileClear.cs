using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static class LocalExileClearRules
{
    public static string Proof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalExileState state,
        LocalExileModeDefinition mode,LocalPartyIdentity identity)
    {
        LocalExileEntryRules.Require(account,assets,state,mode,identity);
        uint role0=mode.Dungeons.First(d=>d.Kind==0).Dungeon.Id;uint key=mode.Dungeons.Single(d=>d.Kind==1).Dungeon.Id;
        if(state.Phase!=LocalExilePhase.Cleared||!state.ClearedDungeons.Contains(role0)||!state.ClearedDungeons.Contains(key)
            ||!state.ClearedDungeons.Contains(mode.FinalDungeon.Dungeon.Id)||!state.Runs.Keys.ToImmutableHashSet().SetEquals(state.ClearedDungeons)
            ||state.ClearedDungeons.Any(id=>mode.GetDungeon(id) is null)||state.Run.Definition?.Id!=mode.FinalDungeon.Dungeon.Id||!state.Run.DungeonCleared)
            throw new InvalidDataException("Exile reward requires the committed role0 key and final route");
        var sources=ImmutableArray.CreateBuilder<object>();
        foreach(var source in mode.Dungeons.Where(d=>state.ClearedDungeons.Contains(d.Dungeon.Id)))
        {
            if(!state.Runs.TryGetValue(source.Dungeon.Id,out var saved)||saved.Definition!=source.Dungeon||!saved.DungeonCleared
                ||saved.ExileEntry is not {} marker||marker.Challenge!=state.Challenge||marker.PartyGeneration!=state.Roster.Generation
                ||marker.SourceHash!=mode.SourceHash||!marker.MemberCharacters.SequenceEqual(state.Roster.Members.Select(m=>m.Identity.Character)))
                throw new InvalidDataException("Exile retained clear changed its dungeon challenge or real members");
            var run=saved with {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,RewardLevel=account.Selected.Level};
            if(!marker.Matches(run))throw new InvalidDataException("Exile retained clear marker does not match its projected run");
            var deaths=ImmutableArray.CreateBuilder<object>();bool terminal=false;
            foreach(var room in LocalDungeonNavigation.OrderedRooms(source.Dungeon))
            {
                ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    if(!room.Monsters[i].BlocksRoom)continue;
                    ushort actor=checked((ushort)(first+i));
                    var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                    var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)];
                    deaths.Add(new {room.MapId,Actor=actor,room.Monsters[i].Code,receipt.Revision,receipt.Input,receipt.Result});
                    if(room.X==source.Dungeon.BossX&&room.Y==source.Dungeon.BossY&&room.Monsters[i].Type==3&&result.DungeonCleared
                        &&(source.Kind!=2||room.Monsters[i].Code==mode.SharedRules.LastBossMonsterId))terminal=true;
                }
            }
            if(!terminal)throw new InvalidDataException("Exile terminal death did not commit its qualified dungeon clear");
            sources.Add(new {source.Slot,source.Kind,source.Dungeon.Id,source.SourceHash,run.RunId,run.ExileEntry,run.ClearElapsedMilliseconds,Deaths=deaths.ToImmutable()});
        }
        return JsonSerializer.Serialize(new {Policy=LocalExileProgressionRules.Policy,state.Challenge,state.Mode,state.SourceHash,
            Party=state.Roster.Generation,Character=account.Selected!.Id,Sources=sources.ToImmutable()});
    }
}
