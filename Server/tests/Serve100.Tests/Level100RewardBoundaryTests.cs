using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class Level100RewardBoundaryTests
{
    private const ulong InitialExperience=5717879547UL;
    private const ushort ParentId=200,ChildId=201;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 joint UInt32 quest awards persist their full UInt64 sum and replay the saturated parent display",JointClaim);
        yield return("Level100 committed monster awards prove independently saturated settlement categories and reject category forgery",Settlement);
    }

    private sealed class JointQuests : ILocalQuestCatalog
    {
        private static readonly LocalQuestDefinition Child=LocalQuestCatalog.Parse(ChildId,LocalGameplayRulesTests.MeetNpc
            .Replace("1 90","1 100",StringComparison.Ordinal).Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","901\n[/int data]",StringComparison.Ordinal)) with {Parent=ParentId};
        private static readonly LocalQuestDefinition Parent=Child with {Id=ParentId,Parent=0,Kind=LocalQuestKind.QuestClear,
            Subtype=2,Data=[ChildId],Children=[ChildId],DestinationDungeons=[3],Hash=new('A',64)};
        public ImmutableArray<LocalQuestDefinition> All=>[Parent,Child];
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>quest.Id==ChildId?3_000_000_000U:2_000_000_000U;
    }
    private sealed class Experience(bool zero=false) : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('B',64);
        public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>zero?0:type switch
            {0=>3_000_000_000U,1=>17U,3=>2_000_000_000U,_=>throw new InvalidDataException("Unexpected synthetic category")};
    }

    private static async Task JointClaim()
    {
        var f=await Fixture.Create("joint");var quests=new JointQuests();
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        foreach(ushort id in new[]{ParentId,ChildId})
        {
            var accepted=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(new LocalQuestAcceptCommand(id),f.Context,default)).Outcome!;
            Check.Equal(LocalGameplayStatus.Accepted,accepted.Result);
        }
        f.Start([new(11,100,3)],[ParentId]);
        await f.Kill(402,quests,new Experience(zero:true));
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[ChildId].Remaining[0]);
        var effect=await executor.ExecuteAsync(new LocalQuestCompleteCommand(ParentId),f.Context,default);
        Check.True(effect.Prepared is not null,((LocalGameplayOutcome?)effect.Outcome)?.Reason??"Expected joint claim preparation");
        // Disposing a prepared joint claim must leave both objectives and EXP untouched.
        effect.Prepared!.Dispose();await f.Reload();
        Check.Equal(InitialExperience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(f.Account.Selected.Gameplay.Quests.Active.ContainsKey(ParentId));
        Check.True(f.Account.Selected.Gameplay.Quests.Active.ContainsKey(ChildId));
        Check.True(!f.Assets.Receipts.ContainsKey("quest:"+ParentId)&&!f.Assets.Receipts.ContainsKey("quest:"+ChildId));
        effect=await executor.ExecuteAsync(new LocalQuestCompleteCommand(ParentId),f.Context,default);
        Check.True(effect.Prepared is not null);
        var completed=(LocalGameplayOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalGameplayStatus.Completed,completed.Result);Check.Equal(uint.MaxValue,completed.ExperienceAward);
        Check.Equal(InitialExperience+5_000_000_000UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal((ushort)10,f.Account.Selected.Gameplay.Progression.Sp);Check.Equal((ushort)3,f.Account.Selected.Gameplay.Progression.Tp);
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[ParentId]);Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[ChildId]);
        var parent=f.Assets.Receipts["quest:"+ParentId];var child=f.Assets.Receipts["quest:"+ChildId];
        Check.Equal(parent.Revision,child.Revision);
        var parentResult=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(parent.Result)!;
        var childResult=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(child.Result)!;
        Check.Equal(uint.MaxValue,parentResult.ExperienceAward);Check.Equal(3_000_000_000U,childResult.ExperienceAward);
        Check.Equal(ChildId,parentResult.TerminalQuestId);Check.Equal(ParentId,childResult.ParentQuestId);
        Check.Equal(f.Run.RunId,parentResult.DungeonRunId);Check.Equal(f.Run.RunId,childResult.DungeonRunId);
        await f.Reconnect();
        Check.Equal(InitialExperience+5_000_000_000UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(parent.Result,f.Assets.Receipts["quest:"+ParentId].Result);Check.Equal(child.Result,f.Assets.Receipts["quest:"+ChildId].Result);
        long revision=f.Account.Selected.Revision;
        foreach(var replay in new (ushort Id,uint Award)[]{(ParentId,uint.MaxValue),(ChildId,3_000_000_000U)})
        {
            var result=await executor.ExecuteAsync(new LocalQuestCompleteCommand(replay.Id),f.Context,default);
            Check.True(result.Prepared is null);Check.Equal(replay.Award,((LocalGameplayOutcome)result.Outcome!).ExperienceAward);
            Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)result.Outcome!).Result);
        }
        await f.Reload();Check.Equal(revision,f.Account.Selected!.Revision);
        Check.Equal(InitialExperience+5_000_000_000UL,f.Account.Selected.Gameplay.Progression.Experience);
    }

    private static async Task Settlement()
    {
        var f=await Fixture.Create("settlement");var quests=new LocalGameplayRulesTests.QuestCatalog();
        f.Start([new(11,100,0),new(12,100,0),new(13,100,1),new(14,100,3)],[]);
        foreach(ushort actor in new ushort[]{402,403,404,405})await f.Kill(actor,quests,new Experience());
        await f.Reload();
        ulong expected=InitialExperience+8_000_000_017UL;
        Check.Equal(expected,f.Account.Selected!.Gameplay.Progression.Experience);Check.True(f.Run.DungeonCleared);
        uint[] categories=[uint.MaxValue,17,0,2_000_000_000];Check.True(categories.SequenceEqual(f.Run.MonsterExperienceTotals));
        uint[] awards=[3_000_000_000,3_000_000_000,17,2_000_000_000];
        for(int i=0;i<awards.Length;i++)Check.Equal(awards[i],LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,checked((ushort)(402+i))).ExperienceAward);
        var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body,f.Account.Selected.Id);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),405);
        var confirmation=new LocalDungeonBossConfirmationCommand(405,f.Account.Selected.Id,body.ToImmutableArray());
        var proof=LocalDungeonSettlementRules.Proof(f.Account,f.Assets,f.Run,405,confirmation.CompleteBody);
        Check.True(categories.SequenceEqual(proof.MonsterExperienceTotals));
        // Keep the aggregate displayed sum unchanged and forge the final death's
        // projection too. Only independent receipt category accounting catches this.
        ImmutableArray<uint> moved=[uint.MaxValue,0,0,2_000_000_017];
        string bossKey=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,405);
        var receipt=f.Assets.Receipts[bossKey];var death=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        var forged=f.Assets with {Receipts=f.Assets.Receipts.SetItem(bossKey,receipt with {Result=JsonSerializer.Serialize(death with {Totals=moved})})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.Proof(f.Account,forged,f.Run with {MonsterExperienceTotals=moved},405,confirmation.CompleteBody));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.Proof(f.Account,f.Assets,f.Run with {MonsterExperienceTotals=[uint.MaxValue-1,17,0,2_000_000_000]},405,confirmation.CompleteBody));
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
        var entered=(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(confirmation,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        var playBody=new byte[53];playBody[10]=23;var play=new LocalDungeonPlayResultCommand(23,playBody.ToImmutableArray());
        var completed=(LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(play,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Completed,completed.Result);Check.Equal(0U,completed.Receipt!.ClearExperienceAward);
        Check.True(categories.SequenceEqual(completed.Receipt.MonsterExperienceTotals));
        long revision=f.Account.Selected.Revision;
        var replay=await executor.ExecuteAsync(play,f.Context,default);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,((LocalDungeonSettlementOutcome)replay.Outcome!).Result);
        await f.Reload();Check.Equal(revision,f.Account.Selected!.Revision);Check.Equal(expected,f.Account.Selected.Gameplay.Progression.Experience);
        var saved=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result)!;
        Check.True(categories.SequenceEqual(saved.MonsterExperienceTotals));Check.Equal(0U,saved.ClearExperienceAward);
    }

    // Related executor fixtures are private; share only the minimal SQLite/owner
    // setup here and reuse existing synthetic templates and progression rules.
    private sealed class Fixture
    {
        public required string Path;
        public required SqliteStateStore Store;
        public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;
        public LocalDungeonState Run=LocalDungeonState.Empty;
        private LocalDungeonSettlementState? _settlement;
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),Run)
            .Add(typeof(LocalDungeonSettlementState),_settlement??LocalDungeonSettlementState.Empty)));
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;Check.True(prepared?.Commit() is null);
            var actual=prepared?.Success??effect;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot a:Account=a;break;case LocalAssetsSnapshot a:Assets=a;break;
                    case LocalDungeonState r:Run=r;break;case LocalDungeonSettlementState s:_settlement=s;break;}
            return actual;
        }
        public void Start(ImmutableArray<LocalDungeonMonster> monsters,ImmutableHashSet<ushort> connections)
        {
            var room=new LocalDungeonRoom(0,0,901,monsters);
            var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=new('C',64),QuestConnections=connections};
            Run=new(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],definition)
                {RunId=Guid.NewGuid(),Room=room,RewardLevel=100,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        }
        public async Task Kill(ushort actor,ILocalQuestCatalog quests,ILocalDungeonExperienceCatalog experience)
        {
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),Account.Selected!.Id);
            var executor=new LocalDungeonCombatExecutor(Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),experience,new FoundationExecutor(),true);
            var effect=await executor.ExecuteAsync(new LocalDungeonDeathCommand(actor,Account.Selected.Id,body.ToImmutableArray()),Context,default);
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected committed death preparation");
            Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)Apply(effect).Outcome!).Result);
        }
        public async Task Reload()
        {Account=await Store.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,default);Assets=await Store.ReadAssetsAsync(Account,default);}
        public async Task Reconnect()
        {
            Store=new SqliteStateStore(Path);await Store.InitializeLocalEntryAsync(default);
            using(var login=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=Account.Characters.Single()},false,default))
            {select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);Run=LocalDungeonState.Empty;_settlement=null;
        }
        public static async Task<Fixture> Create(string name)
        {
            string path=System.IO.Path.Combine(Program.Work,"level100-reward-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
            var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,Progression=new(InitialExperience,10,3,0,156,156,0,100,80)}};
            using(var create=await store.PrepareCreateAsync(account,"Boundary"+name,template,1,default)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,default);
            using(var level=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},assets,default))
            {level.Commit();account=level.ProposedAccount;assets=level.ProposedAssets;}
            return new(){Path=path,Store=store,Account=account,Assets=assets};
        }
    }
}
