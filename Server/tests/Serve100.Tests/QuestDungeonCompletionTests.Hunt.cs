using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Synthetic combat reports and isolated MySQL schemas.
internal static partial class QuestDungeonCompletionTests
{
    // 任务3596「终结的传说」的结尾电影Boss：客户端用冻结电影DESTROY上报Boss死亡
    // (零经验/零掉落)，该Boss同时也是hunt enemy目标的kind1行。目标计数必须由击杀
    // owner在同一事务提交；客户端随后 trigger=0x10 的确认只核对本run永久死亡收据，
    // 不写新的进度事实。
    private static LocalQuestDefinition EndingHunt=>LocalQuestCatalog.Parse(3596,LocalGameplayRulesTests.MeetNpc
        .Replace("meet npc","hunt enemy",StringComparison.Ordinal)
        .Replace("100\n[/int data]","3 -1 75043 1 1\n[/int data]",StringComparison.Ordinal)
        +"[dungeon info]\n3 -1\n[/dungeon info]\n");

    private static async Task EndingCinematicHunt()
    {
        await using var f=await Fixture.Create("ending-hunt");
        var quest=EndingHunt;
        var catalog=new LocalGameplayRulesTests.QuestCatalog(f.Catalog.All.Add(quest).ToArray());
        // Boss房只有一个Type3生成行，由结尾电影DESTROY销毁(与93阿登高地75043同形)。
        var room=new LocalDungeonRoom(0,0,76126,[new(75043,1,3)]){CinematicDestroys=[new(0,227,null,new('F',64))]};
        var definition=f.Run.Definition! with {Start=room,Rooms=[room],BossX=0,BossY=0,
            QuestConnections=ImmutableHashSet.Create((ushort)3596)};
        f.Run=f.Run with {Definition=definition,Room=room,DeadActors=ImmutableHashSet<ushort>.Empty,
            ClearedRooms=ImmutableHashSet<(byte,byte)>.Empty,DungeonCleared=false};
        f.Catalog=catalog;
        var character=LocalQuestsRules.Accept(f.Account.Selected!,f.Assets,quest,catalog);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        // 击杀提交前：目标未完成，0x10 确认必须被拒且不写任何事实。
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(quest.Id,0x10,0),f.Context(),default));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(quest.Id,0x10,1),f.Context(),default));
        // 客户端上报冻结电影DESTROY：reason7/owner FFFF/零行，Boss本身Type3。
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
        var body=DeathBody(actor,ushort.MaxValue);body[68]=7;
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
            new Experience(),new FoundationExecutor(),true);
        var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.Remove(typeof(LocalDungeonSettlementState))}};
        var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,ushort.MaxValue,body.ToImmutableArray()),context,default);
        Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var result=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??result.Status);
            Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);
            Check.True(effect.Prepared.Commit() is null);
            f.Account=result.Account;f.Assets=result.Assets!;f.Run=result.Run;
        }
        // 击杀owner已在同一事务里提交hunt计数与永久死亡收据。
        Check.True(f.Run.DeadActors.Contains(actor));
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        var deathKey=LocalDungeonCombatRules.DeathKey(f.Run,room,actor);
        Check.True(f.Assets.Receipts.ContainsKey(deathKey));
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,actor).ScriptedRemoval);
        // 0x10 确认只核对既有收据：即使数据库拒绝任何角色UPDATE也必须通过。
        long revision=f.Account.Selected!.Revision;
        await Sql(f.Database,"CREATE TRIGGER hunt_callback_readonly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='hunt callback must be read only'");
        try
        {
            var callback=await f.Execute(new LocalQuestTriggerCommand(quest.Id,0x10,0));
            Check.True(callback.Prepared is null);
            var confirmed=(LocalGameplayOutcome)callback.Outcome!;
            Check.Equal(LocalGameplayStatus.Progressed,confirmed.Result);
            Check.Equal(0U,confirmed.Remaining);Check.Equal(revision,confirmed.Account.Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(f.Assets,confirmed.Assets!));
        }
        finally{await Sql(f.Database,"DROP TRIGGER hunt_callback_readonly");}
        // 没有当前run永久死亡收据/收据被移除时，确认不能只凭Remaining==0放行。
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(quest.Id,0x10,0),
            f.Context(run:f.Run with {DeadActors=ImmutableHashSet<ushort>.Empty}),default));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(f.Account.Selected!,f.Assets with
            {Receipts=f.Assets.Receipts.Remove(deathKey)},quest,0x10,0,f.Catalog,f.Run,f.Account));
    }
}
