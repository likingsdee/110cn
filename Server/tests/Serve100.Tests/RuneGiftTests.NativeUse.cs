using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    private static readonly byte[] RuneNativeUse=Convert.FromHexString("00004100");
    public static IEnumerable<(string,Func<Task>)> NativeUseCases()
    {
        yield return("Rune native27 preserves independent4-byte use and160-byte complete talisman ACK vectors",RuneNativeWire);
        yield return("Rune native27 owner routes frozen rune sources and valid receipts while preserving ordinary lottery commands",RuneNativeOwner);
        yield return("Rune native27 replay preserves formal channel town identity and rejects changed or unconfirmed scenes",RuneNativeReplayScene);
    }
    public static IEnumerable<(string,Func<Task>)> NativeUseMySqlCases()
    {yield return("Rune native27 MySQL last box immediate replay and reconnect preserve one committed reward",RuneNativeTransaction);}
    private sealed class RuneNativeInner:ICommandExecutor
    {
        public List<SessionCommand> Calls {get;}=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();Calls.Add(command);return ValueTask.FromResult(new CommandEffect("NormalizedRune"));}
    }
    private sealed class RuneNativeStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public int Reads;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {token.ThrowIfCancellationRequested();Reads++;return Task.FromResult(assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new Exception("The rune adapter must leave all writes to the existing commerce owner");
    }
    private sealed class RuneNativeCatalog(params LocalGiftBoxDefinition[] boxes):ILocalCommerceCatalog,ILocalLotteryCatalog
    {
        public LocalGiftBoxDefinition? FindGiftBox(uint id)=>boxes.SingleOrDefault(box=>id==box.Template.TemplateId);
        public LocalLotteryDefinition? FindLottery(uint id)=>null;
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint commodity)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>0;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint npc)=>throw new InvalidDataException();
    }
    private sealed class RuneNativeItems(LocalItemTemplate source):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==source.TemplateId?source:null;}
    private static LocalGiftBoxDefinition RuneNativeDefinition()
    {
        var resources=RuneCatalog(RuneSource.Replace("1 0","1 30001"));Check.Equal(1,resources.Prepare([490708142]));
        var rune=resources.GetRandomBox(490708142)!;return new(rune.Source,0,[]){RandomUse=true,RuneRandom=rune};
    }
    private static LocalAccountSnapshot RuneNativeAccount(Guid owner)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Rune",0,100,0,1,template.Stats,38,0,450,234,5,0,template.SourceHash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80}}};
        return new("local",owner,1,LocalEntryPhase.TownReady,[character],character);
    }
    private static CommandContext RuneNativeContext(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalCommerceReplay? replay=null,
        LocalChannelState? channel=null)
    {
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets);
        if(replay is not null)modules=modules.Add(typeof(LocalCommerceReplay),replay);
        if(channel is not null)modules=modules.Add(typeof(LocalChannelState),channel);
        return new(account.OwnerGuid,new(true,0,null,modules));
    }
    private static Task RuneNativeWire()
    {
        Check.Equal(4,RuneNativeUse.Length);Check.Equal(new LocalLotteryRequest(65,false),LocalLotteryPackets.Read(RuneNativeUse));
        Check.Equal(new LocalLotteryRequest(65,true),LocalLotteryPackets.Read(Convert.FromHexString("01004100")));
        foreach(byte[] malformed in new[]{RuneNativeUse[..3],RuneNativeUse.Concat(new byte[]{0}).ToArray(),Convert.FromHexString("02004100")})
            Check.Throws<ProtocolException>(()=>LocalLotteryPackets.Read(malformed));
        byte[] core=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(core,319);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),100400002);BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),123456);
        core[114]=1;core[115]=3;core[116]=5;for(int i=119;i<153;i++)core[i]=(byte)(i+50);
        var reward=new LocalSpecialItemView(319,100400002,123456,0,core);
        var expected=Convert.FromHexString("014100").Concat(core).Concat(new byte[4]).ToArray();
        byte[] opened=LocalRuneAssetsPackets.Opened(65,reward);Check.Equal(160,opened.Length);Check.Bytes(expected,opened);
        Check.Bytes(Convert.FromHexString("000000"),LocalLotteryPackets.Rejected());
        return Task.CompletedTask;
    }
    private static async Task RuneNativeOwner()
    {
        var account=RuneNativeAccount(Guid.NewGuid());var box=RuneNativeDefinition();var now=RuneNow;
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,account.Selected!.Revision,[]);
        var grant=LocalGiftBoxRules.Grant(box.Template,1,now);
        var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
        var assets=empty with {Items=[source]};var store=new RuneNativeStore(assets);var inner=new RuneNativeInner();
        var executor=new LocalRuneGiftExecutor(store,new RuneNativeCatalog(box),inner);var use=new LocalLotteryOpenCommand(400,65);
        var context=RuneNativeContext(account,assets);
        var doubleMode=await executor.ExecuteAsync(use with {DoubleReward=true},context,default);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)doubleMode.Outcome!).Result);Check.Equal(0,inner.Calls.Count);
        _=await executor.ExecuteAsync(use,context,default);
        var normalized=new LocalCashPackageOpenCommand(400,65){RequestOpcode=160,RandomRequest=true};
        Check.Equal(normalized,inner.Calls.Single());
        var prior=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,account,empty){OpenedBoxTemplate=box.Template.TemplateId};
        string scene=$"town:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected.Id}:{account.Selected.Town}:{account.Selected.Area}:";
        var replay=new LocalCommerceReplay(System.Text.Json.JsonSerializer.Serialize(normalized,normalized.GetType()),empty.Revision,empty.AccountRevision,prior){Scene=scene};
        var replayStore=new RuneNativeStore(empty);var replayInner=new RuneNativeInner();
        var replayExecutor=new LocalRuneGiftExecutor(replayStore,new RuneNativeCatalog(box),replayInner);
        _=await replayExecutor.ExecuteAsync(use,RuneNativeContext(account,empty,replay),default);
        Check.Equal(normalized,replayInner.Calls.Single());Check.Equal(1,replayStore.Reads);
        var replayDouble=await replayExecutor.ExecuteAsync(use with {DoubleReward=true},RuneNativeContext(account,empty,replay),default);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)replayDouble.Outcome!).Result);Check.Equal(1,replayInner.Calls.Count);
        foreach(var stale in new[]{replay with {Revision=checked(empty.Revision+1)},replay with {AccountRevision=checked(empty.AccountRevision+1)},replay with {Scene=scene+":old"}})
        {
            var staleInner=new RuneNativeInner();var staleExecutor=new LocalRuneGiftExecutor(new RuneNativeStore(empty),new RuneNativeCatalog(box),staleInner);
            _=await staleExecutor.ExecuteAsync(use,RuneNativeContext(account,empty,stale),default);
            Check.Equal(use,staleInner.Calls.Single());
        }
        var ordinaryInner=new RuneNativeInner();var ordinaryExecutor=new LocalRuneGiftExecutor(new RuneNativeStore(assets),new RuneNativeCatalog(),ordinaryInner);
        _=await ordinaryExecutor.ExecuteAsync(use,context,default);Check.Equal(use,ordinaryInner.Calls.Single());
        _=await ordinaryExecutor.ExecuteAsync(use with {DoubleReward=true},context,default);
        Check.Equal(use with {DoubleReward=true},ordinaryInner.Calls.Last());
        // 110CN SpecialLobby (e.g. ch84 Dimension Cloister): account.Phase is Selected while CaptureTown succeeds.
        // Both rune boxes (normalized) and ordinary C27 lotteries (pass-through) must be admitted instead of rejected.
        var cloisterAccount=account with {Phase=LocalEntryPhase.Selected};
        var cloisterChannel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(160,1,562,234,0))
            {SpecialChannelId=84,PendingPlacement=false,RelaxedClient110Admission=true};
        var cloisterContext=RuneNativeContext(cloisterAccount,assets,channel:cloisterChannel);
        Check.True(LocalChannelTownScene.CaptureTown(cloisterContext,cloisterAccount) is not null);
        var cloisterRuneInner=new RuneNativeInner();
        var cloisterRuneExecutor=new LocalRuneGiftExecutor(new RuneNativeStore(assets),new RuneNativeCatalog(box),cloisterRuneInner);
        _=await cloisterRuneExecutor.ExecuteAsync(use,cloisterContext,default);
        Check.Equal(normalized,cloisterRuneInner.Calls.Single());
        var cloisterLotteryInner=new RuneNativeInner();
        var cloisterLotteryExecutor=new LocalRuneGiftExecutor(new RuneNativeStore(assets),new RuneNativeCatalog(),cloisterLotteryInner);
        _=await cloisterLotteryExecutor.ExecuteAsync(use,cloisterContext,default);
        Check.Equal(use,cloisterLotteryInner.Calls.Single());
        var selecting=account with {Selected=null,Phase=LocalEntryPhase.CharacterList};
        var selectingStore=new RuneNativeStore(empty);var selectingInner=new RuneNativeInner();
        var selectingExecutor=new LocalRuneGiftExecutor(selectingStore,new RuneNativeCatalog(box),selectingInner);
        var noCharacter=await selectingExecutor.ExecuteAsync(use,RuneNativeContext(selecting,empty,replay),default);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)noCharacter.Outcome!).Result);
        Check.Equal(0,selectingStore.Reads);Check.Equal(0,selectingInner.Calls.Count);
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await executor.ExecuteAsync(use,context,canceled.Token));
    }
    private static async Task RuneNativeReplayScene()
    {
        var account=RuneNativeAccount(Guid.NewGuid());
        var character=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3149,1).Add(8935,1)}}};
        account=account with {Selected=character,Characters=[character]};
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var box=RuneNativeDefinition();var use=new LocalLotteryOpenCommand(402,65);
        var normalized=new LocalCashPackageOpenCommand(402,65){RequestOpcode=160,RandomRequest=true};
        var prior=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,account,empty){OpenedBoxTemplate=box.Template.TemplateId};
        var replay=new LocalCommerceReplay(System.Text.Json.JsonSerializer.Serialize(normalized,normalized.GetType()),empty.Revision,empty.AccountRevision,prior)
            {Scene=$"town:{account.OwnerGuid:N}:{account.Epoch}:{character.Id}:59:1:channel50:59:1:selection7"};
        var channel=new LocalChannelState(LocalChannelKind.Prey,true,new(59,1,500,330,5)){SelectionGeneration=7};
        Check.True(LocalChannelTownScene.CaptureTown(RuneNativeContext(account,empty,channel:channel),account) is not null);
        foreach(var (scene,receipt,expected) in new (LocalChannelState,LocalCommerceReplay,SessionCommand)[]
        {
            (channel,replay,normalized),
            (channel with {SelectionGeneration=8},replay,use),
            (channel with {Position=channel.Position! with {Area=2}},replay,use),
            (channel with {Ready=false},replay,use),
            (channel with {PendingPlacement=true},replay,use),
            (channel with {Ready=false},replay with
                {Scene=$"town:{account.OwnerGuid:N}:{account.Epoch}:{character.Id}:{character.Town}:{character.Area}:"},use)
        })
        {
            var inner=new RuneNativeInner();var executor=new LocalRuneGiftExecutor(new RuneNativeStore(empty),new RuneNativeCatalog(box),inner);
            _=await executor.ExecuteAsync(use,RuneNativeContext(account,empty,receipt,scene),default);
            Check.Equal(expected,inner.Calls.Single());
        }
    }
    private static async Task RuneNativeTransaction()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var box=RuneNativeDefinition();
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(box.Template,1,RuneNow)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalAssetsRules.Validate(f.Assets,f.Account);
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==box.Template.TemplateId);
        Check.True(source.InstanceId!=Guid.Empty);Check.Equal(1u,source.Count);Check.Equal((byte)0,source.Location);
        Check.True(LocalItemRules.SameBoxSourceTemplate(source.Template,box.Template));Check.Equal(119,source.Raw119.Length);
        ushort slot=source.Slot;
        var catalog=new RuneNativeCatalog(box);var items=new RuneNativeItems(box.Template);
        ICommandExecutor executor=new LocalRuneGiftExecutor(f.AssetsStore,catalog,new LocalCommerceExecutor(f.AssetsStore,catalog,items,
            new LocalLotteryExecutor(f.AssetsStore,catalog,new FoundationExecutor()),clock:()=>RuneNow));
        var use=new LocalLotteryOpenCommand(401,slot);
        var effect=await executor.ExecuteAsync(use,RuneNativeContext(f.Account,f.Assets),default);using var prepared=effect.Prepared;
        Check.True(prepared is not null);var opened=(LocalCommerceOutcome)(prepared!.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);f.Account=opened.Account;f.Assets=opened.Assets!;
        Check.True(LocalItemRules.All(f.Assets).All(i=>i.Template.TemplateId!=box.Template.TemplateId));
        var saved=f.Account.Selected!.Gameplay.SpecialAssets;Check.Equal(1,saved.Items.Count(i=>i.Template.Kind==LocalSpecialItemKind.RuneTotem));
        string committed=await f.ReadFactsAsync();
        var repeated=await executor.ExecuteAsync(use,RuneNativeContext(f.Account,f.Assets,opened.Replay),default);
        Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)repeated.Outcome!).Result);Check.True(repeated.Prepared is null);
        Check.Equal(committed,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        var current=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(saved,current.Selected!.Gameplay.SpecialAssets));
        await f.Reconnect(Guid.NewGuid());Check.True(LocalSpecialAssetsRules.SameState(saved,f.Account.Selected!.Gameplay.SpecialAssets));
        var reconnect=await executor.ExecuteAsync(use,RuneNativeContext(f.Account,f.Assets),default);
        Check.Equal(LocalLotteryStatus.Rejected,((LocalLotteryOutcome)reconnect.Outcome!).Result);Check.True(reconnect.Prepared is null);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        Check.True(LocalSpecialAssetsRules.SameState(saved,f.Account.Selected!.Gameplay.SpecialAssets));
    }
}
