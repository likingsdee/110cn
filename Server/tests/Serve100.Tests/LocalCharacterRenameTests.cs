using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCharacterRenameTests
{
    private sealed class Catalog:ILocalCharacterRenameCatalog
    {
        public LocalCashOffer? Purchase {get;set;}=new(100902,2682290,1,8800);
        public LocalItemTemplate Bag=new(2660698,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        public LocalCharacterRenameSource? Source(uint id)=>id switch
        {2660698=>new(Bag,false),2682290=>new(Bag with {TemplateId=id,MinimumLevel=30},true),_=>null};
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>true;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character rename135 501 exact native bodies encoding and roster qualification",Wire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Character rename purchase and bag source proofs reject forged state and roll back",Grant);
        yield return("Character rename selector atomic rename global collision old-name reservation and reconnect",Complete);
        yield return("Character rename owner replay exact purchase and bag rejection preserve unrelated goods",Owner);
        yield return("Character rename501 and135 native handlers commit before replies and survive send failure replay",Handler);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 character rename source pair and exact instant purchase resource policy",Actual);
        yield return("Actual110 character rename source hashes and intact instant purchase policy",ActualClient110);
    }
    private static Task Wire()
    {
        var request=LocalCharacterRenamePackets.ReadRename(Convert.FromHexString("01030000004F6C64030000004E657701"));
        Check.Equal((byte)1,request.Index);Check.Equal("Old",request.OldName);Check.Equal("New",request.NewName);Check.Equal((byte)1,request.Reason);
        Check.Equal((ushort)65,LocalCharacterRenamePackets.ReadActivate([65,0]));
        Check.Bytes([1],LocalCharacterRenamePackets.Accepted());Check.Bytes([0,20,0],LocalCharacterRenamePackets.Rejected(20));
        foreach(var bytes in new byte[][]{[],[65],[65,0,0]})Check.Throws<ProtocolException>(()=>LocalCharacterRenamePackets.ReadActivate(bytes));
        foreach(string bad in new[]{"01030000004F6C64030000004E6577","01030000004F6C64030000004E65770100","01030000004F6C64030000004E007701","01030000004F6C64030000004E657703"})
            Check.Throws<ProtocolException>(()=>LocalCharacterRenamePackets.ReadRename(Convert.FromHexString(bad)));
        Check.True(LocalCharacterRenameRules.ValidNewName("六个中文字符"));Check.True(!LocalCharacterRenameRules.ValidNewName("七个中文字符啊"));
        Check.True(LocalCharacterRenameRules.ValidNewName("abcdefghijkl"));Check.True(!LocalCharacterRenameRules.ValidNewName("abcdefghijklm"));
        Check.True(!LocalCharacterRenameRules.ValidNewName("bad name"));Check.True(!LocalCharacterRenameRules.ValidNewName("a\0b"));
        var view=new LocalCharacterView(1,"ab",0,1,0,1,new byte[92],true){RenamePending=true,PurchasedRename=true};
        // 15-byte roster header + display U16 + DSTR U32 + two encoded bytes.
        var roster=LocalEntryPackets.Roster([view]);Check.Equal((byte)1,roster[23]);Check.Equal((byte)1,roster[24]);
        var bag=LocalEntryPackets.Roster([view with {PurchasedRename=false}]);Check.Equal((byte)1,bag[23]);Check.Equal((byte)0,bag[24]);
        Check.Equal((byte)0,bag[28]);Check.Equal((byte)0,bag[29]);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Roster([view with {RenamePending=false}]));
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture Fixture,Catalog Catalog)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();var c=new Catalog();
        try
        {
            var store=(MySqlStateStore)f.EntryStore;
            await f.Save(f.Account.Selected! with {Level=30});
            await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cera=30000 WHERE account='local'");
            f.Account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await store.ReadAssetsAsync(f.Account,default);
            var items=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Bag,2,DateTimeOffset.UtcNow));
            using(var writer=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,items,default))
            {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
            return(f,c);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static ushort Slot(QuestCinematicTests.Fixture f)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==2660698).Slot;
    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static async Task Grant()
    {
        var setup=await Create();await using var f=setup.Fixture;var c=setup.Catalog;
        var store=(MySqlStateStore)f.EntryStore;long now=Now;var buy=new LocalCashBuyCommand(44,100902);
        var plan=LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,buy,c,now);
        Check.Equal(21200L,plan.Assets.Cera);Check.Equal(2682290u,plan.Character.Gameplay.CharacterRename!.PendingSource);
        Check.Equal(2u,LocalItemRules.All(plan.Assets).Single().Count);
        using(var rollback=await store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,plan,default)){}
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        foreach(var forged in new[]{plan with {Assets=plan.Assets with {Cera=30000}},plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},
            plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {CharacterRename=plan.Character.Gameplay.CharacterRename! with {PendingSource=2660698}}}}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await store.PrepareSaveAsync(f.Account,f.Account with {Selected=plan.Character},false,default);});
        var source=LocalItemRules.All(f.Assets).Single();
        foreach(var attributes in new[]{source.Attributes with {Locked=true},source.Attributes with {ExpiresAt=now-1}})
        {
            var altered=source with {Attributes=attributes};
            var invalid=LocalItemRules.WithItems(f.Assets,[altered]);
            Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,invalid,source.Slot,null,c,now));
        }
        foreach(var bad in new[]{new LocalCashBuyCommand(44,[100902,100902]),new LocalCashBuyCommand(44,[100902,42]),
            buy with {Selections=[new(100902,0,255,0){CouponTemplate=99}]},buy with {Selections=[new(100902,1,255,0)]}})
            Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,bad,c,now));
        c.Purchase=c.Purchase! with {Cera=1};Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,buy,c,now));c.Purchase=new(100902,2682290,1,8800);
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_rename BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rename rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var writer=await store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,plan,default);writer.Commit();});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_rename");}
        Check.Equal(30000L,(await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);
        var bag=LocalCharacterRenameRules.Grant(f.Account,f.Assets,Slot(f),null,c,now);
        Check.Equal(30000L,bag.Assets.Cera);Check.Equal(1u,LocalItemRules.All(bag.Assets).Single().Count);
        using(var writer=await store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,bag,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,f.Assets,Slot(f),null,c,now));
        await ToList(f);string oldName=f.Account.Characters[0].Name;
        using(var writer=await store.PrepareCharacterRenameAsync(f.Account,new(49,0,oldName,"BagRenamed",1),now,default))
        {writer.Commit();f.Account=writer.Proposed;}
        Check.Equal(0L,LocalCharacterRenameRules.State(f.Account.Characters[0]).NextAllowedAt);
        Check.True(await store.IsLocalNameAvailableAsync(f.Account,oldName,default));
    }
    private static async Task ToList(QuestCinematicTests.Fixture f)
    {using var writer=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);writer.Commit();f.Account=writer.Proposed;}
    private static async Task Complete()
    {
        var setup=await Create();await using var f=setup.Fixture;var c=setup.Catalog;
        var store=(MySqlStateStore)f.EntryStore;long now=Now;
        var plan=LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,new(50,100902),c,now);
        using(var grant=await store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,plan,default))
        {grant.Commit();f.Account=grant.ProposedAccount;f.Assets=grant.ProposedAssets;}
        await ToList(f);
        using(var create=await store.PrepareCreateAsync(f.Account,"Taken",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();f.Account=create.Proposed;}
        var original=f.Account.Characters[0];var request=new LocalCharacterRenameCommand(60,0,original.Name,"Renamed",1);
        foreach(var invalid in new[]{request with {OldName="wrong"},request with {DisplayIndex=1},request with {NewName="TooLongName123"},request with {Reason=0}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await store.PrepareCharacterRenameAsync(f.Account,invalid,now,default);});
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async()=>{using var writer=await store.PrepareCharacterRenameAsync(f.Account,request with {NewName="taken"},now,default);});
        Check.True(LocalCharacterRenameRules.State((await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Characters[0]).Pending);
        using(var rollback=await store.PrepareCharacterRenameAsync(f.Account,request,now,default)){}
        Check.True(await store.IsLocalNameAvailableAsync(f.Account,"Renamed",default));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var select=await store.PrepareSaveAsync(f.Account,f.Account with {Selected=original,Phase=LocalEntryPhase.TownReady},false,default);});
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_new_name BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NOT (NEW.name <=> OLD.name) THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='name rollback';
                END IF;
            END
            """);
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var writer=await store.PrepareCharacterRenameAsync(f.Account,request,now,default);writer.Commit();});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_new_name");}
        using(var writer=await store.PrepareCharacterRenameAsync(f.Account,request,now,default)){writer.Commit();f.Account=writer.Proposed;}
        var renamed=f.Account.Characters[0];Check.Equal("Renamed",renamed.Name);Check.Equal(now+90L*86400,LocalCharacterRenameRules.State(renamed).NextAllowedAt);
        Check.True(!await store.IsLocalNameAvailableAsync(f.Account,original.Name.ToUpperInvariant(),default));
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async()=>{using var writer=await store.PrepareCreateAsync(f.Account,original.Name,new LocalEntryTests.SyntheticTemplates().Get(0)!,uint.MaxValue,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await store.PrepareCharacterRenameAsync(f.Account,request,now,default);});
        var old=f.Account;await store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal("Renamed",f.Account.Characters[0].Name);Check.True(!LocalEntryModule.View(f.Account.Characters[0]).RenamePending);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await store.IsLocalNameAvailableAsync(old,"Fresh",default));
        Check.True(!await store.IsLocalNameAvailableAsync(f.Account,original.Name,default));
        await f.ExecuteMySqlAsync("UPDATE local_name_reservations SET expires_at=1");Check.True(await store.IsLocalNameAvailableAsync(f.Account,original.Name,default));
    }
    private static async Task Owner()
    {
        var setup=await Create();await using var f=setup.Fixture;var c=setup.Catalog;
        var store=(MySqlStateStore)f.EntryStore;var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town))}};
        var owner=new LocalCharacterRenameExecutor(store,store,store,c,new FoundationExecutor(),new Towns());
        var command=new LocalCashBuyCommand(123,100902);var effect=await owner.ExecuteAsync(command,context,default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var result=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.CashBought,result.Result);
            f.Account=result.Account;f.Assets=result.Assets!;
            foreach(var state in result.StateChanges)context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(state.GetType(),state)}};
            var repeat=await owner.ExecuteAsync(command,context,default);Check.True(repeat.Prepared is null);Check.Equal(LocalCommerceStatus.CashBought,((LocalCommerceOutcome)repeat.Outcome!).Result);
            Check.Equal(21200L,((LocalCommerceOutcome)repeat.Outcome!).Assets!.Cera);
            var other=await owner.ExecuteAsync(command with {Seq=124},context,default);Check.True(other.Prepared is null);Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)other.Outcome!).Result);
            var activate=await owner.ExecuteAsync(new LocalCharacterRenameActivateCommand(125,Slot(f)),context,default);
            Check.Equal(LocalCharacterRenameStatus.Rejected,((LocalCharacterRenameOutcome)activate.Outcome!).Result);
        }
        await ToList(f);await store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        var view=LocalEntryModule.View(f.Account.Characters[0]);Check.True(view.RenamePending&&view.PurchasedRename);
        Check.Equal(21200L,f.Account.Cera);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RenameBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"RenameBoot"}
        ?ValueTask.FromResult(new CommandEffect("RenameBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task Handler()
    {
        var setup=await Create();await using var f=setup.Fixture;var c=setup.Catalog;
        var store=(MySqlStateStore)f.EntryStore;var towns=new Towns();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalCharacterRenameExecutor(store,store,store,c,
            new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()),towns)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RenameBoot"));
        bool fail=true;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var routes=LocalCharacterRenameModule.Routes([]).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,501,40,new PacketWriter(2).U16(Slot(f)).Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await routes[501].HandleAsync(packet,context,default));
        Check.Equal(1u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        fail=false;await routes[501].HandleAsync(packet,context,default);Check.Bytes([1],frames.Single().Body);
        var returned=await owner.SubmitAsync(new LocalReturnCommand());Check.Equal(LocalEntryStatus.Returned,((LocalEntryOutcome)returned.Outcome!).Status);
        string oldName=owner.Snapshot.Get<LocalAccountSnapshot>()!.Characters[0].Name;
        var bytes=Encoding.ASCII.GetBytes(oldName);var body=new PacketWriter(40).U8(0).U32((uint)bytes.Length).Raw(bytes).U32(6).Raw(Encoding.ASCII.GetBytes("Native")).U8(1).Bytes();
        packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,135,41,body),TransportKind.Game,PacketDirection.ClientToServer);
        fail=true;await Check.ThrowsAsync<IOException>(async()=>await routes[135].HandleAsync(packet,context,default));
        Check.Equal("Native",owner.Snapshot.Get<LocalAccountSnapshot>()!.Characters[0].Name);
        fail=false;await routes[135].HandleAsync(packet,context,default);Check.Bytes([1],frames.Last().Body);Check.Equal((ushort)135,frames.Last().Opcode);
        var saved=await store.ReadLocalEntryAsync(owner.Id,owner.Snapshot.Get<LocalAccountSnapshot>()!.Epoch,default);
        Check.Equal("Native",saved.Characters[0].Name);Check.True(!LocalCharacterRenameRules.State(saved.Characters[0]).Pending);
    }
    private static Task ActualClient110()
    {
        const string pvfPath=@"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath=@"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if(!File.Exists(pvfPath)||!File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider=new PvfResourceProvider(pvfPath,profilePath,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalPvfCharacterRenameCatalog(provider);
        catalog.Prepare();
        var bag=catalog.Templates.Single();
        Check.Equal(2660698u,bag.TemplateId);
        Check.Equal(LocalPvfCharacterRenameCatalog.Client110BagHash,bag.ResourceHash);
        var purchase=catalog.Source(2682290)!;
        Check.True(purchase.PurchaseOnly);
        Check.Equal((byte)30,purchase.Template.MinimumLevel);
        Check.Equal(LocalPvfCharacterRenameCatalog.Client110PurchaseHash,purchase.Template.ResourceHash);
        Check.Equal(new LocalCashOffer(100902,2682290,1,8800),catalog.Purchase!);
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfCharacterRenameCatalog(provider);catalog.Prepare();
        Check.Equal(1,catalog.Templates.Count());Check.Equal(2660698u,catalog.Templates.Single().TemplateId);
        Check.Equal(8800u,catalog.Purchase!.Cera);Check.Equal((byte)30,catalog.Source(2682290)!.Template.MinimumLevel);
        Check.True(catalog.Source(25) is null);Check.True(catalog.Source(745) is null);return Task.CompletedTask;
    }
}
