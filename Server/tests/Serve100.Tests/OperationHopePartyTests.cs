using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OperationHopePartyTests
{
    internal static async Task Admission()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var towns=new LocalTownRoutes(resources);
        var rewards=new LocalOperationHopeRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        rewards.Prepare();
        foreach(int count in new[]{2,4})
        {
            await using var f=await LocalPartyDungeonCoordinatorTests.Fixture.Create(count);
            ICommandExecutor Planner(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
            {
                ICommandExecutor entry=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),assets,quests,true);
                var combat=new LocalDungeonCombatExecutor(assets,quests,new LocalGuildPartyDungeonTests.Progression(),new LocalGuildPartyDungeonTests.Experience(),entry,true,
                    operationHopeRewards:rewards);
                return new LocalDungeonSettlementExecutor(f.Store,assets,new LocalDungeonPickupExecutor(assets,combat),operationHopeRewards:rewards);
            }
            var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,towns,catalog,quests,peerReady:_=>true,guildEventPlannerFactory:Planner,seedSource:()=>26);
            foreach(var p in f.Players)
                await p.Change(c=>c with {Town=54,Area=4,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                    {Cleared=c.Gameplay.Quests.Cleared.SetItem(5936,1).SetItem(6045,1).SetItem(6170,1)}}},f.Store);
            var last=f.Players[^1];
            var unlocked=last.Account.Selected!;
            await last.Change(c=>c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Cleared=c.Gameplay.Quests.Cleared.Remove(6170)}}},f.Store);
            Check.True(!(await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(8523))).Accepted);
            Check.Equal(0,f.Store.Commits);
            await last.Change(_=>unlocked,f.Store);
            var select=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(8523));
            Check.True(select.Accepted,select.Reason??"Operation Hope selection failed");
            var entry=new LocalDungeonEnterCommand(8523,true,0){Difficulty=2};
            var quota=catalog.GetForCharacter(77,8523,unlocked,0,[],2,26,0)!.OperationHopeQuota!;
            var exhausted=unlocked.Gameplay;
            for(int i=0;i<quota.Daily;i++)
                exhausted=LocalOperationHopeAdmission.Enter(exhausted,quota,Guid.NewGuid(),DateTimeOffset.UtcNow);
            await last.Change(c=>c with {Gameplay=exhausted},f.Store);
            var denied=await coordinator.ExecuteAsync(f.Leader,entry);
            Check.True(!denied.Accepted&&denied.Members.Single().Outcome is LocalDungeonOutcome {Rejection:LocalDungeonRejection.OperationHopeCountUnavailable});
            await last.Change(c=>c with {Gameplay=exhausted with {OperationHopeEntries=exhausted.OperationHopeEntries! with {LastRun=Guid.Empty}}},f.Store);
            denied=await coordinator.ExecuteAsync(f.Leader,entry);
            Check.True(!denied.Accepted&&denied.Members.Single().Outcome is LocalDungeonOutcome {Rejection:LocalDungeonRejection.OperationHopeCountInvalid});
            Check.Equal(0,f.Store.Commits);
            Check.True(f.Players.Take(count-1).All(p=>p.Account.Selected!.Gameplay.OperationHopeEntries is null));
            await last.Change(_=>unlocked,f.Store);
            var accepted=await coordinator.ExecuteAsync(f.Leader,entry);
            Check.True(accepted.Accepted,accepted.Reason??"Operation Hope entry failed");
            var run=coordinator.For(f.Leader)!.Run;
            Check.True(run.RunId!=Guid.Empty && run.PartyMemberCount==count);
            var guard=new LocalPartyDungeonGuardExecutor(new FoundationExecutor());
            var busy=await guard.ExecuteAsync(new LocalOperationHopeSelectCommand(),new(f.Leader.Session.Id,f.Leader.Session.Snapshot),default);
            Check.True(busy.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            foreach(var p in f.Players)
            {
                var usage=p.Account.Selected!.Gameplay.OperationHopeEntries;
                Check.True(usage is {DailyUsed:1,WeeklyUsed:1} && usage.LastRun==run.RunId);
                Check.Equal(run.Seed,p.Session.Snapshot.Get<LocalDungeonState>()!.Seed);
            }
            Check.True((await coordinator.ExecuteAsync(f.Leader,entry)).Accepted);
            Check.Equal(1,f.Store.Commits);
            foreach(var p in f.Players)
            {
                var load=await coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand());
                Check.True(load.Accepted,load.Reason??"Shared Operation Hope load failed");
            }
            run=coordinator.For(f.Leader)!.Run;
            var target=run.Room!.Monsters.Select((m,i)=>(m,i)).First(pair=>pair.m.BlocksRoom);
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+target.i));
            var outsider=await coordinator.ExecuteAsync(f.Leader,LocalGuildPartyDungeonTests.Death(actor,65534));
            Check.True(!outsider.Accepted);
            var kill=await coordinator.ExecuteAsync(f.Leader,LocalGuildPartyDungeonTests.Death(actor,f.Players[1].Identity.Character));
            Check.True(kill.Accepted,kill.Reason??"Shared Operation Hope death failed");
            foreach(var p in f.Players)
                Check.True(p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(actor));
            if(count==2)await Complete(coordinator,f);
        }
    }

    private static async Task Complete(LocalPartyDungeonCoordinator coordinator,LocalPartyDungeonCoordinatorTests.Fixture f)
    {
        async Task Send(LocalPartyIdentity sender,SessionCommand command)
        {
            var result=await coordinator.ExecuteAsync(sender,command);
            Check.True(result.Accepted,result.Reason??command.GetType().Name);
        }
        async Task<ushort> KillRoom()
        {
            var run=coordinator.For(f.Leader)!.Run;
            var room=run.Room!;
            ushort boss=0;
            for(int i=0;i<room.Monsters.Length;i++)
            {
                var monster=room.Monsters[i];
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+i));
                if(!monster.BlocksRoom||run.DeadActors.Contains(actor))continue;
                await Send(f.Leader,LocalGuildPartyDungeonTests.Death(actor,f.Players[1].Identity.Character));
                if(monster.Type==3)boss=actor;
            }
            Check.True(coordinator.For(f.Leader)!.Run.ClearedRooms.Contains((room.X,room.Y)));
            return boss;
        }
        foreach(var (x,y) in new (byte X,byte Y)[]{(0,0),(1,1),(1,0),(3,1),(3,0),(6,0),(7,0)})
        {
            await KillRoom();
            var move=new LocalDungeonMoveCommand(x,y);
            await Send(f.Leader,move);
            int commits=f.Store.Commits;
            await Send(f.Leader,move);
            Check.Equal(commits,f.Store.Commits);
            foreach(var p in f.Players)await Send(p.Identity,new LocalDungeonLoadedCommand());
        }
        var terminal=coordinator.For(f.Leader)!.Run;
        int bossIndex=terminal.Room!.Monsters.IndexOf(terminal.Room.Monsters.First(monster=>monster.Type==3));
        ushort targetBoss=checked((ushort)(LocalDungeonNavigation.ActorBase(terminal)+bossIndex));
        var early=LocalDungeonSettlementTests.Confirmation(targetBoss,f.Players[1].Identity.Character) with {Sequence=31};
        await Send(f.Players[1].Identity,early);
        foreach(var p in f.Players)
            Check.Equal(p.Identity==f.Leader?(ushort)0:(ushort)31,p.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>()!.Confirmations.Single().Sequence);
        ushort boss=await KillRoom();
        Check.True(boss>0 && coordinator.For(f.Leader)!.Run.DungeonCleared);
        foreach(var p in f.Players)
            Check.Equal((ushort)6171,LocalOperationHopeMission.ClearedMission(p.Account,p.Session.Snapshot.Get<LocalAssetsSnapshot>()!,
                p.Session.Snapshot.Get<LocalDungeonState>()!)!.Id);
        foreach(var p in f.Players)
        {
            var run=p.Session.Snapshot.Get<LocalDungeonState>()!;
            var drop=run.GroundDrops.Values.Single(d=>d.MonsterActor==boss);
            byte[] input=new byte[20];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(input,drop.ObjectKey);
            var pickup=new LocalDungeonPickupCommand(drop.ObjectKey,[..input]);
            await Send(p.Identity,pickup);
            string key=LocalDungeonDropRules.PickupKey(run,run.Room!,drop.ObjectKey);
            var grants=p.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts[key].Grants;
            Check.True(grants.Length==1&&grants[0].InstanceId!=Guid.Empty);
            int committed=f.Store.Commits;
            await Send(p.Identity,pickup);
            Check.Equal(committed,f.Store.Commits);
        }
        await Send(f.Leader,new LocalDungeonTryConfirmPendingCommand());
        await Send(f.Leader,LocalDungeonSettlementTests.Confirmation(boss,f.Players[1].Identity.Character));
        await Send(f.Leader,LocalDungeonSettlementTests.Play());
        uint Material(LocalPartyDungeonCoordinatorTests.Player p)=>p.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items
            .Where(i=>i.Template.TemplateId==10307438).Aggregate(0U,(sum,i)=>sum+i.Count);
        foreach(var p in f.Players)
        {
            Check.Equal(0U,Material(p));
            await Send(p.Identity,new LocalDungeonCardScrollCommand());
            await Send(p.Identity,new LocalDungeonCardLayoutCommand());
            byte slot=LocalOperationHopeAdmission.CardMember(p.Session.Snapshot.Get<LocalDungeonState>()!);
            byte other=checked((byte)(1-slot));
            Check.True(!(await coordinator.ExecuteAsync(p.Identity,new LocalDungeonFreeCardCommand(other,false,[0,other]))).Accepted);
            var free=new LocalDungeonFreeCardCommand(slot,false,[0,slot]);
            await Send(p.Identity,free);
            Check.Equal(60U,Material(p));
            int commits=f.Store.Commits;
            await Send(p.Identity,free);
            Check.Equal(commits,f.Store.Commits);
            Check.Equal(1,p.Account.Selected!.Gameplay.OperationHopeEntries!.DailyUsed);
        }
        Check.True(f.Players.All(p=>Material(p)==60));
    }
}
