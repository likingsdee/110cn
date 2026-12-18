using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class WeiyangDisjointTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang jade disjoint freezes complete mixed sources and exact PVF materials without wallet changes",Plan);
        yield return ("Weiyang jade disjoint rejects worn locked stale NPC forged wire and unsupported reward proofs",Reject);
        yield return ("Weiyang jade disjoint commits shared prepared proof and replays without duplicated material grants",Executor);
        yield return ("Weiyang jade disjoint uses the confirmed channel NPC and preserves the saved town",Channel);
    }
    private sealed class Catalog:ILocalWeiyangOddCatalog,ILocalWeiyangAssetCatalog,ILocalItemTemplates,ILocalCommerceCatalog
    {
        public bool DenyNpc,MissingMaterial;public (ushort Town,ushort Area) Placement=(125,0);private readonly LocalWeiyangOddSource _source=new("synthetic",new('A',64));
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            100 or 101=>new(id,LocalItemKind.WeiyangOdd,id==100?(ushort)0:(ushort)100,id==100?(ushort)99:(ushort)199,ushort.MaxValue,1,0,1,ushort.MaxValue,_source.Hash)
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(id==100?0:1,id==100?(byte)2:(byte)3,"[sealing]",MountingMask:id==100?(byte)1:(byte)4)},
            11 or 12 when !MissingMaterial=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,_source.Hash),_=>null
        };
        public LocalWeiyangOddTemplate? GetTemplate(uint id)=>id is 100 or 101?new(id,id==100?(byte)0:(byte)1,id==100?(byte)2:(byte)3,"[sealing]",id==100?["[real]"]:["[virtual_blue]"],_source):null;
        public LocalWeiyangOddOptionDefinition? GetOption(string key,string slot)=>(key,slot) switch
        {("skill attack bonus amplify","[real]")=>new(key,slot,[-30,30,0,0,1,300001117,0],_source),
            ("hp max","[virtual_blue]")=>new(key,slot,[1,200,1,100,1500,300001130,0],_source),_=>null};
        public LocalWeiyangOddOptionResources GetOptionResources()=>new(10,1500,ImmutableDictionary<(string,string),LocalWeiyangOddOptionDefinition>.Empty,_source);
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>null;public LocalWeiyangOddCompoundResources GetCompoundResources()=>throw new NotSupportedException();
        public LocalWeiyangOddSealResources GetSealResources()=>throw new NotSupportedException();
        public LocalWeiyangOddDisjointResources GetDisjointResources()=>new([new("odd real","rare",new(11,3)),new("odd virtual","unique",new(12,6))],_source);
        public void RequireNpc(LocalCharacter c,uint npc){if(DenyNpc||npc!=7||(c.Town,c.Area)!=Placement)throw new InvalidDataException("NPC has no current disjoint placement");}
        public void RequireDisassembly(LocalCharacter c,uint npc)=>RequireNpc(c,npc);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new NotSupportedException();public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>throw new NotSupportedException();public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException("Ordinary disassembly must not resolve jade");
    }
    private sealed class Fixture
    {
        public readonly Catalog Catalog=new();public LocalAccountSnapshot Account;public LocalAssetsSnapshot Assets;public readonly LocalWeiyangOddPlanner Planner;
        public Fixture()
        {
            var owner=Guid.NewGuid();var gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}};
            var c=new LocalCharacter(1,0,"未央",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('A',64)){Gameplay=gameplay};
            Account=new("local",owner,1,LocalEntryPhase.TownReady,[c],c);Planner=new(Catalog);
            Assets=new(owner,1,1,0,[]){Items=[Odd(100,0),Odd(101,100)],Gold=123456};
        }
        public LocalItemAsset Odd(uint id,ushort slot)=>new(Guid.NewGuid(),Catalog.Get(id)!,1,47,slot,new(1,0,Binding:1){WeiyangOdd=id==100?new(null,new(6,1,0)):new(new(19,100,2))},ImmutableArray.Create(new byte[119]).SetItem(13,1),[]);
        public LocalDisassembleCommand Command(params ushort[] slots)
        {
            if(slots.Length==0)slots=[0,100];byte[] body=new byte[8+2*slots.Length];body[0]=47;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),ushort.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),7);body[7]=(byte)slots.Length;for(int i=0;i<slots.Length;i++)BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8+2*i),slots[i]);
            return new(1,47,ushort.MaxValue,7,slots.ToImmutableArray()){Body=body.ToImmutableArray()};
        }
        public LocalWeiyangDisjointPlan Plan()=>LocalWeiyangDisjointRules.Plan(Account,Assets,Command(),Planner,Catalog,Catalog,Catalog);
    }
    private static Task Plan()
    {
        var f=new Fixture();var plan=f.Plan();Check.Equal(2,plan.Sources.Length);Check.Equal(2,plan.Recipes.Length);Check.Equal(2,plan.Debits.Length);
        Check.True(plan.Assets.Items.All(r=>r.Location==0));Check.Equal(3u,plan.Assets.Items.Single(r=>r.Template.TemplateId==11).Count);Check.Equal(6u,plan.Assets.Items.Single(r=>r.Template.TemplateId==12).Count);
        Check.Equal(f.Assets.Gold,plan.Assets.Gold);Check.Equal(new LocalWalletChange(),plan.Wallet);Check.Equal(0L,plan.Receipt.Revision);Check.True(plan.Receipt.Grants.IsEmpty);
        LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,plan,f.Planner,f.Catalog,f.Catalog,f.Catalog);
        LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,JsonSerializer.Deserialize<LocalWeiyangDisjointPlan>(JsonSerializer.Serialize(plan))!,f.Planner,f.Catalog,f.Catalog,f.Catalog);
        LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,plan.Character,LocalWeiyangAssetRules.Restore(f.Assets,plan.Assets));
        var batch=f.Assets with {Items=Enumerable.Range(0,56).Select(i=>f.Odd(100,(ushort)i)).ToImmutableArray()};
        var many=LocalWeiyangDisjointRules.Plan(f.Account,batch,f.Command(Enumerable.Range(0,56).Select(i=>(ushort)i).ToArray()),f.Planner,f.Catalog,f.Catalog,f.Catalog);
        Check.Equal(168u,many.Assets.Items.Single().Count);Check.True(many.Receipt.Input.Length<=65536);Check.True(many.Receipt.Result.Length<=65536);
        using var encoded=JsonDocument.Parse(many.Receipt.Input);Check.Equal("BrotliJson/v1",encoded.RootElement.GetProperty("ProofEncoding").GetString());
        using var payload=new MemoryStream(Convert.FromBase64String(encoded.RootElement.GetProperty("FrozenProof").GetString()!));
        using var decoder=new BrotliStream(payload,CompressionMode.Decompress);using var frozen=JsonDocument.Parse(decoder);
        var restored=frozen.RootElement.GetProperty("Sources").Deserialize<ImmutableArray<LocalItemAsset>>();Check.Equal(56,restored.Length);
        for(int i=0;i<56;i++)Check.True(LocalItemRules.Same(batch.Items[i],restored[i]));return Task.CompletedTask;
    }
    private static Task Reject()
    {
        var f=new Fixture();var p=f.Plan();
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Plan(f.Account,f.Assets,f.Command() with {Body=f.Command().Body.SetItem(3,8)},f.Planner,f.Catalog,f.Catalog,f.Catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Plan(f.Account,f.Assets,f.Command(0,0),f.Planner,f.Catalog,f.Catalog,f.Catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Plan(f.Account,f.Assets,f.Command() with {Tool=5},f.Planner,f.Catalog,f.Catalog,f.Catalog));
        var worn=f.Assets with {Items=f.Assets.Items.SetItem(0,f.Assets.Items[0] with {Slot=200})};Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Plan(f.Account,worn,f.Command(200),f.Planner,f.Catalog,f.Catalog,f.Catalog));
        var locked=f.Assets with {Items=f.Assets.Items.SetItem(0,f.Assets.Items[0] with {Attributes=f.Assets.Items[0].Attributes with {Locked=true}})};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,locked,p,f.Planner,f.Catalog,f.Catalog,f.Catalog));
        f.Catalog.DenyNpc=true;Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,p,f.Planner,f.Catalog,f.Catalog,f.Catalog));f.Catalog.DenyNpc=false;
        f.Catalog.MissingMaterial=true;Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,p,f.Planner,f.Catalog,f.Catalog,f.Catalog));f.Catalog.MissingMaterial=false;
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,p with {Sources=p.Sources.SetItem(0,p.Sources[0] with {Detail=[1]})},f.Planner,f.Catalog,f.Catalog,f.Catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,p with {Assets=p.Assets with {Gold=1}},f.Planner,f.Catalog,f.Catalog,f.Catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,p with {Recipes=p.Recipes.SetItem(0,p.Recipes[0] with {Rewards=[new(11,99)]})},f.Planner,f.Catalog,f.Catalog,f.Catalog));
        using var receipt=JsonDocument.Parse(p.Receipt.Input);string proof=receipt.RootElement.GetProperty("FrozenProof").GetString()!;
        foreach(string input in new[]{JsonSerializer.Serialize(new{Command=p.Command,ProofEncoding="BrotliJson/v1",DecodedLength=1,FrozenProof=proof}),
            JsonSerializer.Serialize(new{Command=p.Command,ProofEncoding="BrotliJson/v1",DecodedLength=1024*1024+1,FrozenProof=proof}),
            JsonSerializer.Serialize(new{Command=p.Command,ProofEncoding="BrotliJson/v1",DecodedLength=1,FrozenProof="bad base64"}),
            JsonSerializer.Serialize(new{Command=p.Command,ProofEncoding="BrotliJson/v1",FrozenProof=proof})})
            Check.Throws<InvalidDataException>(()=>LocalWeiyangDisjointRules.Validate(f.Account,f.Assets,p with {Receipt=p.Receipt with {Input=input}},f.Planner,f.Catalog,f.Catalog,f.Catalog));
        return Task.CompletedTask;
    }
    private sealed class Store(Fixture f):ILocalAssetsStore
    {
        public LocalAccountSnapshot Account=f.Account;public LocalAssetsSnapshot Assets=f.Assets;public int Prepares;public bool Rollback,Uncertain,Forge;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot a,CancellationToken t){t.ThrowIfCancellationRequested();return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new InvalidDataException("Generic write forbidden");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangDisjointAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalWeiyangDisjointPlan p,LocalWeiyangOddPlanner planner,
            ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials,ILocalCommerceCatalog commerce,CancellationToken t)
        {LocalWeiyangDisjointRules.Validate(a,b,p,planner,assets,materials,commerce);Prepares++;return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,a,b,p));}
        private sealed class Write:IPreparedLocalAssetsWrite
        {
            private readonly Store _s;public LocalAccountSnapshot ProposedAccount{get;}public LocalAssetsSnapshot ProposedAssets{get;}
            public Write(Store s,LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalWeiyangDisjointPlan p)
            {_s=s;var n=p.Assets with {Revision=b.Revision+1,Items=p.Assets.Items.Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=Guid.NewGuid()}:r).ToImmutableArray()};
                var receipt=p.Receipt with {Revision=n.Revision,Grants=LocalAssetMutations.Granted(b,n)};ProposedAssets=n with {Receipts=n.Receipts.SetItem(receipt.Key,receipt)};
                if(s.Forge)ProposedAssets=ProposedAssets with {Gold=1};ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(a,b,p.Character,ProposedAssets);}
            public void Commit(){if(_s.Uncertain)throw new IOException("Unknown COMMIT");if(_s.Rollback)throw new LocalEntryPersistenceException("Synthetic",new IOException("rolled back"));_s.Account=ProposedAccount;_s.Assets=ProposedAssets;}
            public void Dispose(){}
        }
    }
    private static async Task Channel()
    {
        var f=new Fixture();f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
        var store=new Store(f);
        var executor=new LocalWeiyangDisjointExecutor(store,f.Planner,f.Catalog,f.Catalog,f.Catalog,new FoundationExecutor());
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,1,500,330,0)){SpecialChannelId=69};
        Task<CommandEffect> Run(LocalChannelState state)=>executor.ExecuteAsync(f.Command(),
            new(store.Account.OwnerGuid,new(true,0,null,new IModuleState[]{store.Account,store.Assets,state}.ToImmutableDictionary(s=>s.GetType()))),default).AsTask();
        // The saved town contains this NPC but the current lobby does not.
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)(await Run(channel)).Outcome!).Result);
        f.Catalog.Placement=(126,1);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)(await Run(channel with {PendingPlacement=true})).Outcome!).Result);
        var result=await Run(channel);
        Check.True(result.Prepared is not null,(result.Outcome as LocalCommerceOutcome)?.Reason??"Missing lobby disjoint");
        using(var write=result.Prepared!){Check.True(write.Commit() is null);}
        Check.Equal(1,store.Prepares);Check.True(store.Assets.Items.All(r=>r.Location==0));
        Check.Equal(LocalEntryPhase.Selected,store.Account.Phase);Check.Equal((ushort)125,store.Account.Selected!.Town);
    }
    private static async Task Executor()
    {
        var f=new Fixture();var store=new Store(f);var executor=new LocalWeiyangDisjointExecutor(store,f.Planner,f.Catalog,f.Catalog,f.Catalog,new FoundationExecutor());
        CommandContext Context(params IModuleState[] s)=>new(store.Account.OwnerGuid,new(true,0,null,new IModuleState[]{store.Account,store.Assets}.Concat(s).ToImmutableDictionary(r=>r.GetType())));
        var effect=await executor.ExecuteAsync(f.Command(),Context(),default);Check.True(effect.Prepared is not null,(effect.Outcome as LocalCommerceOutcome)?.Reason??"No jade disjoint preparation");Check.Equal(2,store.Assets.Items.Length);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)(await executor.ExecuteAsync(f.Command() with {Slots=default},Context(),default)).Outcome!).Result);
        Check.True(effect.Prepared!.Commit() is null);var result=(LocalCommerceOutcome)effect.Prepared.Success.Outcome!;effect.Prepared.Dispose();Check.Equal(LocalCommerceStatus.Disassembled,result.Result);Check.True(result.Apply);Check.Equal(2,result.Grants.Length);
        var replay=await executor.ExecuteAsync(f.Command(),Context(result.Replay!),default);Check.True(replay.Prepared is null);Check.Equal(1,store.Prepares);Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replay.Outcome!).Result);
        var failed=new Store(f){Rollback=true};var bad=new LocalWeiyangDisjointExecutor(failed,f.Planner,f.Catalog,f.Catalog,f.Catalog,new FoundationExecutor());
        var ctx=new CommandContext(f.Account.OwnerGuid,new(true,0,null,new IModuleState[]{f.Account,f.Assets}.ToImmutableDictionary(r=>r.GetType())));
        var pending=await bad.ExecuteAsync(f.Command(),ctx,default);Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)pending.Prepared!.Commit()!.Outcome!).Result);pending.Prepared.Dispose();Check.True(failed.Assets.Items.All(r=>r.Location==47));
        failed.Rollback=false;failed.Forge=true;Check.True((await bad.ExecuteAsync(f.Command(),ctx,default)).Prepared is null);failed.Forge=false;failed.Uncertain=true;
        var unknown=await bad.ExecuteAsync(f.Command(),ctx,default);Check.Throws<IOException>(()=>unknown.Prepared!.Commit());unknown.Prepared!.Dispose();
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Check.ThrowsAsync<OperationCanceledException>(()=>bad.ExecuteAsync(f.Command(),ctx,cancelled.Token).AsTask());
    }
}
