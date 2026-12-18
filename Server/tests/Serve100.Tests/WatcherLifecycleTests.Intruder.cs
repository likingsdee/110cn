using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    public static IEnumerable<(string,Func<Task>)> IntruderCases()
    {
        yield return("Watcher epic intruder retains its admitted item through death rollback pickup and replay",()=>IntruderPickup(false));
        yield return("Watcher mythic intruder retains complete variants through full bag refusal pickup and cold read",()=>IntruderPickup(true));
    }

    // Explicit synthetic equipment qualification, independent of the actual-PVF
    // pool tests. It exercises the real production frozen-drop and pickup owners.
    private static LocalOculusBossEquipmentPlan IntruderItem(bool mythic)
    {
        var template=new LocalItemTemplate(mythic?710003u:710002u,LocalItemKind.Equipment,9,64,14,1,28,100,
            ushort.MaxValue,new('7',64)){WornSlotIsNative=true,MythologyHash=mythic?new('B',64):null,MythologyOptions=mythic?(byte)3:(byte)0};
        var reward=new LocalDungeonDropReward(0,template,123456789,28)
            {Mythology=mythic?new(new('B',64),3,7,9,10):null};
        var plan=new LocalOculusBossEquipmentPlan(LocalOculusBossEquipmentRules.Policy,new('C',64),100000,600,
            mythic?0u:600u,mythic?(byte)3:(byte)2,1,0,0,1,reward);
        LocalOculusBossEquipmentRules.Validate(plan);return plan;
    }
    private sealed class IntruderRewards(bool mythic):ILocalWatcherEquipmentCatalog
    {
        public string Hash=>new('A',64);
        public int Calls {get;private set;}
        public LocalWatcherReward Plan(LocalWatcherResources source,uint seed)
        {
            Calls++;
            var result=new LocalWatcherReward(LocalWatcherRules.Policy,Hash,source.Hash,mythic?150000u:0u,
                source.Intruders[mythic?1:0],IntruderItem(mythic));
            LocalWatcherRules.Validate(source,result);return result;
        }
    }
    private static LocalDungeonDropCatalog IntruderDrops(LocalDungeonDefinition definition,LocalItemTemplate template)
    {
        // The candidate is retained with zero ordinary weight. Only the native
        // Watcher intruder source owns the one already-frozen equipment reward.
        const string common="[gold drop ref table]\n135 1 0\n";
        const string ground="[item drop ref table]\n135 35 3\n[basis of rarity dicision]\n"
            +"1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004\n";
        var candidate=new LocalDungeonDropCandidate(template.TemplateId,100,100,4,0,template.ResourceHash,template);
        return LocalDungeonDropCatalog.Parse(common,ground,[candidate],[definition]);
    }
    private static LocalDungeonPickupCommand IntruderPickupCommand(uint key)
    {
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,key);
        return new(key,body.ToImmutableArray());
    }
    private static async Task SaveIntruderAssets(Harness h,LocalAssetsSnapshot next)
    {
        using var write=await h.Fixture.AssetsStore.PrepareGameplayChangeAsync(h.Account,h.Assets,h.Account.Selected!,next,default);
        write.Commit();h.Fixture.Account=write.ProposedAccount;h.Fixture.Assets=write.ProposedAssets;
    }
    private static async Task IntruderPickup(bool mythic)
    {
        await using var h=await Harness.Create();var rewards=new IntruderRewards(mythic);
        await h.Fund((h.Stone,54));await h.Select();
        var entry=h.Entry(rewards,useDefaultEquipment:false);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter(),entry)).Result);
        Check.Equal(1,rewards.Calls);
        Check.Equal(LocalDungeonStatus.Loaded,(await h.Commit(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await h.Commit(new LocalDungeonMoveCommand(1,0))).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await h.Commit(new LocalDungeonLoadedCommand())).Result);
        var room=h.Run.Room!;ushort first=LocalDungeonNavigation.ActorBase(h.Run);
        Check.Equal(2,h.Definition.Rooms.Single(r=>r.X==1).Monsters.Length);Check.Equal(3,room.Monsters.Length);
        Check.True(room.Monsters.Take(2).All(m=>!m.WatcherIntruder));Check.True(room.Monsters[^1].WatcherIntruder);
        Check.Equal(mythic?109013271u:109013261u,room.Monsters[^1].Code);
        Check.True(h.Definition.MatchesPreparedVariant(h.Run.Definition!));
        ushort invader=checked((ushort)(first+2));var hit=CombatDeath(invader,h.Account.Selected!.Id);
        var dropCatalog=IntruderDrops(h.Definition,IntruderItem(mythic).Reward!.Template!);
        var combat=new LocalDungeonCombatExecutor(h.Fixture.AssetsStore,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new CombatExperience(),new FoundationExecutor(),true,dropCatalog);
        string waiting=await h.Fixture.ReadFactsAsync(),memory=h.CombatMemory();
        var early=(LocalDungeonCombatOutcome)await h.CommitOther(combat,hit);
        Check.Equal(LocalDungeonCombatStatus.Rejected,early.Result);Check.Equal(waiting,await h.Fixture.ReadFactsAsync());
        Check.Equal(memory,h.CombatMemory());Check.True(h.Run.GroundDrops.IsEmpty);
        var boss=await CombatApply(h,CombatDeath(first,h.Account.Selected!.Id));
        Check.True(boss.Result==LocalDungeonCombatStatus.Accepted,boss.Reason??"Watcher combat boss must commit before intruder");
        Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        string ready=await h.Fixture.ReadFactsAsync();memory=h.CombatMemory();
        var effect=await combat.ExecuteAsync(hit,h.CombatContext(),default);
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Intruder death must prepare");
        var planned=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
        Check.Equal(1,planned.Drops.Length);Check.Equal(IntruderItem(mythic).Reward,planned.Drops[0].Reward);
        effect.Prepared.Dispose();Check.Equal(ready,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.CombatMemory());
        var death=(LocalDungeonCombatOutcome)await h.CommitOther(combat,hit);
        Check.True(death.Result==LocalDungeonCombatStatus.Accepted,death.Reason??"Qualified intruder must release its frozen equipment");
        var ground=death.Drops.Single();Check.Equal(invader,ground.MonsterActor);Check.Equal(IntruderItem(mythic).Reward,ground.Reward);
        Check.Equal(1,h.Run.GroundDrops.Count);Check.Equal(1,rewards.Calls);Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        string killed=await h.Fixture.ReadFactsAsync();memory=h.CombatMemory();
        var repeated=(LocalDungeonCombatOutcome)await h.CommitOther(combat,hit);
        Check.Equal(LocalDungeonCombatStatus.Replay,repeated.Result);Check.Equal(ground.ObjectKey,repeated.Drops.Single().ObjectKey);
        Check.Equal(killed,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.CombatMemory());Check.Equal(1,rewards.Calls);
        var pickups=new LocalDungeonPickupExecutor(h.Fixture.AssetsStore,new FoundationExecutor());
        var request=IntruderPickupCommand(ground.ObjectKey);
        if(mythic)
        {
            // Capacity is a fixture boundary populated through the actual asset
            // writer; it does not create a run, a death or a ground entitlement.
            var filler=new LocalItemTemplate(710004,LocalItemKind.Equipment,9,64,14,1,28,100,ushort.MaxValue,new('D',64)){WornSlotIsNative=true};
            var fill=Enumerable.Range(0,32).Select(i=>new LocalAssetGrant(filler,1,new(checked((uint)(i+1)),28))).ToArray();
            await SaveIntruderAssets(h,LocalAssetMutations.PlanGrant(h.Account,h.Assets,fill));
            Check.Equal(32,LocalItemRules.All(h.Assets).Count(x=>x.Template.TemplateId==filler.TemplateId));
            string full=await h.Fixture.ReadFactsAsync();memory=h.CombatMemory();
            var refused=(LocalDungeonPickupOutcome)await h.CommitOther(pickups,request);
            Check.Equal(LocalDungeonPickupStatus.Rejected,refused.Result);Check.Equal(full,await h.Fixture.ReadFactsAsync());
            Check.Equal(memory,h.CombatMemory());Check.True(h.Run.GroundDrops.ContainsKey(ground.ObjectKey));
            var remove=LocalItemRules.All(h.Assets).First(x=>x.Template.TemplateId==filler.TemplateId);
            await SaveIntruderAssets(h,LocalAssetMutations.PlanChange(h.Account,h.Assets,[new(remove.InstanceId,1,remove)],[],new()));
        }
        string beforePickup=await h.Fixture.ReadFactsAsync();memory=h.CombatMemory();
        var pendingPickup=await pickups.ExecuteAsync(request,h.CombatContext(),default);
        Check.True(pendingPickup.Prepared is not null,((LocalDungeonPickupOutcome?)pendingPickup.Outcome)?.Reason??"Pickup must prepare");
        pendingPickup.Prepared!.Dispose();Check.Equal(beforePickup,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.CombatMemory());
        var picked=(LocalDungeonPickupOutcome)await h.CommitOther(pickups,request);
        Check.True(picked.Result==LocalDungeonPickupStatus.Accepted,picked.Reason??"Intruder equipment pickup was rejected");
        var item=LocalItemRules.All(h.Assets).Single(x=>x.Template.TemplateId==ground.Reward.Template!.TemplateId);
        Check.True(item.InstanceId!=Guid.Empty&&LocalItemRules.SupportedNew(item));Check.Equal(123456789u,item.Attributes.QualitySeed);
        Check.Equal((ushort)28,item.Attributes.Durability);Check.Equal(ground.Reward.Mythology,item.Attributes.Mythology);
        if(mythic)Check.Bytes([7,9,10,0,0],item.Raw119.AsSpan(114,5).ToArray());
        Check.True(!h.Run.GroundDrops.ContainsKey(ground.ObjectKey));
        var receipt=h.Assets.Receipts[LocalDungeonDropRules.PickupKey(h.Run,room,ground.ObjectKey)];
        Check.Equal(item.InstanceId,receipt.Grants.Single().InstanceId);
        string acquired=await h.Fixture.ReadFactsAsync();memory=h.CombatMemory();
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await h.CommitOther(pickups,request)).Result);
        Check.Equal(acquired,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.CombatMemory());
        var noGround=(LocalDungeonCombatOutcome)await h.CommitOther(combat,hit);
        Check.Equal(LocalDungeonCombatStatus.Replay,noGround.Result);Check.True(noGround.Drops.IsEmpty);
        Check.Equal(acquired,await h.Fixture.ReadFactsAsync());Check.Equal(1,rewards.Calls);
        var coldAccount=await h.Fixture.EntryStore.ReadLocalEntryAsync(h.Account.OwnerGuid,h.Account.Epoch,default);
        var cold=await h.Fixture.AssetsStore.ReadAssetsAsync(coldAccount,default);
        var restored=LocalItemRules.All(cold).Single(x=>x.Template.TemplateId==item.Template.TemplateId);
        Check.True(LocalItemRules.Same(item,restored));Check.Equal(item.InstanceId,restored.InstanceId);
        Check.Equal(receipt.Input,cold.Receipts[receipt.Key].Input);Check.Equal(receipt.Result,cold.Receipts[receipt.Key].Result);
        await h.Reconnect();
        var afterReconnect=LocalItemRules.All(h.Assets).Single(x=>x.Template.TemplateId==item.Template.TemplateId);
        Check.True(LocalItemRules.Same(item,afterReconnect));Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
    }
}
