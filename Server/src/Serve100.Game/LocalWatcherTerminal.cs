using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalWatcherTerminalRules
{
    public const string Version="TrustedLocalClientWatcherDestroy/v1";
    private static bool Room(uint dungeon,byte maze,uint map)=>dungeon==LocalWatcherRules.Dungeon&&maze<4
        &&map==new uint[]{100003443,100003444,100003445,100003452}[maze]
        ||dungeon==LocalWatcherRules.EndGuide&&maze<8&&map==(maze<4?100003473U:100003503U);
    public static bool IsTarget(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonMonster monster)
        =>run.Definition is {} definition&&Room(definition.Id,definition.MazeIndex,room.MapId)
            &&room.X==definition.BossX&&room.Y==definition.BossY
            &&monster.Code==LocalWatcherRules.TerminalCode(definition.Id)&&monster is {Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null}
            &&monster.Level==135;
    public static bool ReportMatches(LocalDungeonDeathCommand report,ushort character)=>!report.GmAuthorized
        &&LocalDungeonCombatRules.BodyMatches(report)&&report.CompleteBody.Length==74&&report.CompleteBody[30]==0
        &&report.ReportedOwnerKey is var owner&&(owner==ushort.MaxValue||owner==character)&&report.CompleteBody[68] is 0 or 7;

    public static ImmutableArray<ushort> Dependencies(LocalDungeonState run,LocalDungeonRoom room)
    {
        var definition=run.Definition??throw new InvalidDataException("Watcher terminal has no definition");
        uint boss=LocalWatcherRules.CombatBoss(definition.Id,definition.MazeIndex);
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        var bosses=room.Monsters.Select((m,i)=>(m,i)).Where(x=>x.m.Code==boss&&!x.m.Dummy&&x.m.BlocksRoom).ToArray();
        if(bosses.Length!=1)throw new InvalidDataException("Watcher terminal has no unique native combat boss");
        var result=ImmutableArray.CreateBuilder<ushort>();result.Add(checked((ushort)(first+bosses[0].i)));
        if(definition.WatcherReward?.Intruder is {} intruder)
        {
            var invaders=room.Monsters.Select((m,i)=>(m,i)).Where(x=>x.m.WatcherIntruder&&x.m.Code==intruder.Code).ToArray();
            if(invaders.Length!=1)throw new InvalidDataException("Watcher terminal lacks its frozen native intruder");
            result.Add(checked((ushort)(first+invaders[0].i)));
        }
        return result.ToImmutable();
    }

    public static LocalScriptTerminalProof Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report,ILocalQuestCatalog quests)
    {
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null
            ||!run.InitializedRooms.Contains((room.X,room.Y))||index<0||index>=room.Monsters.Length
            ||!IsTarget(run,room,room.Monsters[index])||report.ActorKey!=actor||!ReportMatches(report,run.CharacterId))
            throw new InvalidDataException("Watcher terminal requires its loaded native destruction source");
        string hash=run.Definition!.ResourceHash;
        LocalWatcherRules.RequireEntry(assets,run);
        var dependencies=Dependencies(run,room);
        foreach(ushort dependency in dependencies)
        {
            if(!run.DeadActors.Contains(dependency)||!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,dependency)))
                throw new LocalCinematicAwaitingBossException();
            LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,allowScriptTerminal:false);
        }
        return new(0,hash,dependencies){Watcher=true};
    }

    public static void ValidateHistorical(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt,
        Func<ushort,(LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result,LocalRewardReceipt Receipt)> readDependency)
    {
        var proof=input.ScriptTerminal!;var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        var report=new LocalDungeonDeathCommand(input.Actor,body.Length>=6?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]):(ushort)0,body);
        if(!Room(input.Dungeon,input.MazeIndex,input.MapId)||input.Source!=LocalDungeonCombatRules.Source||input.Version!=Version
            ||input.Class!=1||input.Opcode!=39||input.Code!=LocalWatcherRules.TerminalCode(input.Dungeon)||input.Type!=3||!input.Dummy||!input.BlocksRoom
            ||input.Level!=135||input.AiScriptIndex is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ExperienceAward!=0||result.ExperienceAward!=0||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null
            ||!ReportMatches(report,input.Character)||proof.Cinematic is not null||proof.QuestId!=0
            ||proof.QuestHash!=input.ResourceHash||!LocalWatcherRules.Hash(proof.QuestHash)||proof.PrerequisiteActors.IsDefault||proof.PrerequisiteActors.Length is <1 or >2
            ||proof.PrerequisiteActors.Contains(input.Actor)
            ||proof.PrerequisiteActors.Distinct().Count()!=proof.PrerequisiteActors.Length)
            throw new InvalidDataException("Watcher destruction receipt differs from its strict zero-reward source");
        for(int i=0;i<proof.PrerequisiteActors.Length;i++)
        {
            var dependency=readDependency(proof.PrerequisiteActors[i]);
            uint boss=LocalWatcherRules.CombatBoss(input.Dungeon,input.MazeIndex);
            if(dependency.Receipt.Revision>=receipt.Revision||dependency.Input.RunId!=input.RunId||dependency.Input.ResourceHash!=input.ResourceHash
                ||dependency.Input.Dungeon!=input.Dungeon||dependency.Input.MapId!=input.MapId||dependency.Input.RoomX!=input.RoomX||dependency.Input.RoomY!=input.RoomY
                ||dependency.Input.Dummy||!dependency.Input.BlocksRoom||dependency.Input.AiScriptIndex is not null
                ||(i==0?dependency.Input.Code!=boss:!(input.Dungeon==LocalWatcherRules.EndGuide?LocalWatcherRules.EndGuideIntruders.Any(row=>row.Code==dependency.Input.Code):dependency.Input.Code is 109013261 or 109013271)))
                throw new InvalidDataException("Watcher destruction lacks its earlier combat dependency");
        }
    }
}
