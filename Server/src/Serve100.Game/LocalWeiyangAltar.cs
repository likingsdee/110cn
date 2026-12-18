using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeiyangAltarObservation(string Source,string Policy,string Account,Guid OwnerGuid,long Epoch,
    ushort Character,Guid RunId,uint Dungeon,byte MazeIndex,byte RoomX,byte RoomY,uint MapId,string RunPlanHash,
    ushort Actor,uint Template,byte Level,int RoomIndex,int EventPositionIndex,LocalWeiyangEventPosition EventPosition,
    LocalWeiyangDungeonSource DungeonSource,string BodyHex);

public static class LocalWeiyangAltarRules
{
    public const string Policy="TrustedLocalClientWeiyangAltarCombat/v1";
    // C1B772AC client C38560 delegates only these two native sets to the
    // retained altar spawn vector (B85CC0 and B853B0 respectively).
    public static bool NativeSupportsTemplate(uint code)
        =>code is 407000676 or 407000677 or 407000678 or 407000683
            or 407000679 or 407000680 or 407000681 or 407000682;
    public static LocalWeiyangAltarObservation Capture(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        ushort actor,LocalDungeonMonster monster,LocalDungeonDeathCommand report)
    {
        // The existing combat owner must first enforce the enabled local-only
        // ClientDelegated policy. This is a client observation, not a server
        // collision or UDP SET_STATE acknowledgement.
        var character=account.Selected;
        if(!run.Current(account)||run.Owner==Guid.Empty||!LocalAccountIdentity.IsValid(account.Account)
            ||run.Phase!=LocalDungeonPhase.Ready||run.InCinematicLayer
            ||!run.InitializedRooms.Contains((room.X,room.Y))||run.Scene is not {} scene
            ||!LocalWeiyangGroundRewards.SameJson(scene,room)||run.DeadActors.Contains(actor)
            ||character is not {Gameplay.Initialized:true}||(run.Death is not null||character.Gameplay.Progression.Hp==0)
                &&!LocalGuildPartyDungeonCombatRules.PeerCombat(run,report,character))
            throw new InvalidDataException("Weiyang altar observation does not belong to a living current loaded room");
        RequireReport(run,report,actor,monster);
        var allocation=Allocation(run,room,actor,monster);
        return Build(account.Account,run,room,actor,monster,allocation,Convert.ToHexString(report.CompleteBody.AsSpan()));
    }
    public static void ValidateRecorded(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,
        LocalWeiyangAltarObservation observation)
    {
        var allocation=Allocation(run,room,actor,monster);
        if(!LocalAccountIdentity.IsValid(observation.Account)||observation.BodyHex is null||observation.BodyHex.Length>7296)
            throw new InvalidDataException("Weiyang altar observation has an invalid complete source");
        byte[] body;
        try{body=Convert.FromHexString(observation.BodyHex);}
        catch(FormatException error){throw new InvalidDataException("Weiyang altar observation body is malformed",error);}
        if(body.Length<6)throw new InvalidDataException("Weiyang altar observation body is incomplete");
        var report=new LocalDungeonDeathCommand(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)),body.ToImmutableArray());
        RequireReport(run,report,actor,monster);
        if(observation!=Build(observation.Account,run,room,actor,monster,allocation,Convert.ToHexString(body)))
            throw new InvalidDataException("Weiyang altar observation differs from its frozen native actor and full source");
    }
    public static void ValidateCommitted(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,
        LocalDungeonDeathReceiptInput input,LocalWeiyangAltarObservation observation)
    {
        ValidateRecorded(run,room,actor,monster,observation);
        byte[] body;
        try{body=Convert.FromBase64String(input.Body);}
        catch(FormatException error){throw new InvalidDataException("Weiyang altar death receipt body is malformed",error);}
        if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=LocalDungeonCombatRules.Version||input.Class!=1||input.Opcode!=39
            ||input.Account!=observation.Account||input.OwnerGuid!=run.Owner||input.Epoch!=run.Epoch||input.Character!=run.CharacterId
            ||input.RunId!=run.RunId||input.Dungeon!=run.Definition!.Id||input.MazeIndex!=run.Definition.MazeIndex
            ||input.RoomX!=room.X||input.RoomY!=room.Y||input.MapId!=room.MapId||!input.Maps.SequenceEqual(LocalDungeonCombatRules.RoomMaps(room))
            ||input.Actor!=actor||input.Code!=monster.Code||input.Level!=monster.Level||input.Type!=monster.Type||input.BlocksRoom!=monster.BlocksRoom
            ||input.ResourceHash!=run.Definition.ResourceHash||input.AiScriptIndex!=monster.AiScriptIndex||input.Dummy!=monster.Dummy
            ||input.CleanupBossActor!=0||input.CompanionActor!=0||input.SummonedActor is not null||input.ScriptTerminal is not null||input.StormCleanup is not null
            ||Convert.ToHexString(body)!=observation.BodyHex)
            throw new InvalidDataException("Weiyang altar observation differs from its complete committed death input");
    }
    private static void RequireReport(LocalDungeonState run,LocalDungeonDeathCommand report,ushort actor,LocalDungeonMonster monster)
    {
        ushort character=run.CharacterId;
        if(report.GmAuthorized||character is 0 or ushort.MaxValue||report.ActorKey!=actor||!LocalDungeonCombatRules.BodyMatches(report)
            ||report.ReportedOwnerKey!=character&&!LocalDungeonCombatRules.PlayerAssistedKill(report,monster,character)
                &&!LocalGuildPartyDungeonCombatRules.SharedOwner(run,report))
            throw new InvalidDataException("Weiyang altar observation lacks a complete player-attributed native C39");
    }
    private static LocalWeiyangRunSpawn Allocation(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster)
    {
        var entry=run.WeiyangEntry??throw new InvalidDataException("Weiyang altar observation lacks its frozen admission");
        var plan=entry.RunPlan;var source=plan.Resources.Dungeon;
        if(run.RunId==Guid.Empty||run.RunId!=plan.RunId||run.Seed!=plan.Seed||run.Definition is null
            ||!LocalWeiyangGroundRewards.SameJson(run.Definition,plan.Definition)||entry.ReceiptKey!=LocalWeiyangEntryRules.Key(run.RunId)
            ||entry.Compass.Template.TemplateId!=plan.Compass.ItemId||source.Id!=plan.Definition.Id||!LocalWeiyangSampling.IsHash(plan.Hash)
            ||!LocalWeiyangSampling.IsHash(source.Hash)||!LocalWeiyangSampling.IsHash(source.Source.Sha256)||string.IsNullOrWhiteSpace(source.Source.Path)
            ||!NativeSupportsTemplate(monster.Code)||actor is <402 or ushort.MaxValue||source.NativeAlterMapValues.IsDefaultOrEmpty
            ||source.NativeAlterMapValues.Length%2!=0||!source.NativeAlterMapValues.Chunk(2).Any(p=>p[0]==room.X&&p[1]==room.Y)
            ||room.X==plan.Definition.Start.X&&room.Y==plan.Definition.Start.Y)
            throw new InvalidDataException("Weiyang altar actor lacks its native template pair and complete run source");
        var original=plan.Definition.Rooms.SingleOrDefault(r=>r.X==room.X&&r.Y==room.Y);
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room,InCinematicLayer=false});
        if(original is null||!LocalWeiyangGroundRewards.SameJson(original,room)||index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Weiyang altar actor differs from its frozen room allocation");
        var matches=plan.DynamicSpawns.Where(s=>s.Room.X==room.X&&s.Room.Y==room.Y&&s.RoomIndex==index).ToArray();
        if(matches.Length!=1)throw new InvalidDataException("Weiyang altar actor has no unique frozen dynamic allocation");
        var allocation=matches[0];var maze=source.Mazes.SingleOrDefault(m=>m.Index==plan.Definition.MazeIndex);
        var map=maze?.Maps.SingleOrDefault(m=>m.X==room.X&&m.Y==room.Y)?.Resources.SingleOrDefault(m=>m.Id==room.MapId);
        int ordinal=room.Monsters.Take(index).Count(m=>source.MonsterPools.Values.Any(pool=>pool.Contains(m.Code)));
        if(!allocation.DeferredByAltar||allocation.Monster!=monster||allocation.Role is not ("common" or "follower" or "villain")
            ||!source.MonsterPools.TryGetValue(allocation.Role,out var pool)||!pool.Contains(monster.Code)
            ||source.MonsterCounts.GetValueOrDefault(allocation.Role)<=0||monster.NativeSpawnIndex!=10000U+(uint)ordinal
            ||map is null||allocation.EventPositionIndex<0||allocation.EventPositionIndex>=map.EventPositions.Length
            ||allocation.EventPosition!=map.EventPositions[allocation.EventPositionIndex])
            throw new InvalidDataException("Weiyang altar actor differs from its retained native spawn record");
        return allocation;
    }
    private static LocalWeiyangAltarObservation Build(string account,LocalDungeonState run,LocalDungeonRoom room,ushort actor,
        LocalDungeonMonster monster,LocalWeiyangRunSpawn allocation,string body)
        =>new(LocalDungeonCombatRules.Source,Policy,account,run.Owner,run.Epoch,run.CharacterId,run.RunId,run.Definition!.Id,
            run.Definition.MazeIndex,room.X,room.Y,room.MapId,run.WeiyangEntry!.RunPlan.Hash,actor,monster.Code,monster.Level,
            allocation.RoomIndex,allocation.EventPositionIndex,allocation.EventPosition,run.WeiyangEntry.RunPlan.Resources.Dungeon.Source,body);
}
