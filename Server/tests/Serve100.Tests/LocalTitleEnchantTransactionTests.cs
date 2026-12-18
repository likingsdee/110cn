using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalTitleEnchantTransactionTests
{
    private const uint Title=400330359,RandomBead=490708488,CardBead=7001,Card=7002,Other=9001;
    private static readonly string EquipmentHash=new('A',64),BeadHash=new('B',64),TableHash=new('C',64),CardHash=new('D',64);
    private static readonly Templates Items=new();
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Title enchant relative weight boundaries and both overwrite directions preserve unrelated target facts",Outcomes);
        yield return("Title enchant rejects ineligible exact targets stale resources locked expired closed and opaque instances",Rejections);
        yield return("Title enchant unknown COMMIT before or after storage retires the owner without publishing or rerolling",UnknownCommit);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Title enchant MySQL atomic debit exact receipt rollback replay cold movement wear and reverse overwrite",Storage);
    }
    private sealed class Templates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            >=400330357 and <=400330361=>new(id,LocalItemKind.Equipment,9,64,13,1,45,1,ushort.MaxValue,EquipmentHash){WornSlotIsNative=true},
            RandomBead or CardBead=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,BeadHash),
            Other=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,EquipmentHash),
            _=>null
        };
    }
    private sealed class Catalog:ILocalEquipmentCraftCatalog
    {
        public string TableResourceHash {get;init;}=TableHash;
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>Items.Get(id) is {Kind:LocalItemKind.Equipment} row
            ?new(id,row.ResourceHash,"[title name]",13,1,0,4):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)
        {
            if(id==CardBead)return new(id,Card,[0],["[title name]"],[],[],BeadHash,CardHash);
            if(id!=RandomBead)return null;
            var definition=new LocalEquipmentEnchantDefinition(id,0,[0],["[title name]"],
                [400330357,400330358,400330359,400330360],[400330357,400330358,400330359,400330360],BeadHash,TableResourceHash);
            // Saved JSON keeps this RED compilable while the optional resource
            // definition is introduced independently of the business branch.
            var json=JsonNode.Parse(JsonSerializer.Serialize(definition))!.AsObject();
            json["RandomTitle"]=new JsonObject
            {
                ["TableId"]=10012,["TableHash"]=TableResourceHash,
                ["Options"]=new JsonArray(
                    new JsonObject{["Id"]=11,["Weight"]=100,["Effects"]=new JsonArray(new JsonObject{["Job"]="[at swordman]",["SkillId"]=1,["Level"]=1})},
                    new JsonObject{["Id"]=17,["Weight"]=0,["Effects"]=new JsonArray(new JsonObject{["Job"]="[at swordman]",["SkillId"]=1,["Level"]=1})},
                    new JsonObject{["Id"]=22,["Weight"]=50,["Effects"]=new JsonArray(new JsonObject{["Job"]="[at swordman]",["SkillId"]=1,["Level"]=2})})
            };
            return JsonSerializer.Deserialize<LocalEquipmentEnchantDefinition>(json.ToJsonString())!;
        }
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command){}
    }
    private static LocalItemAsset Row(uint id,ushort slot,uint count=1)=>new(Guid.NewGuid(),Items.Get(id)!,count,0,slot,
        new(id==Title?123456u:0,id==Title?(ushort)45:(ushort)0),new byte[119].ToImmutableArray(),[]);
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Fixture(Guid? owner=null)
    {
        var character=new LocalCharacter(1,0,"TitleTest",0,100,0,5,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,0,0,EquipmentHash)
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner??Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        return(account,new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Gold=12345,BagExpansion=0,Items=[Row(Title,9),Row(RandomBead,65,3),Row(CardBead,66,2),Row(Other,121,7)]});
    }
    private static LocalItemAsset Item(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==id);
    private static LocalEquipmentCraftCommand Command(LocalAssetsSnapshot assets,uint bead=RandomBead,ushort sequence=272)
    {
        var target=Item(assets,Title);return new(sequence,LocalEquipmentCraftMethod.Enchant,target.Location,target.Slot,0,
            SourceSlot:Item(assets,bead).Slot,Selection:0);
    }
    private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets,uint id,Func<LocalItemAsset,LocalItemAsset> replace)
        =>LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.Template.TemplateId==id?replace(row):row));
    private static void AssertPair(LocalItemAsset row,ushort option)
    {
        Check.Equal(new LocalTitleEnchantState(10012,option,TableHash),row.Attributes.TitleEnchant!);
        Check.Bytes(new byte[]{0x1C,0x27,checked((byte)option),0},row.Raw119.AsSpan(97,4).ToArray());
        Check.Equal(0u,row.Attributes.Enchantment);Check.Equal((byte)0,row.Attributes.EnchantUpgradeCount);
        Check.Bytes(new byte[5],row.Raw119.AsSpan(14,5).ToArray());
    }
    private static Task Outcomes()
    {
        var(a,b)=Fixture();var catalog=new Catalog();
        var original=Item(b,Title);original=LocalEquipmentCraftRules.WithAttributes(original,original.Attributes with
            {Reinforcement=5,Forge=3,AmplificationType=1,AmplificationValue=42,Enchantment=Card,EnchantUpgradeCount=2});
        b=Replace(b,Title,_=>original);
        foreach(var(draw,option) in new[]{(0,(ushort)11),(99,(ushort)11),(100,(ushort)22),(149,(ushort)22)})
        {
            var plan=LocalEquipmentCraftRules.Plan(a,b,Command(b),catalog,Items,draw);var changed=Item(plan.Assets,Title);
            AssertPair(changed,option);Check.Equal(2u,Item(plan.Assets,RandomBead).Count);Check.Equal(b.Gold,plan.Assets.Gold);
            var expected=original.Raw119.ToArray();expected.AsSpan(14,5).Clear();
            new byte[]{0x1C,0x27,checked((byte)option),0}.CopyTo(expected,97);
            Check.True(LocalItemRules.Same(original with {Attributes=original.Attributes with
                {Enchantment=0,EnchantUpgradeCount=0,TitleEnchant=new(10012,option,TableHash)},Raw119=expected.ToImmutableArray()},changed));
            LocalEquipmentCraftRules.ValidateTransition(a,b,a.Selected!,plan.Assets,catalog,Items);
        }
        var prior=LocalEquipmentCraftRules.WithAttributes(original,original.Attributes with {Enchantment=0,EnchantUpgradeCount=0});
        prior=LocalTitleEnchantCore.WithState(prior,new(10012,11,TableHash));
        var first=Replace(Replace(b,Title,_=>prior),RandomBead,row=>row with {Count=2});
        var again=LocalEquipmentCraftRules.Plan(a,first,Command(first,sequence:273),catalog,Items,100).Assets;
        AssertPair(Item(again,Title),22);Check.Equal(1u,Item(again,RandomBead).Count);
        var ordinary=LocalEquipmentCraftRules.Plan(a,first,Command(first,CardBead,274),catalog,Items,0).Assets;
        var restored=Item(ordinary,Title);Check.True(restored.Attributes.TitleEnchant is null);
        Check.Bytes(new byte[4],restored.Raw119.AsSpan(97,4).ToArray());Check.Equal(Card,restored.Attributes.Enchantment);
        Check.Equal(Card,BinaryPrimitives.ReadUInt32LittleEndian(restored.Raw119.AsSpan(14,4)));
        Check.Equal(1u,Item(ordinary,CardBead).Count);Check.Equal(2u,Item(ordinary,RandomBead).Count);
        Check.True(LocalItemRules.Same(Item(b,Other),Item(ordinary,Other)));return Task.CompletedTask;
    }
    private static Task Rejections()
    {
        var(a,b)=Fixture();var catalog=new Catalog();
        // Establish the intended admissible path before negative variants.
        Check.True(LocalEquipmentCraftRules.Plan(a,b,Command(b),catalog,Items,0).Result.Succeeded);
        foreach(uint id in new uint[]{400330357,400330358,400330360})
        {
            var permitted=Replace(b,Title,row=>row with {Template=Items.Get(id)!});
            var command=Command(b);Check.True(LocalEquipmentCraftRules.Plan(a,permitted,command,catalog,Items,0).Result.Succeeded);
        }
        foreach(var bad in new[]{
            Replace(b,Title,row=>row with {Template=Items.Get(400330361)!}),
            Replace(b,Title,row=>row with {Attributes=row.Attributes with {Locked=true}}),
            Replace(b,Title,row=>row with {Attributes=row.Attributes with {ExpiresAt=2000000000}}),
            Replace(b,Title,row=>row with {Template=row.Template with {ResourceHash=TableHash}}),
            Replace(b,Title,row=>row with {Raw119=row.Raw119.SetItem(97,1)}),
            Replace(b,Title,row=>row with {Detail=[1]}),
            Replace(b,RandomBead,row=>row with {Attributes=row.Attributes with {Locked=true}}),
            Replace(b,RandomBead,row=>row with {Attributes=row.Attributes with {ExpiresAt=1}}),
            Replace(b,RandomBead,row=>row with {Template=row.Template with {ResourceHash=CardHash}}),
            Replace(b,RandomBead,row=>row with {Slot=120}),
            Replace(b,RandomBead,row=>row with {Raw119=row.Raw119.SetItem(18,1),Attributes=row.Attributes with {EnchantUpgradeCount=1}})})
        {
            var command=Command(b) with {SourceSlot=LocalItemRules.All(bad).Single(x=>x.Template.TemplateId==RandomBead).Slot};
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(a,bad,command,catalog,Items,0));
        }
        foreach(int draw in new[]{-1,150,100000})Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(a,b,Command(b),catalog,Items,draw));
        foreach(var command in new[]{Command(b) with {SourceList=1},Command(b) with {List=2},Command(b) with {Selection=1}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(a,b,command,catalog,Items,0));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new Catalog();
        var grants=new LocalAssetGrant[]{new(Items.Get(Title)!,1,new(123456,45)),new(Items.Get(RandomBead)!,3,new(0,0)),
            new(Items.Get(CardBead)!,2,new(0,0)),new(Items.Get(Other)!,7,new(0,0))};
        var seeded=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:12345));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;var request=Command(before);var plan=LocalEquipmentCraftRules.Plan(f.Account,before,request,catalog,Items,100);
        var original=Item(before,Title);var source=Item(before,RandomBead);string facts=await f.ReadFactsAsync();
        async Task Reject(LocalAssetsSnapshot proposed,bool generic=false)
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var ignored=generic?await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,proposed,default)
                :await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,proposed,catalog,Items,default);});
        }
        await Reject(plan.Assets,true);await Reject(plan.Assets with {Receipts=before.Receipts},true);
        await Reject(plan.Assets with {Gold=plan.Assets.Gold+1});
        var receipt=plan.Assets.Receipts.Single(x=>!before.Receipts.ContainsKey(x.Key));
        var input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Value.Input)!;
        await Reject(plan.Assets with {Receipts=plan.Assets.Receipts.SetItem(receipt.Key,receipt.Value with
            {Input=JsonSerializer.Serialize(input with {Draw=0})})});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,
            new Catalog{TableResourceHash=CardHash},Items,default);});
        using(await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,Items,default)){}
        await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,Items,new CancellationToken(true));});
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_title_enchant BEFORE UPDATE ON local_item_assets FOR EACH ROW BEGIN IF NEW.raw119<>OLD.raw119 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic title enchant rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,Items,default);});
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_title_enchant");}
        int draws=0;var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,Items,new FoundationExecutor(),()=>{draws++;return 100;});
        var effect=await executor.ExecuteAsync(request,f.Context(),default);
        LocalEquipmentCraftOutcome outcome;
        using(var prepared=effect.Prepared??throw new InvalidOperationException("Title operation did not prepare: "+JsonSerializer.Serialize(effect.Outcome)))
        {Check.True(prepared.Commit() is null);outcome=(LocalEquipmentCraftOutcome)prepared.Success.Outcome!;}
        f.Account=outcome.Account;f.Assets=outcome.Assets!;Check.Equal(1,draws);AssertPair(Item(f.Assets,Title),22);
        string committedFacts=await f.ReadFactsAsync();
        var replayContext=f.Context();replayContext=replayContext with {Snapshot=replayContext.Snapshot with
            {Modules=replayContext.Snapshot.Modules!.Add(typeof(LocalEquipmentCraftReplay),outcome.Replay!)}};
        var replay=await executor.ExecuteAsync(request,replayContext,default);Check.True(replay.Prepared is null);Check.Equal(1,draws);
        Check.Equal(outcome.Result,((LocalEquipmentCraftOutcome)replay.Outcome!).Result);
        var committed=f.Assets;Check.Equal(committedFacts,await f.ReadFactsAsync());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(committed,restored));Check.Equal(original.InstanceId,Item(restored,Title).InstanceId);
        Check.Equal(source.InstanceId,Item(restored,RandomBead).InstanceId);Check.Equal(2u,Item(restored,RandomBead).Count);
        Check.Equal(before.Gold,restored.Gold);Check.Equal(before.Coin,restored.Coin);Check.Equal(before.Cera,restored.Cera);
        Check.True(LocalItemRules.Same(Item(before,Other),Item(restored,Other)));
        async Task Move(byte destination,ushort slot)
        {
            var row=Item(f.Assets,Title);var command=new LocalAssetMove(280,row.Location,row.Slot,row.Template.TemplateId,0,destination,slot,0,0,uint.MaxValue,0,0);
            var moved=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,command).Next;
            using var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,moved,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));AssertPair(Item(f.Assets,Title),22);
        }
        await Move(2,0);await Move(0,original.Slot);await Move(3,13);
        var ordinary=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,CardBead,281),catalog,Items,0);
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,ordinary.Assets,catalog,Items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var cardTarget=Item(await cold.ReadAssetsAsync(f.Account,default),Title);Check.Equal(original.InstanceId,cardTarget.InstanceId);
        Check.True(cardTarget.Attributes.TitleEnchant is null);Check.Equal(Card,cardTarget.Attributes.Enchantment);Check.Bytes(new byte[4],cardTarget.Raw119.AsSpan(97,4).ToArray());
        var final=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,sequence:282),catalog,Items,0);
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,final.Assets,catalog,Items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var ignored=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,plan.Assets,catalog,Items,default);});
        var retired=f.Account;await f.Reconnect(Guid.NewGuid());restored=await cold.ReadAssetsAsync(f.Account,default);
        AssertPair(Item(restored,Title),11);Check.Equal(original.InstanceId,Item(restored,Title).InstanceId);Check.Equal(1u,Item(restored,RandomBead).Count);
        Check.Equal(1u,Item(restored,CardBead).Count);Check.Equal(3,restored.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{_=await cold.ReadAssetsAsync(retired,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"TitleEnchantBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Boot Initial=null!;public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("TitleEnchantBoot",Initial)):Executor.ExecuteAsync(command,context,token);
    }
    private sealed class FaultStore(LocalAccountSnapshot account,LocalAssetsSnapshot before,bool after):ILocalAssetsStore
    {
        public LocalAssetsSnapshot Saved=before;public int Commits,Disposals;
        public IOException Cause=new("Synthetic title enchant uncertain COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Saved);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot old,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot old,
            LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        {
            LocalEquipmentCraftRules.ValidateTransition(expected,old,expected.Selected!,next,catalog,templates);
            next=next with {Revision=old.Revision+1,AccountRevision=old.AccountRevision};
            next=next with {Receipts=next.Receipts.ToImmutableDictionary(pair=>pair.Key,pair=>old.Receipts.ContainsKey(pair.Key)?pair.Value:pair.Value with {Revision=next.Revision})};
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,LocalAssetsRules.ProposedGameplayAccount(account,old,account.Selected!,next),next,after));
        }
        private sealed class Write(FaultStore store,LocalAccountSnapshot account,LocalAssetsSnapshot assets,bool after):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;private bool _disposed;
            public void Commit(){store.Commits++;if(after)store.Saved=assets;throw store.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;store.Disposals++;}
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var dispatcher=new Bootstrap();await using var session=new GameSession(8,dispatcher);var(a,b)=Fixture(session.Id);
            var store=new FaultStore(a,b,after);int draws=0;dispatcher.Initial=new(a,b);
            dispatcher.Executor=new LocalEquipmentCraftExecutor(store,new Catalog(),Items,new FoundationExecutor(),()=>{draws++;return 100;});
            await session.SubmitAsync(new ObserveFrameCommand("TitleEnchantBoot"));Exception? observed=null;SessionResult? result=null;
            try{result=await session.SubmitAsync(Command(b));}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed),observed?.ToString()??"Unknown commit was not reached: "+JsonSerializer.Serialize(result?.Outcome));
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!session.Snapshot.Active);
            Check.True(ReferenceEquals(store.Cause,session.UncertainCommit!.Cause));Check.True(LocalItemRules.SameAssets(b,session.Snapshot.Get<LocalAssetsSnapshot>()!));
            Check.Equal(1,draws);Check.Equal(1,store.Commits);Check.Equal(1,store.Disposals);
            Check.Equal(after?2u:3u,Item(store.Saved,RandomBead).Count);
            if(after)AssertPair(Item(store.Saved,Title),22);else Check.True(Item(store.Saved,Title).Attributes.TitleEnchant is null);
        }
    }
}
