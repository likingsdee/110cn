using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class AbaddonTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>100;
    }
    private static async Task<Fixture> AbaddonFixture(string name,Guid? owner=null)
    {
        var f=await StormFixture(name,owner);
        try
        {
            var character=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(6071,1)}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,character.Id,LocalDungeonPhase.Selecting,100,LocalAbaddonRules.Ids);return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static LocalDungeonExecutor AbaddonExecutor(Fixture f,ILocalAssetsStore? assets=null)=>new(f.Store,new AbaddonTowns(),AbaddonTests.Catalog(),new FoundationExecutor(),assets??f.Store,f.Quests,true);
    private static async Task<LocalDungeonOutcome> AbaddonExecute(Fixture f,SessionCommand command)
        =>(LocalDungeonOutcome)f.Apply(await AbaddonExecutor(f).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task AbaddonClear(Fixture f)
    {
        var d=f.Run.Definition!;var path=d.Id==100000160?d.Rooms.Where(row=>row.Y==1).OrderBy(row=>row.X):d.Rooms.OrderBy(row=>row.X);
        foreach(var room in path)
        {
            if(room!=f.Run.Room)
            {Check.Equal(LocalDungeonStatus.RoomStarted,(await AbaddonExecute(f,new LocalDungeonMoveCommand(room.X,room.Y))).Result);await AbaddonExecute(f,new LocalDungeonLoadedCommand());}
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)await Kill(f,(ushort)(first+i));
        }
        Check.True(f.Run.DungeonCleared);
    }
    private static async Task AbaddonReturn(Fixture f)
    {
        var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        f.Apply(await revival.ExecuteAsync(new LocalDungeonReturnCommand(),f.Context,default));
        f.Apply(await revival.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await AbaddonExecute(f,new LocalDungeonSelectCommand(0))).Result);
    }
    internal static async Task AbaddonLifecycle()
    {
        await using var f=await AbaddonFixture("abaddon-five");var character=f.Account.Selected!;var catalog=AbaddonTests.Catalog();
        Check.Equal(5,catalog.AvailableForCharacter(100,character).Length);Check.Equal(2,catalog.AvailableForCharacter(100,character with {Level=95}).Length);
        Check.True(catalog.AvailableForCharacter(100,character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}}).IsEmpty);
        ulong experience=character.Gameplay.Progression.Experience;long coins=f.Assets.Coin;
        foreach(uint id in LocalAbaddonRules.Ids)
        {
            var enter=new LocalDungeonEnterCommand(id,true,0);
            Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(f,enter)).Result);long revision=f.Assets.Revision;
            Check.Equal(LocalDungeonStatus.EntryReplay,(await AbaddonExecute(f,enter)).Result);Check.Equal(revision,f.Assets.Revision);
            Check.Equal((ushort)(id<100000159?156:146),f.Account.Selected!.Gameplay.Progression.Fatigue);
            await AbaddonExecute(f,new LocalDungeonLoadedCommand());
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
            if(id==100000157)
            {
                long now=Stopwatch.GetTimestamp();var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor(),()=>now);
                Check.Equal(LocalRevivalStatus.Dead,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),f.Context,default)).Outcome!).Result);
                Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await revival.ExecuteAsync(new LocalCoinRevivalCommand(character.Id),f.Context,default)).Outcome!).Result);
                var expiry=new LocalDeathExpiryCommand(f.Run.RunId,f.Run.DeathCycle);
                now+=(long)(Stopwatch.Frequency*3.49);Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)(await revival.ExecuteAsync(expiry,f.Context,default)).Outcome!).Result);
                now+=Stopwatch.Frequency/10;Check.Equal(LocalRevivalStatus.Revived,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(expiry,f.Context,default)).Outcome!).Result);
                Check.Equal(coins,f.Assets.Coin);Check.True(f.Run.Death is null);
            }
            await AbaddonClear(f);var history=await f.Store.ReadAbaddonHistoryAsync(f.Account,default);
            var progress=LocalAbaddonRules.Progress(history.Single(),LocalAbaddonRules.Day(history,DateTimeOffset.UtcNow));
            Check.Equal((byte)10,progress.Floors);Check.True(progress.Registered);Check.Equal(id>=100000159,progress.Cleared);
            Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
            Check.Equal(0U,LocalItemRules.All(f.Assets).Where(item=>item.Template.TemplateId==10313060).Aggregate(0U,(sum,item)=>sum+item.Count));
            ushort boss=(ushort)(LocalDungeonNavigation.ActorBase(f.Run)+f.Run.Room!.Monsters.Length-1);
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,character.Id))).Result);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            var timeHistory=await f.Store.ReadAbaddonHistoryAsync(f.Account,default);
            var times=LocalAbaddonMailRules.Times(timeHistory,f.Run,uint.MaxValue/2);
            Check.Equal(f.Run.ClearElapsedMilliseconds,times.Best);
            var legacy=timeHistory.Select(character=>character with {Receipts=character.Receipts.ToImmutableDictionary(pair=>pair.Key,pair=>
                pair.Key.EndsWith(":result",StringComparison.Ordinal)?pair.Value with {Result=JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(pair.Value.Result)! with {AbaddonTimes=null})}:pair.Value)}).ToImmutableArray();
            Check.Equal(times.Best,LocalAbaddonMailRules.Times(legacy,f.Run,uint.MaxValue/2).Best);
            long resultRevision=f.Assets.Revision;
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);Check.Equal(resultRevision,f.Assets.Revision);
            Check.Equal(0U,LocalItemRules.All(f.Assets).Where(item=>item.Template.TemplateId==10313060).Aggregate(0U,(sum,item)=>sum+item.Count));
            Check.Equal(id<100000159?6:7,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
            var settled=f.Context.Snapshot.Get<LocalDungeonSettlementState>();
            Check.Equal(LocalDungeonSettlementStatus.Scroll,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
            Check.Equal(settled,f.Context.Snapshot.Get<LocalDungeonSettlementState>());
            Check.Equal(resultRevision,f.Assets.Revision);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonFreeCardCommand(0,true,[0]))).Result);
            Check.Equal(resultRevision,f.Assets.Revision);
            Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(0))).Result);
            Check.Equal(LocalDungeonStatus.SelectorOpened,(await AbaddonExecute(f,new LocalDungeonSelectCommand(0))).Result);
        }
        await AbaddonExecute(f,new LocalDungeonEnterCommand(100000159,true,0));await AbaddonExecute(f,new LocalDungeonLoadedCommand());
        var d=f.Run.Definition!;
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(f.Run,10,0));
        await AbaddonReturn(f);
        var fourth=AbaddonTests.Catalog().PreparedDefinitions().Single(row=>row.Id==100000160);var source=fourth.Rooms.Single(row=>row.X==2&&row.Y==0);
        var warp=f.Run with {Definition=fourth,Room=source,ClearedRooms=ImmutableHashSet.Create(((byte)2,(byte)0))};
        Check.Equal((byte)10,LocalDungeonNavigation.Destination(warp,10,1).X);
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(warp with {ClearedRooms=[]},10,1));
    }
    internal static async Task AbaddonFailures()
    {
        await using var f=await AbaddonFixture("abaddon-failures");var enter=new LocalDungeonEnterCommand(100000159,true,0);long revision=f.Assets.Revision;
        await Sql(f,"CREATE TRIGGER abort_abaddon BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='abaddon rollback'");
        try{await AbaddonExecute(f,enter);}catch(LocalEntryPersistenceException){}
        Check.Equal(revision,f.Assets.Revision);Check.True((await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single().Receipts.IsEmpty);
        await Sql(f,"DROP TRIGGER abort_abaddon");
        var cause=new IOException("abaddon unknown commit");var unknown=new UnknownStore(f.Store,cause);
        using(var effect=(await AbaddonExecutor(f,unknown).ExecuteAsync(enter,f.Context,default)).Prepared!)
        {try{effect.Commit();throw new InvalidDataException("Unknown commit was swallowed");}catch(IOException error){Check.True(ReferenceEquals(error,cause));}}
        Check.Equal(revision,f.Assets.Revision);var recovered=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal((ushort)146,recovered.Selected!.Gameplay.Progression.Fatigue);f.Account=recovered;f.Assets=await f.Store.ReadAssetsAsync(recovered,default);
        Check.Equal(1,(await f.Store.ReadAbaddonHistoryAsync(f.Account,default)).Single().Receipts.Count);
        // The unknown-COMMIT owner ends here. A new login reads its actual admission.
        ushort selected=f.Account.Selected!.Id;await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        await AbaddonSelect(f,selected);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(f,enter)).Result);Check.Equal((ushort)146,f.Account.Selected!.Gameplay.Progression.Fatigue);
        var history=await f.Store.ReadAbaddonHistoryAsync(f.Account,default);var admitted=history.Single();long day=LocalAbaddonRules.Day(history,DateTimeOffset.UtcNow);
        var first=AbaddonTests.Catalog().PreparedDefinitions().Single(row=>row.Id==100000157);var run=f.Run with {Definition=first,RunId=Guid.NewGuid()};
        var others=Enumerable.Range(2,3).Select(id=>
        {
            var input=new LocalAbaddonEntry(LocalAbaddonRules.Policy,(ushort)id,Guid.NewGuid(),100000157,day,1,first.ResourceHash,0);
            string key=LocalAbaddonRules.EntryKey(input.Run);return new LocalAbaddonHistory((ushort)id,"Bound",ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(key,new(key,JsonSerializer.Serialize(input),"admitted",1)));
        }).ToImmutableArray();
        Check.Throws<InvalidDataException>(()=>LocalAbaddonRules.Plan(f.Account,f.Assets,run,others.Add(admitted),DateTimeOffset.UtcNow));
        Check.Equal((ushort)0,LocalAbaddonRules.Plan(f.Account,f.Assets,run,others.Add(admitted),DateTimeOffset.UtcNow.AddDays(1)).Fatigue);
        var corrupt=admitted with {Receipts=admitted.Receipts.SetItem(LocalAbaddonRules.EntryKey(f.Run.RunId),f.Assets.Receipts[LocalAbaddonRules.EntryKey(f.Run.RunId)] with {Result="changed"})};
        Check.Throws<InvalidDataException>(()=>LocalAbaddonRules.Progress(corrupt,day));
        await AbaddonExecute(f,new LocalDungeonLoadedCommand());await AbaddonReturn(f);
        var zero=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Progression=f.Account.Selected.Gameplay.Progression with {Fatigue=0}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,zero,f.Assets,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(f,new LocalDungeonEnterCommand(100000157,true,0))).Result);
        await AbaddonExecute(f,new LocalDungeonLoadedCommand());await AbaddonReturn(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(f,enter)).Result);Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);

        await using var material=await AbaddonFixture("abaddon-material-failure");await AbaddonExecute(material,enter);await AbaddonExecute(material,new LocalDungeonLoadedCommand());await AbaddonClear(material);
        ushort boss=LocalDungeonNavigation.ActorBase(material.Run);await Execute(material,Confirmation(boss,material.Account.Selected!.Id));
        await Sql(material,"CREATE TRIGGER abort_abaddon_reward BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%abaddon-fixed:%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='fixed material rollback'; END IF; END");
        revision=material.Assets.Revision;Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(material,Play())).Result);
        Check.Equal(revision,material.Assets.Revision);Check.True(!material.Assets.Receipts.ContainsKey(LocalAbaddonRules.RewardKey(material.Run.AbaddonEntry!.Day)));
        await Sql(material,"DROP TRIGGER abort_abaddon_reward");
        try{await Execute(material,Play(),new UnknownStore(material.Store,cause));throw new InvalidDataException("Unknown material commit was swallowed");}
        catch(IOException error){Check.True(ReferenceEquals(cause,error));}
        var saved=await material.Store.ReadLocalEntryAsync(material.Account.OwnerGuid,material.Account.Epoch,default);
        var cold=await material.Store.ReadAssetsAsync(saved,default);Check.True(LocalItemRules.All(cold).All(item=>item.Template.TemplateId!=10313060));
        Check.Equal(14U,saved.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);
        Check.Equal(revision,material.Assets.Revision);var claims=await material.Store.ReadAbaddonHistoryAsync(saved,default);
        Check.True(LocalAbaddonRules.Progress(claims.Single(),LocalAbaddonRules.Day(claims,DateTimeOffset.UtcNow)).Rewarded);

        await using var binding=await AbaddonFixture("abaddon-three-real-characters");ushort original=binding.Account.Selected!.Id;
        using(var save=await binding.Store.PrepareSaveAsync(binding.Account,binding.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){save.Commit();binding.Account=save.Proposed;}
        for(int index=0;index<3;index++)
            using(var create=await binding.Store.PrepareCreateAsync(binding.Account,"冥渊绑定"+index,new CommerceIntegrationTests.Characters().Get(0)!,1,default)){create.Commit();binding.Account=create.Proposed;}
        foreach(ushort id in binding.Account.Characters.Where(c=>c.Id!=original).Select(c=>c.Id).ToArray())
        {
            await AbaddonSelect(binding,id);var qualified=binding.Account.Selected! with {Level=100,Gameplay=binding.Account.Selected!.Gameplay with
                {Initialized=true,Progression=binding.Account.Selected.Gameplay.Progression with {Hp=100,Mp=80,Fatigue=0,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)},
                    Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(6071,1)}}};
            using(var write=await binding.Store.PrepareGameplayChangeAsync(binding.Account,binding.Assets,qualified,binding.Assets,default))
            {write.Commit();binding.Account=write.ProposedAccount;binding.Assets=write.ProposedAssets;}
            Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(binding,new LocalDungeonEnterCommand(100000157,true,0))).Result);
            await AbaddonExecute(binding,new LocalDungeonLoadedCommand());await AbaddonReturn(binding);
        }
        await AbaddonSelect(binding,original);Check.Equal(LocalDungeonStatus.Rejected,(await AbaddonExecute(binding,new LocalDungeonEnterCommand(100000158,true,0))).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(binding,enter)).Result);
    }
    private static async Task AbaddonSelect(Fixture f,ushort id)
    {
        if(f.Account.Phase!=LocalEntryPhase.CharacterList)
            using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){save.Commit();f.Account=save.Proposed;}
        using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==id)},false,default)){save.Commit();f.Account=save.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);f.Recovery=null;f.Settlement=null;f.ActorSpace=null;
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,id,LocalDungeonPhase.Selecting,100,LocalAbaddonRules.Ids);
    }
}
