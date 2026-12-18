using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalOculusCoinState(byte Total,byte Used);

/// <summary>The challenge budget is shared across retained scenes. Existing
/// jointly committed player-death/revival receipts remain its durable facts;
/// no second wallet or separately committed usage ledger is introduced.</summary>
public static class LocalOculusCoinRules
{
    private sealed record DeathInput(int Version,Guid RunId,ushort CharacterId,LocalDungeonRoom Room,
        uint DeathCycle,ushort X,ushort Y,ushort RelatedActor);

    public static LocalOculusCoinState Start(LocalOculusModeDefinition mode)
    {
        if(mode.SourceCoinLimit is <1 or >byte.MaxValue
            ||mode.Rules.KillCoinLimitBonuses.IsDefault
            ||mode.Rules.KillCoinLimitBonuses.Any(row=>row.Id==0||row.RawValue is <1 or >byte.MaxValue)
            ||mode.Rules.KillCoinLimitBonuses.Select(row=>row.Id).Distinct().Count()!=mode.Rules.KillCoinLimitBonuses.Length)
            throw new InvalidDataException("Oculus revival budget lacks native-width counters and unique positive bonus amounts");
        return new(checked((byte)mode.SourceCoinLimit),0);
    }

    public static bool HasBonus(LocalOculusModeDefinition mode,LocalDungeonState run,ushort actor)
    {
        foreach(var room in LocalDungeonNavigation.OrderedRooms(run.Definition!))
        {
            int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
            if(index>=0&&index<room.Monsters.Length)
                return mode.Rules.KillCoinLimitBonuses.Any(row=>row.Id==room.Monsters[index].Code);
        }
        return false;
    }

    public static LocalOculusCoinState Read(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run)
    {
        LocalOculusSceneRules.Validate(account,assets,party,mode,run);
        int total=Start(mode).Total;
        var scenes=LocalOculusSceneRules.Sources(party,run).ToArray();
        foreach(var scene in scenes)
            foreach(var room in LocalDungeonNavigation.OrderedRooms(scene.Definition!))
            {
                ushort first=LocalDungeonNavigation.ActorBase(scene with {Room=room});
                for(int index=0;index<room.Monsters.Length;index++)
                {
                    ushort actor=checked((ushort)(first+index));
                    if(!scene.DeadActors.Contains(actor))continue;
                    var bonus=mode.Rules.KillCoinLimitBonuses.SingleOrDefault(row=>row.Id==room.Monsters[index].Code);
                    if(bonus==default)continue;
                    _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,scene,room,actor);
                    total=checked(total+bonus.RawValue);
                    if(total>byte.MaxValue)throw new InvalidDataException("Oculus committed revival budget exceeds its native counter");
                }
            }
        string deathPrefix=$"death:{run.RunId:N}:",revivePrefix=$"revive:{run.RunId:N}:";
        long entryRevision=assets.Receipts[LocalOculusEntryRules.RunKey(run.RunId)].Revision;
        var deaths=ReadReceipts(deathPrefix,"self-forfeit-hp0");
        var revivals=ReadReceipts(revivePrefix,"coin:-1;hp/mp:maximum");
        if((uint)deaths.Count!=run.DeathCycle)
            throw new InvalidDataException("Oculus player-death cycles differ from their committed receipts");
        long previous=entryRevision;uint expected=0;
        foreach(var (cycle,receipt) in deaths.OrderBy(pair=>pair.Key))
        {
            if(cycle!=++expected||receipt.Revision<=previous)
                throw new InvalidDataException("Oculus player-death receipts are missing or reordered");
            DeathInput input;
            try{input=JsonSerializer.Deserialize<DeathInput>(receipt.Input)??throw new InvalidDataException("Missing Oculus player-death input");}
            catch(JsonException error){throw new InvalidDataException("Invalid Oculus player-death input",error);}
            if(input.Version!=1||input.RunId!=run.RunId||input.CharacterId!=run.CharacterId||input.DeathCycle!=cycle
                ||input.Room is null||input.RelatedActor!=0&&input.RelatedActor!=run.CharacterId)
                throw new InvalidDataException("Oculus player-death input differs from the admitted character and cycle");
            uint priorCycle=0;LocalDungeonState? source=null;
            foreach(var scene in scenes)
            {
                if(cycle>priorCycle&&cycle<=scene.DeathCycle){source=scene;break;}
                priorCycle=scene.DeathCycle;
            }
            var room=source?.Definition is {} definition?LocalDungeonNavigation.OrderedRooms(definition)
                .SingleOrDefault(room=>room.X==input.Room.X&&room.Y==input.Room.Y):null;
            if(source is null||room is null||!source.InitializedRooms.Contains((room.X,room.Y))
                ||receipt.Input!=LocalRevivalRules.Input(source with {Room=room,DeathCycle=cycle},new(input.X,input.Y,input.RelatedActor)))
                throw new InvalidDataException("Oculus player-death receipt leaves its exact retained scene");
            previous=receipt.Revision;
            if(revivals.TryGetValue(cycle,out var revival))
            {
                if(revival.Input!=receipt.Input||revival.Revision<=previous)
                    throw new InvalidDataException("Oculus revival does not follow its exact committed player death");
                previous=revival.Revision;
            }
        }
        if(revivals.Keys.Any(cycle=>!deaths.ContainsKey(cycle))||revivals.Count>total
            ||run.Death is {} current&&(run.DeathCycle==0||deaths[run.DeathCycle].Input!=current.Input
                ||revivals.ContainsKey(run.DeathCycle)))
            throw new InvalidDataException("Oculus revival usage lacks its committed challenge budget");
        return new(checked((byte)total),checked((byte)revivals.Count));

        Dictionary<uint,LocalRewardReceipt> ReadReceipts(string prefix,string result)
        {
            var receipts=new Dictionary<uint,LocalRewardReceipt>();
            foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(prefix,StringComparison.Ordinal)))
            {
                var receipt=pair.Value;
                if(!uint.TryParse(pair.Key.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out uint cycle)
                    ||cycle==0||cycle>run.DeathCycle||pair.Key!=prefix+cycle.ToString(CultureInfo.InvariantCulture)
                    ||receipt.Key!=pair.Key||receipt.Result!=result||receipt.Revision<=entryRevision
                    ||receipt.Revision>assets.Revision||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty||!receipts.TryAdd(cycle,receipt))
                    throw new InvalidDataException("Oculus revival receipt has an invalid identity, result or revision");
            }
            return receipts;
        }
    }
}
