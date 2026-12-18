using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonCoordinatorTests
{
    internal const uint WisdomFixturePass=490014522;
    internal static LocalItemTemplate WisdomTemplate(uint id)=>new(id,LocalItemKind.Stackable,
        id==WisdomFixturePass?(ushort)65:(ushort)121,id==WisdomFixturePass?(ushort)120:(ushort)176,
        ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64)){WeaponQualification=LocalWeaponQualification.None};

    internal sealed class PartyWisdomTowns(int gate=LocalWisdomRules.Gate) : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>gate;
    }
    internal sealed class PartyWisdomCatalog : ILocalDungeonCatalog
    {
        private readonly LocalDungeonRoom _start=new(0,0,100000221,[]);
        private readonly LocalDungeonRoom _boss=new(1,0,100000222,[
            new(100,135,0),new(101,135,0){HellPhase=1},new(102,135,0){HellPhase=2},
            new(109010632,135,3){HellPhase=3},new(LocalWisdomRules.PillarMarker,135,0){HellPhase=8}]);
        public ImmutableArray<uint> Available(int gate,byte level)=>LocalWisdomRules.SupportedGate(gate)&&level>=96?[LocalWisdomRules.Dungeon]:[];
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)=>character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12177)!=0
            ?Available(gate,character.Level):[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible,byte difficulty)
            =>id==LocalWisdomRules.Dungeon?GetPartyWisdomForCharacter(gate,character,difficulty,0):null;
        public LocalDungeonDefinition? GetPartyWisdomForCharacter(int gate,LocalCharacter character,byte difficulty,uint seed)
        {
            if(difficulty>1||AvailableForCharacter(gate,character).IsEmpty)return null;
            var gear=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),(uint)character.Id+200,45);
            var fragments=new LocalDungeonDropReward(0,WisdomTemplate(LocalWisdomRules.Fragment)){PvfDungeonReward=true};
            var reward=new LocalWisdomReward(LocalWisdomRules.BoostedPolicy,new('D',64),10000,2,gear)
            {
                PillarRewards=true,NormalMaterials=[fragments with {StackCount=7}],AdventureMaterials=[fragments with {StackCount=10}]
            };
            return new(LocalWisdomRules.Dungeon,96,0,1,0,_start)
            {
                HellDungeon=true,Rooms=[_start,_boss],Difficulty=difficulty,SelectableDifficulties=[0,1],ResourceHash=new('A',64),
                DisableClearReward=true,EntryTicketCount=18,WisdomPasses=[new(WisdomFixturePass,1)],EntryFatigueCost=8,RoomFatigueCost=0,
                ResourceVariant=seed%4,WisdomReward=reward
            };
        }
    }
    internal static async Task<(Fixture Party,LocalPartyDungeonCoordinator Coordinator)> CreateWisdomParty(int count=2,
        Func<ILocalAssetsStore,ILocalGuildDungeonStore,ICommandExecutor>? eventPlanner=null,int gate=LocalWisdomRules.Gate)
    {
        var f=await Fixture.Create(count);
        try
        {
            var towns=new PartyWisdomTowns(gate);var catalog=new PartyWisdomCatalog();
            foreach(var p in f.Players)
            {
                await p.Change(c=>c with {Level=(byte)(p==f.Players[0]?96:100),Gameplay=c.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12177,1)}}},f.Store);
                LocalItemAsset Stack(uint id,uint n,ushort slot)=>new(Guid.NewGuid(),WisdomTemplate(id),n,0,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
                LocalItemAsset stones=Stack(LocalWisdomRules.Ticket,24,121);
                var seed=f.Store.Accounts[p.Account.Account];
                var assets=seed.Assets with {Items=p==f.Players[0]?[stones]:[stones,Stack(WisdomFixturePass,1,65)]};
                f.Store.Accounts[p.Account.Account]=seed with {Assets=assets};await p.Publish(assets);
            }
            return (f,new(f.World,f.Store,f.Store,f.Store,towns,catalog,peerReady:_=>true,seedSource:()=>7,
                guildEventPlannerFactory:eventPlanner??((store,_)=>new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),store,clientDelegatedCombat:true))));
        }
        catch{await f.DisposeAsync();throw;}
    }

    private static Task WisdomAdmission()=>WisdomAdmission(LocalWisdomRules.Gate);
    private static async Task WisdomAdmission(int gate)
    {
        var (party,coordinator)=await CreateWisdomParty(gate:gate);await using var f=party;
        var a=f.Players[0];var b=f.Players[1];var leader=f.Leader;
        var entry=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,uint.MaxValue){Difficulty=1};
        var original=f.Store.Accounts[b.Account.Account];
        var noTickets=original.Assets with {Items=[]};
        await b.Publish(noTickets);f.Store.Accounts[b.Account.Account]=original with {Assets=noTickets};
        var selected=await coordinator.ExecuteAsync(leader,new LocalDungeonSelectCommand(0));
        Check.True(selected.Accepted,selected.Reason??"Missing shared Wisdom selector");
        Check.True((await coordinator.ExecuteAsync(leader,new LocalDungeonSelectCommand(LocalWisdomRules.Dungeon))).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(leader,entry with {Difficulty=2})).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(leader,entry with {ChallengeStage=1})).Accepted);
        var rejected=await coordinator.ExecuteAsync(leader,entry);
        Check.True(!rejected.Accepted);Check.Equal(LocalDungeonRejection.WisdomTicketUnavailable,
            ((LocalDungeonOutcome)rejected.Members.Single().Outcome).Rejection);
        Check.Equal(0,f.Store.Commits);Check.Equal(24U,f.Store.Accounts[a.Account.Account].Assets.Items.Single().Count);

        f.Store.Accounts[b.Account.Account]=original;await b.Publish(original.Assets);
        var admitted=await coordinator.ExecuteAsync(leader,entry);Check.True(admitted.Accepted,admitted.Reason??"Wisdom entry rejected");
        Check.Equal(1,f.Store.Commits);
        var runs=f.Players.Select(p=>p.Session.Snapshot.Get<LocalDungeonState>()!).ToArray();
        Check.True(runs.All(run=>run.Gate==gate&&LocalOperationHopeAdmission.IsWisdomPartyRun(run)));
        Check.Equal(runs[0].RunId,runs[1].RunId);Check.Equal(7U,runs[0].Seed);Check.Equal(runs[0].Seed,runs[1].Seed);
        Check.Equal((byte)96,runs[0].RewardLevel);Check.Equal((byte)100,runs[1].RewardLevel);
        Check.Equal(runs[0].Definition!.ResourceVariant,runs[1].Definition!.ResourceVariant);
        Check.True(runs[0].Definition!.WisdomReward!.Reward!=runs[1].Definition!.WisdomReward!.Reward);
        foreach(var p in f.Players)
        {
            var run=p.Session.Snapshot.Get<LocalDungeonState>()!;var stored=f.Store.Accounts[p.Account.Account];
            LocalWisdomRules.RequireEntry(stored.Assets,run);
            var paid=JsonSerializer.Deserialize<LocalWisdomEntryInput>(stored.Assets.Receipts[LocalWisdomRules.EntryKey(run.RunId)].Input)!;
            Check.Equal(p==a?LocalWisdomRules.Ticket:WisdomFixturePass,paid.Debits.Single().Expected!.Template.TemplateId);
            Check.Equal(p==a?18U:1U,paid.Debits.Single().Count);
            Check.Equal(p==a?6U:24U,stored.Assets.Items.Single().Count);
            Check.Equal((byte)1,run.Definition!.Difficulty);
        }
        var replay=await coordinator.ExecuteAsync(leader,entry);Check.True(replay.Accepted);Check.Equal("EntryReplay",replay.Status);
        Check.True(!(await coordinator.ExecuteAsync(leader,entry with {Difficulty=0})).Accepted);
        Check.Equal(1,f.Store.Commits);
        var paidMember=f.Store.Accounts[b.Account.Account];
        f.Store.Accounts[b.Account.Account]=paidMember with {Assets=paidMember.Assets with {Receipts=noTickets.Receipts}};
        Check.True(!(await coordinator.ExecuteAsync(leader,entry)).Accepted);
        Check.Equal(1,f.Store.Commits);
    }

    private static async Task WisdomFourMembers()
    {
        var (party,coordinator)=await CreateWisdomParty(4);await using var f=party;
        var follower=f.Players[^1];var qualified=follower.Account.Selected!;
        var select=new LocalDungeonSelectCommand(LocalWisdomRules.Dungeon);
        var enter=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0);
        await follower.Change(c=>c with {Level=95},f.Store);
        Check.True(!(await coordinator.ExecuteAsync(f.Leader,select)).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(f.Leader,enter)).Accepted);
        await follower.Change(c=>qualified with {Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty}},f.Store);
        Check.True(!(await coordinator.ExecuteAsync(f.Leader,select)).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(f.Leader,enter)).Accepted);
        Check.Equal(0,f.Store.Commits);

        await follower.Change(_=>qualified,f.Store);
        Check.True((await coordinator.ExecuteAsync(f.Leader,select)).Accepted);
        var entered=await coordinator.ExecuteAsync(f.Leader,enter);Check.True(entered.Accepted,entered.Reason??"Four-member Wisdom entry failed");
        Check.Equal(4,entered.Members.Length);Check.Equal(1,f.Store.Commits);
        var canonical=coordinator.For(f.Leader)!.Run;var gear=new HashSet<uint>();
        foreach(var p in f.Players)
        {
            var run=p.Session.Snapshot.Get<LocalDungeonState>()!;var saved=f.Store.Accounts[p.Account.Account];
            Check.Equal((byte)4,run.PartyMemberCount);Check.True(run.PartyCombatMembers.SequenceEqual(f.Players.Select(x=>x.Identity.Character)));
            Check.True(run.PartyCombatSlots.SequenceEqual(new byte[]{0,1,2,3}));Check.Equal(canonical.RunId,run.RunId);
            Check.Equal((byte)0,run.Definition!.Difficulty);Check.Equal(canonical.Definition!.ResourceVariant,run.Definition.ResourceVariant);
            Check.True(run.Definition.Rooms.Select(room=>room.MapId).SequenceEqual(new uint[]{100000221,100000222}));
            Check.Equal(canonical.ActorFirst,run.ActorFirst);
            LocalWisdomRules.RequireEntry(saved.Assets,run);
            var invoice=JsonSerializer.Deserialize<LocalWisdomEntryInput>(saved.Assets.Receipts[LocalWisdomRules.EntryKey(run.RunId)].Input)!;
            Check.Equal(p.Identity.Character,invoice.Character);
            Check.Equal(p==f.Players[0]?18U:1U,invoice.Debits.Single().Count);
            Check.Equal(p==f.Players[0]?LocalWisdomRules.Ticket:WisdomFixturePass,invoice.Debits.Single().Expected!.Template.TemplateId);
            Check.Equal(p==f.Players[0]?6U:24U,saved.Assets.Items.Single().Count);
            Check.True(gear.Add(invoice.Reward.Reward!.QualitySeed));
        }
    }
}
