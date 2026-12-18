using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WeiyangCompassBoxTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang channel compass box retains its exact frozen scene without moving the saved town",ChannelTownUse);
        yield return ("Weiyang first compass box freezes weighted selection complete generation and pending receipt",Plan);
        yield return ("Weiyang first compass box rejects forged source request recipe capacity and unrelated mutations",Reject);
        yield return ("Weiyang first compass box executor preserves committed proof rollback and exact replay",Executor);
        yield return ("Weiyang graded range and multiple compass boxes freeze every result and source debit",Grades);
        yield return ("Weiyang multiple compass box commits distinct identities and replays without a second draw",MultipleExecutor);
        yield return ("Weiyang universal compass box supports 110CN Archer (Job 16)",ArcherJob16CanOpenUniversalCompassBox);
        yield return ("Weiyang compass box allows traded account-bound source and rejects forged trade state",TradedCompassBoxCanOpenAndRejectsForgedTradeState);
    }
    private sealed class Catalog:ILocalWeiyangCompassBoxCatalog,ILocalWeiyangDungeonCatalog,ILocalWeiyangAssetCatalog
    {
        public uint BoxId=490015913;public int DrawCount=1,PoolCount=1;public byte FirstFloor=1,LastFloor=1;public bool AfterFirstTrade,BoxAccountAfterFirstTrade;
        public string Hash=>new('A',64);
        private static LocalWeiyangDungeonSource Source=>new("synthetic.etc",new('A',64));
        public LocalItemTemplate Box=>new(BoxId,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
        {
            PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None,
            AccountAfterFirstTrade=BoxAccountAfterFirstTrade,
            TradePolicy=BoxAccountAfterFirstTrade?new(1,true,Hash):null
        };
        public LocalWeiyangCompassBoxDefinition? GetBox(uint id)=>id==Box.TemplateId?new("synthetic.stk",Hash,new(Box,-1,[]){RandomUse=true,
            RandomPools=Enumerable.Range(0,PoolCount).Select(_=>new LocalGiftBoxRandomPool(DrawCount,
                [new(1,new(101,1,Get(101)){AttachType=AfterFirstTrade?(byte)8:(byte)5}),new(3,new(102,1,Get(102)){AttachType=AfterFirstTrade?(byte)8:(byte)5})])).ToImmutableArray()}):null;
        public LocalItemTemplate? Get(uint id)=>id is 101 or 102?new(id,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,AfterFirstTrade?"":"[account]",id==101?FirstFloor:LastFloor,201,AfterFirstTrade)}:null;
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[new(101,201,FirstFloor,0,1,[],Source),new(102,201,LastFloor,0,1,[],Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>Compasses.GroupBy(c=>c.Floor).Select(g=>new LocalWeiyangFloorResource(g.Key,1,0,0,[],g.ToImmutableArray(),[new(1,[new(5,1)])],Source,Source)).ToImmutableArray();
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[new(201,"[miang devil palace]",100,100,1,1,4,1,null,1,true,[],
            ImmutableDictionary<string,int>.Empty.Add("common",21),ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],Source,Hash)];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[new(5,"None",[],Source)];
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>Floors.FirstOrDefault(f=>f.Number==floor);
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint id)=>Compasses.FirstOrDefault(c=>c.ItemId==id);
        public LocalWeiyangDungeonResource? GetDungeonResource(uint id)=>id==201?Dungeons[0]:null;
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>id==5?Buffs[0]:null;
    }
    private sealed class Fixture
    {
        public readonly Catalog Catalog=new();public LocalAccountSnapshot Account;public LocalAssetsSnapshot Assets;
        public readonly DateTimeOffset At=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        public Fixture(uint box=490015913,byte firstFloor=1,byte lastFloor=1,int draws=1)
        {
            Catalog.BoxId=box;Catalog.FirstFloor=firstFloor;Catalog.LastFloor=lastFloor;Catalog.DrawCount=draws;
            var owner=Guid.NewGuid();var gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}};
            var character=new LocalCharacter(1,0,"未央",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('A',64)){Gameplay=gameplay};
            Account=new("local",owner,1,LocalEntryPhase.TownReady,[character],character);
            Assets=new(owner,1,1,0,[]){Items=[new(Guid.NewGuid(),Catalog.Box,2,0,65,new(0,0),ImmutableArray.Create(new byte[119]),[])],Gold=400000};
        }
        public LocalCashPackageOpenCommand Command()
        {
            byte[] body=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(body,65);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),1);
            return new(1,65){RequestOpcode=160,RandomRequest=true,Body=ImmutableArray.Create(body)};
        }
        public LocalWeiyangCompassBoxRecipe Recipe()=>LocalWeiyangCompassBoxRules.Generate(Account,Assets,Command(),Catalog,Catalog,At,_=>0);
        public LocalWeiyangCompassBoxPlan Plan()=>LocalWeiyangCompassBoxRules.Plan(Account,Assets,Command(),Recipe(),Catalog,Catalog,Catalog,At);
    }
    private static Task ChannelTownUse()
    {
        var f=new Fixture();f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
        foreach(ushort area in new ushort[]{0,1,2})
        {
            var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,area,500,330,5)){SpecialChannelId=69};
            var context=new CommandContext(f.Account.OwnerGuid,new(true,0,null,new IModuleState[]{f.Account,f.Assets,channel}.ToImmutableDictionary(state=>state.GetType())));
            var scene=LocalChannelTownScene.CaptureTown(context,f.Account)!;
            var recipe=LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,f.Command(),f.Catalog,f.Catalog,f.At,_=>0,scene);
            var plan=LocalWeiyangCompassBoxRules.Plan(f.Account,f.Assets,f.Command(),recipe,f.Catalog,f.Catalog,f.Catalog,f.At,scene);
            LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan,f.Catalog,f.Catalog,f.Catalog);
            Check.Equal(scene,plan.TownScene);Check.Equal(LocalTownRules.Point(f.Account.Selected!),LocalTownRules.Point(plan.Character));
            Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,
                plan with {TownScene=scene with {Epoch=scene.Epoch+1}},f.Catalog,f.Catalog,f.Catalog));
        }
        return Task.CompletedTask;
    }

    private static Task Plan()
    {
        var f=new Fixture();var plan=f.Plan();Check.Equal(101u,plan.Recipe.Compass.TemplateId);Check.Equal(1,plan.Recipe.Samples.Length);
        Check.Equal(2,plan.Recipe.Compass.Samples.Length);Check.Equal(1,plan.Debits.Length);Check.Equal(1u,plan.Debits[0].Count);
        var output=plan.Assets.Items.Single(r=>r.Location==48);Check.Equal(Guid.Empty,output.InstanceId);Check.Equal((ushort)0,plan.ResultSlot);
        Check.Equal((byte)5,output.Attributes.WeiyangCompass!.First);Check.Equal((byte)21,output.Attributes.WeiyangCompass.NormalMonsterCount);
        Check.Equal(400000L,plan.Assets.Gold);Check.Equal(1u,plan.Assets.Items.Single(r=>r.Location==0).Count);
        Check.Equal(0L,plan.Receipt.Revision);Check.True(plan.Receipt.Grants.IsEmpty);Check.True(output.Raw119.All(b=>b==0));
        LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan,f.Catalog,f.Catalog,f.Catalog);
        LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,JsonSerializer.Deserialize<LocalWeiyangCompassBoxPlan>(JsonSerializer.Serialize(plan))!,f.Catalog,f.Catalog,f.Catalog);
        LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,plan.Character,LocalWeiyangAssetRules.Restore(f.Assets,plan.Assets));
        var alternate=LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,f.Command(),f.Catalog,f.Catalog,f.At,n=>n-1);
        Check.Equal(102u,alternate.Compass.TemplateId);return Task.CompletedTask;
    }
    private static Task Reject()
    {
        var f=new Fixture();var plan=f.Plan();
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,f.Command() with {RequestOpcode=510},f.Catalog,f.Catalog,f.At,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,f.Command() with {Body=f.Command().Body.SetItem(2,2)},f.Catalog,f.Catalog,f.At,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Generate(f.Account,f.Assets,f.Command() with {Selections=[new(101,0)]},f.Catalog,f.Catalog,f.At,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=1}},f.Catalog,f.Catalog,f.Catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan with {Source=plan.Source with {Raw119=plan.Source.Raw119.SetItem(14,1)}},f.Catalog,f.Catalog,f.Catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan with {Recipe=plan.Recipe with {Compass=plan.Recipe.Compass with {State=new(First:99)}}},f.Catalog,f.Catalog,f.Catalog));
        var locked=f.Assets with {Items=[f.Assets.Items[0] with {Attributes=f.Assets.Items[0].Attributes with {Locked=true}}]};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Generate(f.Account,locked,f.Command(),f.Catalog,f.Catalog,f.At,_=>0));
        var full=f.Assets with {Items=f.Assets.Items.AddRange(Enumerable.Range(0,100).Select(i=>new LocalItemAsset(Guid.NewGuid(),f.Catalog.Get(101)!,1,48,(ushort)i,
            new(0,0){WeiyangCompass=new(First:5,NormalMonsterCount:21)},ImmutableArray.Create(new byte[119]),[])))};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Plan(f.Account,full,f.Command(),plan.Recipe,f.Catalog,f.Catalog,f.Catalog,f.At));
        return Task.CompletedTask;
    }
    private sealed class Store(Fixture f):ILocalAssetsStore
    {
        public LocalAccountSnapshot Account=f.Account;public LocalAssetsSnapshot Assets=f.Assets;public int Prepares;public bool Rollback,Uncertain,Forge;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot a,CancellationToken token){token.ThrowIfCancellationRequested();return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new InvalidDataException("Generic write forbidden");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangCompassBoxAsync(LocalAccountSnapshot a,LocalAssetsSnapshot before,LocalWeiyangCompassBoxPlan plan,
            ILocalWeiyangCompassBoxCatalog boxes,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangAssetCatalog templates,CancellationToken token)
        {LocalWeiyangCompassBoxRules.Validate(a,before,plan,boxes,dungeons,templates);Prepares++;return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,a,before,plan));}
        private sealed class Write:IPreparedLocalAssetsWrite
        {
            private readonly Store _store;public LocalAccountSnapshot ProposedAccount{get;}public LocalAssetsSnapshot ProposedAssets{get;}
            public Write(Store store,LocalAccountSnapshot a,LocalAssetsSnapshot before,LocalWeiyangCompassBoxPlan plan)
            {
                _store=store;var materialized=plan.Assets with {Revision=before.Revision+1,AccountRevision=before.AccountRevision+1,
                    Items=plan.Assets.Items.Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=Guid.NewGuid()}:r).ToImmutableArray()};
                var receipt=plan.Receipt with {Revision=materialized.Revision,Grants=LocalAssetMutations.Granted(before,materialized)};
                ProposedAssets=materialized with {Receipts=materialized.Receipts.SetItem(receipt.Key,receipt)};
                if(store.Forge)ProposedAssets=ProposedAssets with {Gold=ProposedAssets.Gold+1};ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(a,before,plan.Character,ProposedAssets);
            }
            public void Commit(){if(_store.Uncertain)throw new IOException("Unknown COMMIT");if(_store.Rollback)throw new LocalEntryPersistenceException("Synthetic",new IOException("rolled back"));_store.Account=ProposedAccount;_store.Assets=ProposedAssets;}
            public void Dispose(){}
        }
    }
    private static async Task Executor()
    {
        var f=new Fixture();var store=new Store(f);int draws=0;var executor=new LocalWeiyangCompassBoxExecutor(store,f.Catalog,f.Catalog,f.Catalog,new FoundationExecutor(),()=>f.At,n=>{draws++;return 0;});
        CommandContext Context(params IModuleState[] states)=>new(store.Account.OwnerGuid,new(true,0,null,new IModuleState[]{store.Account,store.Assets}.Concat(states).ToImmutableDictionary(s=>s.GetType())));
        var effect=await executor.ExecuteAsync(f.Command(),Context(),default);Check.True(effect.Prepared is not null,(effect.Outcome as LocalCommerceOutcome)?.Reason??"Missing prepared box write");Check.Equal(1,store.Assets.Items.Length);
        Check.True(effect.Prepared!.Commit() is null);var outcome=(LocalCommerceOutcome)effect.Prepared.Success.Outcome!;effect.Prepared.Dispose();
        Check.Equal(LocalCommerceStatus.PackageOpened,outcome.Result);Check.True(outcome.Apply);Check.Equal((byte)48,outcome.Grants.Single().Location);Check.True(outcome.Grants.Single().InstanceId!=Guid.Empty);
        Check.Equal((byte)5,outcome.GiftRewardAttachTypes[101]);Check.Equal(490015913u,outcome.OpenedBoxTemplate);int used=draws;
        var replay=await executor.ExecuteAsync(f.Command(),Context(outcome.Replay!),default);Check.True(replay.Prepared is null);Check.Equal(used,draws);Check.Equal(1,store.Prepares);
        store.Rollback=true;var next=f.Command() with {Seq=2};var failed=await executor.ExecuteAsync(next,Context(),default);Check.True(failed.Prepared is not null);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Prepared!.Commit()!.Outcome!).Result);failed.Prepared.Dispose();Check.Equal(1u,store.Assets.Items.Single(r=>r.Location==0).Count);
        store.Rollback=false;store.Forge=true;Check.True((await executor.ExecuteAsync(next,Context(),default)).Prepared is null);store.Forge=false;store.Uncertain=true;
        var unknown=await executor.ExecuteAsync(next,Context(),default);Check.Throws<IOException>(()=>unknown.Prepared!.Commit());unknown.Prepared!.Dispose();
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Check.ThrowsAsync<OperationCanceledException>(()=>executor.ExecuteAsync(next,Context(),cancelled.Token).AsTask());
    }
    private static Task ArcherJob16CanOpenUniversalCompassBox()
    {
        var f=new Fixture();
        var archer=f.Account.Selected! with {Job=16};
        f.Account=f.Account with {Characters=[archer],Selected=archer};
        var plan=f.Plan();
        Check.Equal(101u,plan.Recipe.Compass.TemplateId);
        var output=plan.Assets.Items.Single(r=>r.Location==48);
        Check.Equal((ushort)0,plan.ResultSlot);
        Check.Equal((byte)5,output.Attributes.WeiyangCompass!.First);
        LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan,f.Catalog,f.Catalog,f.Catalog);
        return Task.CompletedTask;
    }
    private static Task TradedCompassBoxCanOpenAndRejectsForgedTradeState()
    {
        var f=new Fixture(box:490711292);
        f.Catalog.BoxAccountAfterFirstTrade=true;
        var tradedBox=f.Assets.Items[0] with
        {
            Template=f.Catalog.Box,
            Attributes=f.Assets.Items[0].Attributes with {TradeState=new(1,1,true,f.Catalog.Hash)}
        };
        Check.False(LocalItemRules.OrdinaryNew(tradedBox));
        Check.True(LocalItemRules.OrdinaryUsable(tradedBox));
        f.Assets=f.Assets with {Items=[tradedBox]};
        var plan=f.Plan();
        Check.Equal(101u,plan.Recipe.Compass.TemplateId);
        Check.Equal(1u,plan.Assets.Items.Single(r=>r.Location==0).Count);
        LocalWeiyangCompassBoxRules.Validate(f.Account,f.Assets,plan,f.Catalog,f.Catalog,f.Catalog);

        var overLimit=f.Assets with {Items=[tradedBox with {Attributes=tradedBox.Attributes with {TradeState=new(2,1,true,f.Catalog.Hash)}}]};
        Check.False(LocalItemRules.OrdinaryUsable(overLimit.Items[0]));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Generate(f.Account,overLimit,f.Command(),f.Catalog,f.Catalog,f.At,_=>0));

        var forgedHash=f.Assets with {Items=[tradedBox with {Attributes=tradedBox.Attributes with {TradeState=new(1,1,true,new('B',64))}}]};
        Check.False(LocalItemRules.OrdinaryUsable(forgedHash.Items[0]));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxRules.Generate(f.Account,forgedHash,f.Command(),f.Catalog,f.Catalog,f.At,_=>0));
        return Task.CompletedTask;
    }
}
