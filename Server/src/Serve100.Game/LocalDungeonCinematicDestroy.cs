using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonCinematicDestroyRule(byte Index,uint Movie,byte? TriggerIndex,string Hash);
public sealed class LocalCinematicAwaitingBossException : Exception;

public static class LocalDungeonCinematicDestroy
{
    public const string Version="TrustedLocalClientCinematicDestroy/v1";
    public static bool Matches(LocalDungeonDeathCommand report)=>MatchesReason(report,7);
    private static bool MatchesReason(LocalDungeonDeathCommand report,byte reason)=>!report.GmAuthorized
        &&LocalDungeonCombatRules.BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue
        &&report.CompleteBody.Length==74&&report.CompleteBody[30]==0&&report.CompleteBody[68]==reason;
    // Movie303 uses SHOW DIE 1 for its two opening spiders. The matched
    // native client reports reason0; this is not a general uncredited kill.
    private static bool RuelSource(uint dungeon,byte maze,byte x,byte y,uint map,
        LocalDungeonCinematicDestroyRule rule,uint code,byte type,bool blocks)
        =>dungeon==32&&maze==2&&x==0&&y==0&&map==91331&&rule is {Index:0 or 1,Movie:303,TriggerIndex:null}
            &&code==420&&type==0&&blocks;
    // Movie400000065 still sends DESTROY reason 7 when an aura has hit Qiongqi.
    // The native report then carries the player's owner and one damage row.
    // Under 110CN (relaxedClient110=true), Lv110 skills/auras (e.g. Indra's Thunder Cloud) can kill Lv95 Qiongqi
    // outright before movie400000065's DESTROY fires, emitting reason 0 (or 5/6/7) with >=0 damage rows or owner=FFFF.
    private static bool WeiyangPlayerDestroy(LocalDungeonDeathCommand report,ushort player,uint dungeon,byte maze,
        byte x,byte y,uint map,LocalDungeonCinematicDestroyRule rule,LocalDungeonMonster monster,bool relaxedClient110=false)
    {
        if(dungeon!=400000186||maze!=0||x!=6||y!=1||map!=400000708
            ||rule is not {Index:0,Movie:400000065,TriggerIndex:null}
            ||monster is not {Code:407000676,Level:95,Type:3,BlocksRoom:true,Dummy:false,AiScriptIndex:null}
            ||report.GmAuthorized||!LocalDungeonCombatRules.BodyMatches(report))return false;
        var body=report.CompleteBody.AsSpan();
        if(!relaxedClient110)
        {
            if(player is 0 or ushort.MaxValue||report.ReportedOwnerKey!=player||body.Length!=88)return false;
            return body[82]==7&&BinaryPrimitives.ReadUInt16LittleEndian(body[31..])==0x0111
                &&BinaryPrimitives.ReadUInt16LittleEndian(body[33..])==player
                &&BinaryPrimitives.ReadUInt64LittleEndian(body[35..])>0&&BinaryPrimitives.ReadUInt16LittleEndian(body[43..])>0;
        }
        int count=body[30];
        if(body.Length!=74+14*count)return false;
        byte reason=body[68+14*count];
        if(reason is not (0 or 5 or 6 or 7))return false;
        if(report.ReportedOwnerKey==ushort.MaxValue)return count==0;
        if(player is 0 or ushort.MaxValue||report.ReportedOwnerKey!=player)return false;
        if(count==0)return true;
        for(int i=0;i<count;i++)
        {
            int row=31+14*i;
            if(BinaryPrimitives.ReadUInt16LittleEndian(body[(row+2)..])==player
                &&BinaryPrimitives.ReadUInt64LittleEndian(body[(row+4)..])>0
                &&BinaryPrimitives.ReadUInt16LittleEndian(body[(row+12)..])>0)
                return true;
        }
        return false;
    }
    public static bool Matches(LocalDungeonDeathCommand report,LocalDungeonDefinition definition,LocalDungeonRoom room,int index,ushort player=0)
        =>Rule(room,index) is {} rule&&(Matches(report)||definition.QuestConnections.SetEquals([3232])
            &&index>=0&&index<room.Monsters.Length&&RuelSource(definition.Id,definition.MazeIndex,room.X,room.Y,room.MapId,
                rule,room.Monsters[index].Code,room.Monsters[index].Type,room.Monsters[index].BlocksRoom)&&MatchesReason(report,0)
            ||definition.QuestConnections.SetEquals([8720])&&index==0&&room.Monsters.Length==1
            &&WeiyangPlayerDestroy(report,player,definition.Id,definition.MazeIndex,room.X,room.Y,room.MapId,rule,room.Monsters[0],
                relaxedClient110:definition.Client110RelaxedStory));
    public static LocalDungeonCinematicDestroyRule? Rule(LocalDungeonRoom room,int index)
        =>room.CinematicDestroys.SingleOrDefault(r=>r.Index==index);
    public static void ValidateQuest(LocalQuestDefinition quest,ushort id,string hash,uint dungeon)
    {
        if(quest.Id!=id||quest.Hash!=hash||hash.Length!=64||!hash.All(Uri.IsHexDigit)
            ||!quest.DestinationDungeons.Contains(checked((int)dungeon))
                &&!LocalDungeonSideStory.Routes.Any(route=>route.Dungeon==dungeon&&LocalDungeonSideStory.Matches(route,quest))
            ||id==3275&&!LocalNoireCinematic.Quest(quest))
            throw new InvalidDataException("Cinematic destruction has no matching frozen accepted quest");
    }
    public static LocalScriptTerminalProof Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report,ILocalQuestCatalog quests)
    {
        var definition=run.Definition??throw new InvalidDataException("Cinematic destruction has no dungeon");
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        var rule=Rule(room,index)??throw new InvalidDataException("No frozen cinematic DESTROY for this generated actor");
        LocalWeiyangStory.RequireTerminal(run,room,rule);
        LocalAventusStory.RequireTerminal(account,assets,run,room,rule);
        if(LocalNoireCinematic.SharedLayer(definition,room)&&!LocalNoireCinematic.Loaded(run))
            throw new InvalidDataException("Noire destruction requires its loaded final movie layer");
        if(!Matches(report,definition,room,index,account.Selected?.Id??0)||report.ActorKey!=actor||!run.Current(account)||!assets.Current(account)
            ||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||!run.InitializedRooms.Contains((room.X,room.Y))
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Cinematic destruction requires its current loaded living owner");
        var quest=definition.QuestConnections.Order().Select(quests.Get).FirstOrDefault(q=>q is not null
            &&character.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)&&active.ObjectiveHash==q.Hash
            &&character.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==0&&LocalQuestsRules.IsCurrentDungeonCandidate(character,q,quests))
            ??throw new InvalidDataException("Cinematic destruction requires an accepted current quest maze");
        ValidateQuest(quest,quest.Id,quest.Hash,definition.Id);
        if(LocalNoireCinematic.SharedLayer(definition,room)&&(!LocalNoireCinematic.Quest(quest)
            ||rule is not {Index:0,Movie:426,TriggerIndex:null}))
            throw new InvalidDataException("Noire destruction requires quest3275 and movie426");
        ImmutableArray<ushort> actors=[];
        if(rule.TriggerIndex is {} trigger)
        {
            ushort dependency=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})+trigger));
            if(!run.DeadActors.Contains(dependency)&&!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,dependency)))
                throw new LocalCinematicAwaitingBossException();
            var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,false);
            if(room.Monsters[trigger] is not {Type:3,Dummy:false}||result.Actor!=dependency)
                throw new InvalidDataException("Cinematic trigger boss has not durably died");
            actors=[dependency];
        }
        bool client110WeiyangKill=definition.Client110RelaxedStory&&definition.Id==400000186&&room.MapId==400000708
            &&!Matches(report)
            &&!(index==0&&room.Monsters.Length==1
                &&WeiyangPlayerDestroy(report,character.Id,definition.Id,definition.MazeIndex,room.X,room.Y,room.MapId,rule,room.Monsters[0],relaxedClient110:false));
        return new(quest.Id,quest.Hash,actors){Cinematic=rule,Client110WeiyangKill=client110WeiyangKill};
    }
    public static void ValidateCommitted(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt,
        Func<ushort,(LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result,LocalRewardReceipt Receipt)> readDependency)
    {
        var proof=input.ScriptTerminal??throw new InvalidDataException("Missing cinematic proof");
        var rule=proof.Cinematic??throw new InvalidDataException("Missing cinematic binding");
        if(input is {Dungeon:239,MazeIndex:2,MapId:70168})LocalNoireCinematic.ValidateSource(input);
        var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        if(body.Length<6)throw new InvalidDataException("Cinematic receipt lacks its reported owner");
        var report=new LocalDungeonDeathCommand(input.Actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
        if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=Version||input.Class!=1||input.Opcode!=39
            ||input.AiScriptIndex is not null||!(Matches(report)||proof.QuestId==3232
                &&RuelSource(input.Dungeon,input.MazeIndex,input.RoomX,input.RoomY,input.MapId,rule,input.Code,input.Type,input.BlocksRoom)
                &&MatchesReason(report,0)||proof.QuestId==8720&&WeiyangPlayerDestroy(report,input.Character,input.Dungeon,input.MazeIndex,
                    input.RoomX,input.RoomY,input.MapId,rule,new(input.Code,input.Level,input.Type,input.BlocksRoom){Dummy=input.Dummy,AiScriptIndex=input.AiScriptIndex},
                    relaxedClient110:proof.Client110WeiyangKill))
            ||rule.Movie==0||rule.Hash.Length!=64||!rule.Hash.All(Uri.IsHexDigit)
            ||proof.QuestId==0||proof.QuestHash.Length!=64||!proof.QuestHash.All(Uri.IsHexDigit)
            ||input.Actor<402+rule.Index||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ExperienceAward!=0||result.ExperienceAward!=0||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null
            ||!receipt.Grants.IsEmpty||proof.PrerequisiteActors.IsDefault||proof.PrerequisiteActors.Length!=(rule.TriggerIndex is null?0:1))
            throw new InvalidDataException("Cinematic receipt differs from its strict zero-reward source");
        if(rule.TriggerIndex is {} trigger)
        {
            ushort actor=checked((ushort)(input.Actor-rule.Index+trigger));
            if(trigger==rule.Index||proof.PrerequisiteActors[0]!=actor)throw new InvalidDataException("Cinematic trigger actor changed");
            var dependency=readDependency(actor);var before=dependency.Input;
            if(before.Type!=3||before.Dummy||before.ScriptTerminal is not null||before.CleanupBossActor!=0
                ||before.Actor!=actor||before.Dungeon!=input.Dungeon||before.MazeIndex!=input.MazeIndex
                ||before.RunId!=input.RunId||before.OwnerGuid!=input.OwnerGuid||before.Epoch!=input.Epoch||before.Character!=input.Character
                ||before.RoomX!=input.RoomX||before.RoomY!=input.RoomY||before.MapId!=input.MapId||!before.Maps.SequenceEqual(input.Maps)
                ||before.ResourceHash!=input.ResourceHash||dependency.Receipt.Revision>=receipt.Revision||dependency.Receipt.Revision<=0)
                throw new InvalidDataException("Cinematic destruction lacks its earlier real boss death");
        }
    }
}
