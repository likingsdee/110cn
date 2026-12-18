using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class NpcCargoTransportTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("NPC cargo549 mode2 roster index exact costs complete escrow and rejection rules",Rules);}
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("NPC cargo transport MySQL recipient failure rolls back both characters and preserved escrow claims after reconnect",Storage);
        yield return("NPC cargo549 exact reason2 ACK precedes sender inventory projection and replay charges once",Host);
        yield return("NPC cargo shared material ACK send failure replays every container without another debit",SharedMaterialSendFailure);
    }
    private sealed class Catalog(bool commonMaterial=false):ILocalCargoTransportCatalog
    {
        private readonly CargoTransportTests.Catalog _inner=new();
        public bool EpicPiece;
        public LocalItemTemplate Material=>commonMaterial?_inner.Stone with {AccountCommonInventory=true}:_inner.Stone;
        public LocalItemTemplate Target=>_inner.Target;
        public LocalCargoTransportSource? Source(uint id)=>_inner.Source(id);
        public LocalCargoTransportEquipment? Equipment(uint id)=>_inner.Equipment(id);
        public LocalCargoTransportDefinition? Definition(int type)=>type==7?_inner.Definition(1)! with {StoneType=7}:_inner.Definition(type);
        public LocalNpcCargoTransportQuote? QuoteNpc(uint id)=>id==500?new(id,Target.ResourceHash,new('C',64),[new(400,6,EpicPiece)]):null;
        public void RequireNpc(LocalCharacter character)
        {if(character.Town!=39||character.Area!=0)throw new InvalidDataException("Synthetic NPC is absent from this scene");}
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte layer,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte layer)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte layer)=>null;
    }
    private static LocalItemAsset Rich(LocalItemAsset row)
    {
        var raw=row.Raw119.ToArray();raw[10]=15;raw[13]=1;raw[87]=7;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),uint.MaxValue);
        return row with {Attributes=row.Attributes with {QualitySeed=999999998,Reinforcement=15,Forge=7,Binding=1,Enchantment=uint.MaxValue},
            Raw119=raw.ToImmutableArray(),Detail=[0,255,7,128,1,254,0,33]};
    }
    private static LocalCargoTransportCommand Request(LocalAssetsSnapshot assets)
        =>new(549,0,LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==500).Slot,false,1){Mode=2};
    private static LocalCargoTransportPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Catalog catalog,LocalCargoTransportCommand? request=null)
        =>LocalCargoTransportRules.Plan(account,assets,request??Request(assets),catalog,DateTimeOffset.UtcNow,Guid.NewGuid(),new Towns());
    private static void Escrow(LocalItemAsset source,LocalCharacter recipient,long mailId)
    {
        var mail=recipient.Gameplay.Mailbox.Mails.Single(row=>row.MailId==mailId);
        Check.Equal(1,mail.Attachments.Length);Check.Equal(0u,mail.Gold);
        Check.True(LocalItemRules.Same(source,mail.Attachments.Single().Asset));
        Check.True(!mail.Attachments.Single().Claimed);LocalMailboxRules.Validate(recipient.Gameplay.Mailbox);
    }
    private static Task Rules()
    {
        var(account,empty)=AvatarServiceTestSeed.Empty();var catalog=new Catalog();
        var recipient=account.Selected! with {Id=42,StorageSlot=3,Name="NpcRecv",Revision=0};
        account=account with {Characters=[account.Selected!,recipient]};
        var assets=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(catalog.Material,10,DateTimeOffset.UtcNow),
            LocalGiftBoxRules.Grant(catalog.Target,1,DateTimeOffset.UtcNow));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row with {InstanceId=Guid.NewGuid()}));
        var target=Rich(LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==500));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.InstanceId==target.InstanceId?target:row));
        var request=Request(assets);var plan=Plan(account,assets,catalog,request);
        Check.Equal((byte)2,request.NativeMode);Check.True(!request.Creature);Check.Equal(recipient.Id,plan.Recipient!.Id);
        Check.True(plan.Recipient.Id!=request.TargetCharacterSlot&&plan.Recipient.StorageSlot!=request.TargetCharacterSlot);
        Escrow(target,plan.Recipient,plan.MailId);
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.InstanceId!=target.InstanceId));
        Check.Equal(4u,LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==400).Count);
        Check.Equal(assets.Receipts.Count+1,plan.Assets.Receipts.Count);Check.Equal(assets.Gold,plan.Assets.Gold);Check.Equal(assets.Cera,plan.Assets.Cera);
        LocalCargoTransportRules.ValidatePlan(account,assets,plan);
        Check.Throws<InvalidDataException>(()=>LocalCargoTransportRules.ValidatePlan(account,assets,plan with {MailId=plan.MailId+1}));
        var parsed=LocalCargoTransportPackets.Read(Convert.FromHexString("000009000201000000"));
        Check.Equal((byte)2,parsed.Mode);Check.True(!parsed.Creature);Check.Equal(1u,parsed.CharacterSlot);Check.Equal((ushort)0,parsed.StoneSlot);
        Check.Bytes(Convert.FromHexString("01000009000000000002"),LocalCargoTransportPackets.Accepted(0,9,0,0,2));
        Check.Bytes([0,7,0],LocalCargoTransportPackets.Rejected(7));
        void Reject(LocalAssetsSnapshot before,byte error,LocalCargoTransportCommand? command=null,LocalAccountSnapshot? owner=null)
        {
            try{Plan(owner??account,before,catalog,command??request);throw new InvalidOperationException("Expected NPC cargo rejection");}
            catch(LocalCargoTransportException ex){Check.Equal(error,ex.Error);}
        }
        Reject(assets,7,request with {TargetCharacterSlot=0});Reject(assets,7,request with {TargetCharacterSlot=2});
        Reject(assets,7,request with {TargetCharacterSlot=uint.MaxValue});Reject(assets,7,request with {StoneSlot=1});
        Reject(assets,7,request with {Creature=true});Reject(assets,17,request with {EquipmentSlot=64});
        Reject(LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.Template.TemplateId==400?row with {Count=5}:row)),7);
        Reject(LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.InstanceId==target.InstanceId?row with {Attributes=row.Attributes with {Locked=true}}:row)),214);
        var opening=Plan(account with {Characters=[account.Selected!,recipient with {State=3}]},assets,catalog,request);
        Check.Equal((byte)3,opening.Recipient!.State);Escrow(target,opening.Recipient,opening.MailId);
        catalog.EpicPiece=true;Reject(assets,7);catalog.EpicPiece=false;
        var elsewhere=account.Selected! with {Town=38};
        Check.Throws<InvalidDataException>(()=>Plan(account with {Selected=elsewhere,Characters=[elsewhere,recipient]},assets,catalog,request));
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture Fixture,Catalog Catalog)> Create(bool commonMaterial=false)
    {
        var fixture=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new Catalog(commonMaterial);
        try
        {
            ushort sender=fixture.Account.Selected!.Id;
            fixture.Account=await Select(fixture.EntryStore,fixture.Account,null);
            using(var write=await fixture.EntryStore.PrepareCreateAsync(fixture.Account,"NpcRecv",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
            {write.Commit();fixture.Account=write.Proposed;}
            fixture.Account=await Select(fixture.EntryStore,fixture.Account,sender);
            await fixture.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=2");
            fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
            var next=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,LocalGiftBoxRules.Grant(catalog.Material,10,DateTimeOffset.UtcNow),
                LocalGiftBoxRules.Grant(catalog.Target,1,DateTimeOffset.UtcNow));
            using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default))
            {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
            // An existing enhanced/bound instance is the transfer input, not a new grant policy.
            var target=Rich(LocalItemRules.All(fixture.Assets).Single(row=>row.Template.TemplateId==500));
            await using(var db=await fixture.OpenMySqlAsync())
            {
                using var update=db.CreateCommand();update.CommandText="UPDATE local_item_assets SET attributes_json=@attributes,raw119=@raw,detail=@detail WHERE instance_id=@uid";
                update.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(target.Attributes));
                update.Parameters.AddWithValue("@raw",target.Raw119.ToArray());update.Parameters.AddWithValue("@detail",target.Detail.ToArray());
                update.Parameters.AddWithValue("@uid",target.InstanceId.ToString("N"));Check.Equal(1,await update.ExecuteNonQueryAsync());
            }
            fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
            Check.True(LocalItemRules.Same(target,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==target.InstanceId)));
            return(fixture,catalog);
        }
        catch{await fixture.DisposeAsync();throw;}
    }
    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,ushort? id)
    {
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {write.Commit();account=write.Proposed;}
        if(id is null)return account;
        using var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single(row=>row.Id==id)},false,default);
        selected.Commit();return selected.Proposed;
    }
    private static async Task Reconnect(QuestCinematicTests.Fixture fixture,Guid owner,ushort selected)
    {
        await fixture.EntryStore.ReleaseOwnerAsync(fixture.Account.OwnerGuid,default);
        using(var login=await fixture.EntryStore.PrepareLoginAsync(owner,default)){login.Commit();fixture.Account=login.Proposed;}
        fixture.Account=await Select(fixture.EntryStore,fixture.Account,selected);
        fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
    }
    private static async Task Storage()
    {
        var(fixture,catalog)=await Create();await using var cleanup=fixture;
        var beforeAccount=fixture.Account;var before=fixture.Assets;var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==500);
        var recipient=beforeAccount.Characters[1];var plan=Plan(beforeAccount,before,catalog);string facts=await fixture.ReadFactsAsync();
        await fixture.ExecuteMySqlAsync($"CREATE TRIGGER reject_npc_recipient BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.id={recipient.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='NPC recipient rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try{using var write=await fixture.AssetsStore.PrepareCargoTransportAsync(beforeAccount,before,plan,default);write.Commit();}
                catch(LocalEntryPersistenceException ex)
                {Check.True(ex.InnerException is MySqlException {Number:1644} mysql&&mysql.Message=="NPC recipient rollback");throw;}
            });
        }
        finally{await fixture.ExecuteMySqlAsync("DROP TRIGGER reject_npc_recipient");}
        Check.Equal(facts,await fixture.ReadFactsAsync());
        var rolled=await fixture.EntryStore.ReadLocalEntryAsync(beforeAccount.OwnerGuid,beforeAccount.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(beforeAccount,rolled));
        Check.True(LocalItemRules.SameAssets(before,await fixture.AssetsStore.ReadAssetsAsync(beforeAccount,default)));
        using(var write=await fixture.AssetsStore.PrepareCargoTransportAsync(beforeAccount,before,plan,default))
        {
            LocalNpcCargoTransportRules.ValidatePrepared(beforeAccount,before,plan,write.ProposedAccount,write.ProposedAssets);
            write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;
        }
        Check.Equal(before.Revision+1,fixture.Account.Selected!.Revision);
        Check.Equal(recipient.Revision+1,fixture.Account.Characters[1].Revision);
        Check.Equal(before.Receipts.Count+1,fixture.Assets.Receipts.Count);Check.Equal(before.AccountRevision,fixture.Assets.AccountRevision);
        Check.True(LocalItemRules.All(fixture.Assets).All(row=>row.InstanceId!=target.InstanceId));
        Check.Equal(4u,LocalItemRules.All(fixture.Assets).Single(row=>row.Template.TemplateId==400).Count);
        Escrow(target,fixture.Account.Characters[1],plan.MailId);
        var committed=fixture.Assets;await Reconnect(fixture,Guid.NewGuid(),beforeAccount.Selected!.Id);
        var cold=await fixture.ColdMySqlStoreAsync();var saved=await cold.ReadAssetsAsync(fixture.Account,default);
        Check.True(LocalItemRules.SameAssets(committed,saved));Check.Equal(committed.Revision,saved.Revision);
        Escrow(target,fixture.Account.Characters[1],plan.MailId);
        fixture.Account=await Select(cold,fixture.Account,recipient.Id);fixture.Assets=await cold.ReadAssetsAsync(fixture.Account,default);
        var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single(row=>row.MailId==plan.MailId);
        var claimed=LocalMailboxRules.ClaimIntoInventory(fixture.Account,fixture.Assets,[mail.Attachments.Single().ClaimId]);
        using(var write=await cold.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,
            fixture.Account.Selected with {Gameplay=fixture.Account.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}},claimed.Assets,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var delivered=LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==target.InstanceId);
        Check.True(LocalItemRules.Same(target,delivered with {Location=target.Location,Slot=target.Slot}));
        Check.True(fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single(row=>row.MailId==plan.MailId).FullyClaimed);
        await Reconnect(fixture,Guid.NewGuid(),recipient.Id);cold=await fixture.ColdMySqlStoreAsync();
        var restored=LocalItemRules.All(await cold.ReadAssetsAsync(fixture.Account,default)).Single(row=>row.InstanceId==target.InstanceId);
        Check.True(LocalItemRules.Same(delivered,restored));
    }
    private sealed record Boot(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"NpcCargoBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,new LocalChannelState(LocalChannelKind.Town)];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"NpcCargoBoot"}?ValueTask.FromResult(new CommandEffect("NpcCargoBoot",new Boot(fixture))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task Host()
    {
        var(fixture,catalog)=await Create();await using var cleanup=fixture;
        await using var owner=new GameSession(8,new Bootstrap(fixture,new LocalCargoTransportExecutor(fixture.AssetsStore,catalog,new Towns(),new FoundationExecutor())));
        await Reconnect(fixture,owner.Id,fixture.Account.Selected!.Id);await owner.SubmitAsync(new ObserveFrameCommand("NpcCargoBoot"));
        var target=LocalItemRules.All(fixture.Assets).Single(row=>row.Template.TemplateId==500);Check.Equal((ushort)9,target.Slot);
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,549,601,Convert.FromHexString("000009000201000000")),
            TransportKind.Game,PacketDirection.ClientToServer);
        var handler=LocalCargoTransportModule.Routes().Single().Value;await handler.HandleAsync(packet,context,default);
        Check.Equal(5,frames.Count);Ack(frames[0]);var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Bytes(LocalAssetsModule.BagPacket(committed),frames[1].Body);
        for(int i=1;i<frames.Count;i++){Check.Equal((byte)0,frames[i].Class);Check.Equal((ushort)13,frames[i].Opcode);Check.Equal((ushort)601,frames[i].Sequence);}
        Check.Equal((byte)2,frames[2].Body[0]);Check.Equal((byte)12,frames[3].Body[0]);Check.Equal(LocalItemRules.CommonInventoryLocation,frames[4].Body[0]);
        Check.Equal(4u,LocalItemRules.All(committed).Single(row=>row.Template.TemplateId==400).Count);
        Check.True(LocalItemRules.All(committed).All(row=>row.InstanceId!=target.InstanceId));
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var recipient=account.Characters[1];
        Escrow(target,recipient,recipient.Gameplay.Mailbox.Mails.Single().MailId);
        string facts=await fixture.ReadFactsAsync();frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.Equal(5,frames.Count);Ack(frames[0]);
        Check.Bytes(LocalAssetsModule.BagPacket(committed),frames[1].Body);Check.Bytes(LocalAssetsModule.CargoPacket(committed,2),frames[2].Body);
        Check.Bytes(LocalAssetsModule.CargoPacket(committed,12),frames[3].Body);Check.Bytes(LocalAssetsModule.CommonInventoryPacket(committed),frames[4].Body);
        for(int i=1;i<frames.Count;i++){Check.Equal((byte)0,frames[i].Class);Check.Equal((ushort)13,frames[i].Opcode);Check.Equal((ushort)601,frames[i].Sequence);}
        Check.Equal(facts,await fixture.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await fixture.ColdMySqlStoreAsync();var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(recipient.Revision,saved.Characters[1].Revision);Check.Equal(1,saved.Characters[1].Gameplay.Mailbox.Mails.Length);
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(saved,default)));
        static void Ack(WirePacket frame)
        {Check.Equal((byte)1,frame.Class);Check.Equal((ushort)549,frame.Opcode);Check.Equal((ushort)601,frame.Sequence);Check.Bytes(Convert.FromHexString("01000009000000000002"),frame.Body);}
    }
    private static async Task SharedMaterialSendFailure()
    {
        var(fixture,catalog)=await Create(commonMaterial:true);await using var cleanup=fixture;
        await using var owner=new GameSession(8,new Bootstrap(fixture,new LocalCargoTransportExecutor(fixture.AssetsStore,catalog,new Towns(),new FoundationExecutor())));
        await Reconnect(fixture,owner.Id,fixture.Account.Selected!.Id);await owner.SubmitAsync(new ObserveFrameCommand("NpcCargoBoot"));
        var before=fixture.Assets;var beforeAccount=fixture.Account;
        var material=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==400);
        Check.Equal(LocalItemRules.CommonInventoryLocation,material.Location);Check.Equal(10u,material.Count);
        var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==500);Check.Equal((ushort)9,target.Slot);
        var cause=new IOException("Synthetic NPC projection failed after ACK and bag");bool fail=true;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            if(fail&&frames.Count==2)throw cause;
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,549,602,Convert.FromHexString("000009000201000000")),
            TransportKind.Game,PacketDirection.ClientToServer);
        var handler=LocalCargoTransportModule.Routes().Single().Value;
        Exception? error=null;try{await handler.HandleAsync(packet,context,default);}catch(Exception ex){error=ex;}
        Check.True(ReferenceEquals(cause,error));Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);
        Check.Equal(2,frames.Count);Check.Bytes(Convert.FromHexString("01000009000000000002"),frames[0].Body);
        Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)13,frames[1].Opcode);Check.Equal((byte)0,frames[1].Body[0]);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(before.Revision+1,committed.Revision);Check.Equal(before.AccountRevision+1,committed.AccountRevision);
        Check.Equal(beforeAccount.Characters[1].Revision+1,account.Characters[1].Revision);
        Check.Equal(before.Receipts.Count+1,committed.Receipts.Count);
        Check.Equal(4u,LocalItemRules.All(committed).Single(row=>row.InstanceId==material.InstanceId).Count);
        Check.True(LocalItemRules.All(committed).All(row=>row.InstanceId!=target.InstanceId));
        Check.Equal(1,account.Characters[1].Gameplay.Mailbox.Mails.Length);
        Escrow(target,account.Characters[1],account.Characters[1].Gameplay.Mailbox.Mails.Single().MailId);
        var cold=await fixture.ColdMySqlStoreAsync();var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(account.Characters[1].Revision,saved.Characters[1].Revision);
        Check.Equal(1,saved.Characters[1].Gameplay.Mailbox.Mails.Length);
        var savedAssets=await cold.ReadAssetsAsync(saved,default);
        Check.True(LocalItemRules.SameAssets(committed,savedAssets));Check.Equal(committed.AccountRevision,savedAssets.AccountRevision);
        string facts=await fixture.ReadFactsAsync();frames.Clear();fail=false;
        await handler.HandleAsync(packet,context,default);
        Check.Equal(5,frames.Count);Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)549,frames[0].Opcode);
        Check.Bytes(Convert.FromHexString("01000009000000000002"),frames[0].Body);
        Check.True(frames.All(frame=>frame.Sequence==602));
        byte[] lists=[0,2,12,45];
        for(int i=1;i<frames.Count;i++)
        {Check.Equal((byte)0,frames[i].Class);Check.Equal((ushort)13,frames[i].Opcode);Check.Equal(lists[i-1],frames[i].Body[0]);}
        Check.Bytes(LocalAssetsModule.BagPacket(committed),frames[1].Body);Check.Bytes(LocalAssetsModule.CargoPacket(committed,2),frames[2].Body);
        Check.Bytes(LocalAssetsModule.CargoPacket(committed,12),frames[3].Body);Check.Bytes(LocalAssetsModule.CommonInventoryPacket(committed),frames[4].Body);
        // Independent list45 row fields prove the retried absolute material balance.
        Check.Equal(156,frames[4].Body.Length);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(frames[4].Body.AsSpan(1)));
        Check.Equal(400u,BinaryPrimitives.ReadUInt32LittleEndian(frames[4].Body.AsSpan(5)));
        Check.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(frames[4].Body.AsSpan(9)));
        Check.Equal(facts,await fixture.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        Check.Equal(committed.AccountRevision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.AccountRevision);
        var after=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(account.Characters[1].Revision,after.Characters[1].Revision);Check.Equal(1,after.Characters[1].Gameplay.Mailbox.Mails.Length);
        var final=await cold.ReadAssetsAsync(after,default);Check.True(LocalItemRules.SameAssets(committed,final));
        Check.Equal(before.AccountRevision+1,final.AccountRevision);Check.Equal(before.Receipts.Count+1,final.Receipts.Count);
    }
}
