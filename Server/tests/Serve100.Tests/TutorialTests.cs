using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
namespace Serve100.Tests;

internal static partial class TutorialTests
{
    private sealed class Catalog:ILocalTutorialCatalog,ILocalDungeonCatalog
    {
        public LocalTutorialDefinition Definition=new(0,new(777,1,0,0,0,new(0,0,778,[]))
            {Rooms=[new(0,0,778,[])],ResourceHash=new('A',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableClearReward=true,EntryFatigueCost=4,RoomFatigueCost=0},new(38,0,1677,222,5),new('B',64));
        public LocalTutorialDefinition? Get(byte job)=>job==Definition.Job?Definition:null;
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter c)=>gate==LocalTutorialRules.Gate&&LocalTutorialRules.Match(c,this) is {} d?[d.Dungeon.Id]:[];
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter c,uint hint,ImmutableArray<ushort> eligible)
            =>gate==LocalTutorialRules.Gate&&LocalTutorialRules.Match(c,this) is {} d&&d.Dungeon.Id==id?d.Dungeon:null;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area<2&&x<3000&&y<1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public LocalTownPoint? RoomEntry(ushort town,byte level)=>new(38,1,450,234,5);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Tutorial swordman native entry during initialization has one ordered admission",()=>NativeEntryTcp(0));
        yield return("Tutorial female gunner native entry during initialization has one ordered admission",()=>NativeEntryTcp(5));
        yield return("Tutorial priest native entry activates loader after admission and preserves replay",()=>NativeEntryTcp(4));
        yield return("Tutorial early loading position is observation only and preserves phase and durable lease guards",LoadingPosition);
        yield return("Tutorial native select independent flag count key vectors retain legacy layout",Vectors);
        yield return("Tutorial new creation pending admission entry replay rollback completion and cold restoration",Lifecycle);
        yield return("Tutorial real TCP first143 and120 wait for native entry and duplicates preserve fatigue assets and completion",async()=>{await Tcp(143);await Tcp(120);});
        yield return("Tutorial uncertain COMMIT before and after retires owner and restores saved progress",UnknownCommit);
        yield return("Tutorial terminal clear without type3 boss automatically returns town after durable completion and retries rollback",()=>Tcp(143,true));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF sixteen tutorial job definitions maps return points and isolated new character templates",Actual);}
    private static Task Vectors()
    {
        var c=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Opening",0,1,1,0,c.Stats,38,1,450,234,5,3,c.SourceHash);
        var view=LocalEntryModule.View(character);
        var legacy=LocalEntryPackets.Select(view);Check.Equal(234,legacy.Length);
        var done=LocalEntryPackets.Select(view,nativeOpening:true);Check.Equal(234,done.Length);
        Check.Bytes(new byte[16],done[206..222]);Check.Bytes(Convert.FromHexString("0000011F0000000000000000"),done[222..]);
        var pending=LocalEntryPackets.Select(view with {TutorialDone=false},nativeOpening:true);Check.Equal(233,pending.Length);
        Check.Bytes(new byte[27],pending[206..]);Check.Bytes(legacy[..222],done[..222]);
        Check.True(LocalEntryPackets.ReadBootstrapRequest(Convert.FromHexString("001F00000001")).CompletesOpening);
        Check.True(!LocalEntryPackets.ReadBootstrapRequest(Convert.FromHexString("002400000001")).CompletesOpening);
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"TutorialBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"TutorialBoot"}
        ?ValueTask.FromResult(new CommandEffect("TutorialBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(bool pending=true,bool combat=false,Catalog? supplied=null)
    {
        var catalog=supplied??new Catalog();var d=catalog.Definition;
        if(combat)
        {
            var start=new LocalDungeonRoom(0,0,778,[new(101,1,0)]);var last=new LocalDungeonRoom(1,0,779,[new(102,1,0)]);
            catalog.Definition=d=d with {Dungeon=d.Dungeon with {Start=start,Rooms=[start,last],BossX=1,DisableDrops=true}};
        }
        var file=Path.Combine(Program.Work,"tutorial-"+Guid.NewGuid().ToString("N")+".db");var store=new SqliteStateStore(file);
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Job=d.Job,Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)
            {Tutorial=pending?new(d.Dungeon.Id,d.Hash,d.ReturnPoint):null}};
        using(var write=await store.PrepareCreateAsync(account,"Opening",template,1,default)){write.Commit();account=write.Proposed;}
        Check.Equal(pending?(ushort)0:(ushort)1,account.Characters.Single().Area);
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        return(new(){EntryStore=store,AssetsStore=store,File=file,Account=account,Assets=await store.ReadAssetsAsync(account,default)},catalog);
    }
    private static ICommandExecutor Executor(QuestCinematicTests.Fixture f,Catalog catalog,ILocalAssetsStore? store=null)=>
        new LocalTutorialExecutor(f.Store,store??f.Store,catalog,new Towns(),new LocalAssetsExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),
                new LocalDungeonExecutor(f.Store,new Towns(),catalog,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),new Towns()),f.Store),true)));
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    private static async Task Lifecycle()
    {
        var(f,c)=await Create();var pending=f.Account.Selected!.Gameplay.Tutorial;string facts=f.Facts();
        var forged=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Tutorial=pending! with {Completed=true}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,forged,f.Assets,default);});
        var plan=LocalTutorialRules.Complete(f.Account,f.Assets,c);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareTutorialCompletionAsync(f.Account,f.Assets,plan with {Assets=f.Assets with {Cera=1}},default);});
        using(var write=await f.Store.PrepareTutorialCompletionAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER tutorial_failure BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'tutorial failure'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareTutorialCompletionAsync(f.Account,f.Assets,plan,default);});}
        finally{f.Sql("DROP TRIGGER tutorial_failure");}
        Check.Equal(facts,f.Facts());
        var old=c.Definition;c.Definition=old with {Hash=new('C',64)};
        Check.Throws<InvalidDataException>(()=>LocalTutorialRules.Complete(f.Account,f.Assets,c));c.Definition=old;
        await using var owner=new GameSession(8,new Bootstrap(f,Executor(f,c)));
        await f.Reconnect(owner.Id);
        // Exercise admission before the normal second town synchronization.
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();f.Account=write.Proposed;}
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));
        var selected=(LocalEntryOutcome)(await owner.SubmitAsync(new LocalSelectCommand(0))).Outcome!;
        Check.Equal(LocalEntryStatus.Selected,selected.Status);Check.Equal((ushort)0,selected.State.Selected!.Area);
        Check.True(LocalTutorialRules.Pending(selected.State.Selected));
        var denied=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(778))).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,denied.Result);Check.Equal(LocalEntryPhase.Selected,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        var admission=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(777))).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,admission.Result);Check.Equal(LocalEntryPhase.TownReady,admission.Account.Phase);
        var enter=new LocalDungeonEnterCommand(777,true,0);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(778,true,0))).Outcome!).Result);
        c.Definition=old with {Hash=new('C',64)};
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(enter)).Outcome!).Result);
        c.Definition=old;
        f.Sql("CREATE TRIGGER tutorial_entry_failure BEFORE UPDATE ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'tutorial entry failure'); END");
        try{Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(enter)).Outcome!).Result);}
        finally{f.Sql("DROP TRIGGER tutorial_entry_failure");}
        Check.Equal((ushort)156,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        var started=(LocalDungeonOutcome)(await owner.SubmitAsync(enter)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted,started.Result);Check.Equal((ushort)152,started.Account.Selected!.Gameplay.Progression.Fatigue);
        long revision=started.Account.Selected.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,((LocalDungeonOutcome)(await owner.SubmitAsync(enter)).Outcome!).Result);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        var result=(LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialCompleteCommand())).Outcome!;
        Check.True(result.Completed);Check.True(result.Account.Selected!.Gameplay.Tutorial!.Completed);Check.Equal(c.Definition.ReturnPoint,LocalTownRules.Point(result.Account.Selected));
        Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(f.Assets.Cera,result.Assets!.Cera);Check.Equal(f.Assets.Gold,result.Assets.Gold);Check.Equal(f.Assets.Coin,result.Assets.Coin);Check.Equal(f.Assets.Items.Length,result.Assets.Items.Length);
        f.Account=result.Account;f.Assets=result.Assets;await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.Tutorial!.Completed);
        Check.Throws<InvalidDataException>(()=>LocalTutorialRules.Complete(f.Account,f.Assets,c));
        var(legacy,_)=await Create(false);Check.True(legacy.Account.Selected!.Gameplay.Tutorial is null);
        await legacy.Reconnect(Guid.NewGuid());Check.True(legacy.Account.Selected!.Gameplay.Tutorial is null);
    }
    private static async Task Tcp(ushort firstSync,bool finish=false)
    {
        var(f,c)=await Create(combat:finish);
        var quests=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(3145,LocalGameplayRulesTests.MeetNpc
            .Replace("[normal]","[epic]",StringComparison.Ordinal).Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n3 -1\n[/dungeon info]\n"));
        var questModule=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync);
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,Executor(f,c));
        await using var owner=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(owner.Id);
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();f.Account=write.Proposed;}
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));using var module=new LocalEntryModule(f.Store,[],()=>0);
        var routes=questModule.Routes(LocalAssetsModule.Routes(module.Routes()));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalTutorialModule.Routes(LocalDungeonCombatModule.Routes(routes,quests),questModule)),new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,4,[0,0],10);
        var select=await LocalEntryTests.ReadExpected(socket,1,4,10);Check.Equal(233,select.Body.Length);Check.Bytes(new byte[27],select.Body[206..]);
        await LocalEntryTests.ReadExpected(socket,0,1378,10);
        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),9);
        await LocalEntryTests.Send(socket,firstSync,firstSync==143?Convert.FromHexString("002400000001"):[],11);await LocalEntryTests.ReadExpected(socket,1,firstSync,11);
        foreach(ushort opcode in new ushort[]{376,2,2,124,53})await LocalEntryTests.ReadExpected(socket,0,opcode,11);
        // Initial projections finish without admitting a run. C63 is a stream
        // barrier: unsolicited loader/map notifications would fail the next read.
        foreach(ushort opcode in new ushort[]{13,14,53})await LocalEntryTests.ReadExpected(socket,0,opcode,11);
        Check.Bytes(new byte[13],(await LocalEntryTests.ReadExpected(socket,0,413,11)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,11);
        foreach(byte list in new byte[]{47,48})
            Check.Bytes([list,0,0],(await LocalEntryTests.ReadExpected(socket,0,13,11)).Body);
        Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,561,11)).Body);
        await LocalEntryTests.ReadExpected(socket,0,21,11);await LocalEntryTests.ReadExpected(socket,0,356,0);
        await LocalEntryTests.Send(socket,63,[],30);
        await LocalEntryTests.ReadExpected(socket,1,63,30);await LocalEntryTests.ReadExpected(socket,0,53,30);
        Check.Equal(LocalDungeonPhase.Idle,(owner.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty).Phase);
        Check.Equal((ushort)156,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Area);
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("09030000"),12);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,12)).Body);
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("090300000000000000FFFF00000000000000000000"),13);
        await LocalEntryTests.ReadExpected(socket,1,16,13);
        foreach(ushort opcode in new ushort[]{27,5,2,2,28,29,36,2,120})await LocalEntryTests.ReadExpected(socket,0,opcode,13);
        Check.Equal(777u,owner.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        Check.Equal((ushort)152,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        if(finish)
        {
            async Task Load(ushort seq)
            {
                await LocalEntryTests.Send(socket,37,new byte[8],seq);await LocalEntryTests.ReadExpected(socket,1,37,seq);
                foreach(ushort op in new ushort[]{37,30,120,36})await LocalEntryTests.ReadExpected(socket,0,op,seq);
            }
            async Task Kill(ushort actor,ushort seq)
            {
                var death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
                await LocalEntryTests.Send(socket,39,death,seq);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(socket,0,38,seq)).Body);
            }
            Guid runId=owner.Snapshot.Get<LocalDungeonState>()!.RunId;
            Check.True(!((LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialFinishRunCommand(runId))).Outcome!).Completed);
            await Load(14);await Kill(402,15);
            Check.True(!((LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialFinishRunCommand(runId))).Outcome!).Completed);
            var move=new byte[100];move[0]=1;await LocalEntryTests.Send(socket,45,move,16);
            foreach(var (cls,op) in new (byte,ushort)[]{(1,45),(0,29),(0,36)})await LocalEntryTests.ReadExpected(socket,cls,op,16);
            await Load(17);
            f.Sql("CREATE TRIGGER tutorial_finish_failure BEFORE UPDATE ON local_entry_characters WHEN NEW.gameplay_json LIKE '%\"Completed\":true%' BEGIN SELECT RAISE(ABORT,'tutorial finish rollback'); END");
            try
            {
                await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),24);
                await Kill(403,18);await LocalEntryTests.Send(socket,120,[],19);await LocalEntryTests.ReadExpected(socket,1,120,19);
                Check.True(LocalTutorialRules.Pending(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
                Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Active.IsEmpty);
                Check.True(owner.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1,0)));
                Check.True(!((LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialFinishRunCommand(Guid.NewGuid()))).Outcome!).Completed);
                var pendingAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;var pendingAssets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                var cleared=owner.Snapshot.Get<LocalDungeonState>()!;
                Check.Throws<InvalidDataException>(()=>LocalTutorialRules.RequireClearedOpening(pendingAccount,pendingAssets with {Receipts=pendingAssets.Receipts.Clear()},c.Definition,cleared,runId));
                Check.Throws<InvalidDataException>(()=>LocalTutorialRules.RequireClearedOpening(pendingAccount with {Epoch=pendingAccount.Epoch+1},pendingAssets,c.Definition,cleared,runId));
            }
            finally{f.Sql("DROP TRIGGER tutorial_finish_failure");}
            await Kill(403,20);
            foreach(ushort op in new ushort[]{2,23,24})await LocalEntryTests.ReadExpected(socket,0,op,20);
            await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),21);
            await ReadAcceptedOpeningQuest();
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.True(account.Selected!.Gameplay.Tutorial!.Completed);
            Check.Equal(c.Definition.ReturnPoint,LocalTownRules.Point(account.Selected));Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(2,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);string finishedFacts=f.Facts();
            await LocalEntryTests.ReadExpected(socket,1,143,21);
            Check.Equal(finishedFacts,f.Facts());f.Account=account;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.Tutorial!.Completed);return;
        }
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),1);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,1)).Body);Check.True(LocalTutorialRules.Pending(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),2);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,2)).Body);
        await LocalEntryTests.ReadExpected(socket,0,2,2);await LocalEntryTests.ReadExpected(socket,0,23,2);await LocalEntryTests.ReadExpected(socket,0,24,2);
        await ReadAcceptedOpeningQuest();
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Tutorial!.Completed);string saved=f.Facts();
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),3);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,3)).Body);Check.Equal(saved,f.Facts());

        async Task ReadAcceptedOpeningQuest()
        {
            Check.Bytes(Convert.FromHexString("01490C0100000000"),(await LocalEntryTests.ReadExpected(socket,1,31,9)).Body);
            Check.Bytes(Convert.FromHexString("01000000490C01000000"),(await LocalEntryTests.ReadExpected(socket,0,561,9)).Body);
            await LocalEntryTests.ReadExpected(socket,0,21,9);await LocalEntryTests.ReadExpected(socket,0,356,0);
        }
    }
    private sealed class FaultStore(SqliteStateStore actual,bool after):ILocalAssetsStore
    {
        public IOException Cause=new("Synthetic tutorial uncertain COMMIT");public int Calls;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
            =>new Write(this,await actual.PrepareTutorialCompletionAsync(expected,before,plan,token),after);
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,bool after):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(after)actual.Commit();throw owner.Cause;}
            public void Dispose()=>actual.Dispose();
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var(f,c)=await Create();var store=new FaultStore(f.Store,after);await using var owner=new GameSession(8,new Bootstrap(f,Executor(f,c,store)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalTutorialCompleteCommand());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);Check.Equal(1,store.Calls);
            Check.True(LocalTutorialRules.Pending(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
            await f.Reconnect(Guid.NewGuid());Check.Equal(after,f.Account.Selected!.Gameplay.Tutorial!.Completed);
        }
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalTutorialCatalog(resources);Check.Equal(16,catalog.Prepare());var towns=new LocalTownRoutes(resources);towns.Prepare();
        var templates=new LocalCharacterTemplates(resources);templates.Prepare();var skills=new LocalSkillCatalog(resources);var progression=new LocalProgressionCatalog(resources);
        byte[] jobs=Enumerable.Range(0,16).Select(i=>(byte)i).ToArray();skills.Prepare(jobs);progression.Prepare(jobs);
        var initialized=new LocalGameplayCharacterTemplates(templates,skills,progression,tutorials:catalog);
        foreach(byte job in jobs)
        {
            var d=catalog.Get(job)!;Check.Equal(job,d.Job);Check.True(d.Dungeon.Rooms.Contains(d.Dungeon.Start));Check.True(d.Dungeon.Rooms.All(r=>r.MapId!=0));
            Check.True(!d.Dungeon.UsesOrdinaryRewards);Check.True(d.Dungeon.DisableClearReward);Check.Equal((ushort)0,d.Dungeon.RoomFatigueCost);
            Check.True(d.Dungeon.DisableDrops);Check.True(!d.Dungeon.AllowsOrdinaryMonsterDrops);
            var run=LocalDungeonState.Empty with {Definition=d.Dungeon};
            Check.True(d.Dungeon.Rooms.SelectMany(r=>r.Monsters).All(m=>!LocalAwakeningMaterialDropRules.Eligible(run,m)));
            var template=initialized.Get(job)!;Check.Equal(d.Dungeon.Id,template.Gameplay.Tutorial!.Dungeon);
            Check.True(towns.AllowsPosition(d.ReturnPoint.Town,d.ReturnPoint.Area,1,d.ReturnPoint.X,d.ReturnPoint.Y));
        }
        return Task.CompletedTask;
    }
}
