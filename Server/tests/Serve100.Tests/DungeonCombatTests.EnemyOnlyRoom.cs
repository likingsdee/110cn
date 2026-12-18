using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class DungeonCombatTests
{
    // 克雷发电站(101) maze5 room(0,1) map76498：最后一只普通怪被 Boss 房
    // 业火之菲茨的火焰烧死时，原生上报 owner=FFFF、仅一条 0x0211 敌方统计行，
    // 参与者 actor 不在本房间。必须记为无奖励移除，否则房门永远不开。
    private static async Task EnemyOnlyRoomDeath()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){DuelSkills=new([new(10,1,13)],7,3)}};
        using(var write=await store.PrepareCreateAsync(account,"ENEMYONLY",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var room=new LocalDungeonRoom(0,1,76498,[new(64019,82,0)]);
        var boss=new LocalDungeonRoom(0,2,76499,[new(107000926,82,3),new(64019,82,0)]);
        var definition=new LocalDungeonDefinition(101,1,5,0,2,room)
        {
            Rooms=[room,boss],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3732),
            DisableExperience=true,DisableDrops=true,DisableClearReward=true,UsesOrdinaryRewards=false
        };
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3U],definition)
        {
            RunId=Guid.NewGuid(),ActorFirst=490,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
            DeadActors=ImmutableHashSet<ushort>.Empty,ClearedRooms=ImmutableHashSet<(byte,byte)>.Empty,
            InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)1))
        };
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        var quests=new LocalGameplayRulesTests.QuestCatalog([]);
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            new Experience(1),new FoundationExecutor(),true);
        ushort participant=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=boss})+1));
        byte[] Body(ushort kind,ushort attacker)
        {
            var body=new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,490);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
            body[30]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31),kind);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33),attacker);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35),454);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43),2);
            body[82]=0;body[^1]=0;
            return body;
        }
        // 玩家统计行(0x0111)不能伪装成无归属死亡。
        var forged=new LocalDungeonDeathCommand(490,ushort.MaxValue,Body(0x0111,participant).ToImmutableArray());
        var denied=await combat.ExecuteAsync(forged,Context(),default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)denied.Outcome!).Result);
        Check.True(denied.Prepared is null);
        var unknown=await combat.ExecuteAsync(new LocalDungeonDeathCommand(490,ushort.MaxValue,Body(0x0211,999).ToImmutableArray()),Context(),default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)unknown.Outcome!).Result);Check.True(unknown.Prepared is null);
        var command=new LocalDungeonDeathCommand(490,ushort.MaxValue,Body(0x0211,participant).ToImmutableArray());
        var effect=await combat.ExecuteAsync(command,Context(),default);
        Check.True(effect.Prepared is not null);
        LocalDungeonCombatOutcome outcome;
        using(effect.Prepared!)
        {
            outcome=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(effect.Prepared.Commit() is null);
        }
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.Equal(LocalDungeonCombatRules.UnattributedVersion,outcome.ProvenanceVersion);
        Check.Equal(0U,outcome.ExperienceAward);
        Check.True(outcome.Run.DeadActors.Contains((ushort)490));
        Check.True(outcome.Run.ClearedRooms.Contains(((byte)0,(byte)1)));
        var key=LocalDungeonCombatRules.DeathKey(outcome.Run,room,490);
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(outcome.Assets!.Receipts[key].Input)!;
        Check.Equal(LocalDungeonCombatRules.UnattributedVersion,input.Version);
        var replay=await combat.ExecuteAsync(command,
            new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),outcome.Account).Add(typeof(LocalAssetsSnapshot),outcome.Assets)
                .Add(typeof(LocalDungeonState),outcome.Run))),default);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
    }
}
