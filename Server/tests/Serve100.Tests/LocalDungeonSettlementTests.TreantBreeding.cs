using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<LocalDungeonCombatOutcome> CombatAny(Fixture f,SessionCommand command)
    {
        var executor=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            new Exp(),new FoundationExecutor(),true);
        var effect=await executor.ExecuteAsync(command,f.Context,default);
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        return outcome;
    }
    private static async Task TreantBreedingBossCleanup()
    {
        var room=new LocalDungeonRoom(3,2,91638,[
            new(107000183,58,3),new(61601,58,0),new(61601,58,0),new(61601,58,0),new(61601,58,0),
            new(61604,58,0),new(63395,58,0),new(61603,58,0)]);
        await using var f=await Seed("treant-breeding",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=164,MazeIndex=4,BossX=3,BossY=2,
            QuestConnections=ImmutableHashSet.Create((ushort)3498)},
            Visited=ImmutableHashSet.Create(((byte)3,(byte)2)),InitializedRooms=ImmutableHashSet.Create(((byte)3,(byte)2))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var owner=f.Account.Selected!.Id;
        // Native boss script removals arrive before the attributed boss kill; they
        // are deferred until the boss death commits, then drained by the Host.
        // The native script may remove any non-boss add depending on the fight
        // order, so every non-Type3 index in this exact room may clean up.
        foreach(int index in new[]{1,4,6})
        {
            ushort actor=checked((ushort)(first+index));
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);body[30]=0;body[68]=7;
            var effect=await Combat(f,new LocalDungeonDeathCommand(actor,ushort.MaxValue,body.ToImmutableArray()));
            var outcome=effect.Outcome as LocalDungeonCombatOutcome;
            Check.Equal(LocalDungeonCombatStatus.Deferred,outcome!.Result);f.Apply(effect);
            Check.True(!f.Run.DungeonCleared);
        }
        var bossReason7=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(bossReason7,first);
        BinaryPrimitives.WriteUInt16LittleEndian(bossReason7.AsSpan(4),ushort.MaxValue);bossReason7[68]=7;
        var bossCleanup=await Combat(f,new LocalDungeonDeathCommand(first,ushort.MaxValue,bossReason7.ToImmutableArray()));
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)bossCleanup.Outcome!).Result);
        foreach(int index in new[]{2,3,5,7})await Kill(f,checked((ushort)(first+index)));
        Check.True(!f.Run.DungeonCleared);
        await Kill(f,first);
        Check.True(!f.Run.DungeonCleared,"Deferred adds keep the blocking room open until they drain");
        foreach(ushort actor in f.Run.PendingBossCleanup.Keys.Order().ToArray())
        {
            var cleanup=await CombatAny(f,new LocalDungeonDrainCleanupCommand(f.Run.RunId,actor));
            Check.Equal(LocalDungeonCombatStatus.Accepted,cleanup.Result);
        }
        Check.True(f.Run.PendingBossCleanup.IsEmpty);
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(first,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        Check.Equal(first,entered.ConfirmationActor);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
    }
}