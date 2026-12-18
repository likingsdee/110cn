using System.Buffers.Binary;
using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AvatarEmblemTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private sealed class Catalog:ILocalEmblemCatalog
    {
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>wornSlot switch {14=>[4,4],19=>[2,2],_=>[]};
        public int EmblemColor(uint templateId)=>templateId switch
        {
            >=2500000 and <=2500004=>1,>=2510000 and <=2510004 or 2510046=>2,
            >=2520000 and <=2520004=>4,>=2530000 and <=2530004=>8,_=>0
        };
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem 201/907/908 native packets reject padding and mismatched colors",Packets);
        yield return("Emblem replacement debits one shared stack across occupied equipment and avatar sockets",ReplaceSockets);
        yield return("110CN C907 resolves equipment by wire list, slot and template",ReplaceWornEquipmentSockets);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Emblem 201/908/907 plans persist their socket blocks and roll back atomically",Storage);
    }
    private static LocalItemTemplate Equipment()=>new(700001,LocalItemKind.Equipment,9,64,14,1,45,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
    private static LocalItemTemplate Emblem(uint id)=>new(id,LocalItemKind.Stackable,289,360,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate SocketMaterial()=>new(LocalEquipmentSocketRules.MaterialTemplate,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static LocalSpecialTemplate AvatarTemplate()=>SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar)
        with{InitialAvatarSocketCount=2,InitialAvatarSocketLayout=new(4,4)};
    private static async Task<QuestCinematicTests.Fixture> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var template=AvatarTemplate();
            var avatar=new LocalSpecialAsset(Guid.Empty,template,1,0,new(1234567u,37),new byte[153].ToImmutableArray(),
                new LocalAvatarDetail(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(template),ImmutableArray<byte>.Empty,0));
            await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay
                with{SpecialAssets=new LocalSpecialAssetsState([avatar])}});
            var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                new LocalAssetGrant(Equipment(),1,new(1234567u,45)),
                new LocalAssetGrant(SocketMaterial(),1,new(1234567u,0)),
                new LocalAssetGrant(Emblem(2520000),2,new(1234567u,0)),
                new LocalAssetGrant(Emblem(2500000),1,new(1234567u,0)));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return f;
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static ushort Slot(QuestCinematicTests.Fixture f,uint template)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==template).Slot;
    private static Task ReplaceSockets()
    {
        var character=TownRouteCatalogTests.Character(100) with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80}}};
        var avatarTemplate=AvatarTemplate();
        var layout=LocalSpecialAssetsRules.InitialAvatarSockets(avatarTemplate).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(layout.AsSpan(2),2520001);
        var avatar=new LocalSpecialAsset(Guid.NewGuid(),avatarTemplate,1,0,new(1234567u,37),new byte[153].ToImmutableArray(),
            new LocalAvatarDetail(Guid.NewGuid(),layout.ToImmutableArray(),[],0));
        character=character with {Gameplay=character.Gameplay with {SpecialAssets=new LocalSpecialAssetsState([avatar])}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var raw=new byte[119];raw[60]=2;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61),2520001);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(65),-1);
        var target=new LocalItemAsset(Guid.NewGuid(),Equipment(),1,0,9,new(1234567u,45),raw.ToImmutableArray(),[]);
        var source=new LocalItemAsset(Guid.NewGuid(),Emblem(2520000),2,0,289,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,character.Id,0,[]){Items=[target,source]};
        var catalog=new Catalog();
        ImmutableArray<LocalEmblemSlot> rows=[new(289,123,0),new(289,123,1)];
        var equipment=new LocalEquipmentEmblemCommand(12,9,456,rows);
        var plan=LocalEquipmentEmblemRules.Plan(account,assets,equipment,catalog,Now);
        LocalEquipmentEmblemRules.ValidatePlan(account,assets,plan);
        var result=plan.Assets.Items.Single();
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(result.Raw119.AsSpan(61,4)));
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(result.Raw119.AsSpan(65,4)));
        Check.Equal(new LocalEmblemRemaining(289,0),plan.Remaining.Single());
        var request=new LocalEmblemCommand(13,1,0,567,rows);
        var receivedAgain=rows.ToArray().ToImmutableArray();
        Check.True(equipment.SameRequest(equipment with {Rows=receivedAgain}));
        Check.True(request.SameRequest(request with {Rows=receivedAgain}));
        Check.True(!equipment.SameRequest(equipment with {Sequence=13}));
        Check.True(!request.SameRequest(request with {Rows=rows.SetItem(0,new(289,125,0))}));
        var worn=LocalEmblemRules.Plan(account,assets,request,catalog,Now);
        LocalEmblemRules.ValidatePlan(account,assets,worn);
        var sockets=worn.Character.Gameplay.SpecialAssets.Items.Single().Avatar!.Sockets;
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(2,4)));
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(8,4)));
        Check.Equal(new LocalEmblemRemaining(289,0),worn.Remaining.Single());
        var shortStack=assets with {Items=[target,source with {Count=1}]};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(account,shortStack,equipment,catalog,Now));
        return Task.CompletedTask;
    }
    private static Task ReplaceWornEquipmentSockets()
    {
        var body=Convert.FromHexString("1300837BFA05022A01DE4C2600002A01DE4C26000100");
        var request=Client110FestivalItemsPackets.ReadEquipmentEmblem110(body);
        Check.Equal((byte)3,request.TargetLocation);
        body[^1]=1;
        var bagRequest=Client110FestivalItemsPackets.ReadEquipmentEmblem110(body);
        Check.Equal((byte)0,bagRequest.TargetLocation);
        body[^1]=2;
        Check.Throws<ProtocolException>(()=>Client110FestivalItemsPackets.ReadEquipmentEmblem110(body));
        var character=TownRouteCatalogTests.Character(100) with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var raw=new byte[119];raw[60]=2;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61),2510001);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(65),-1);
        var target=new LocalItemAsset(Guid.NewGuid(),Equipment() with {TemplateId=100301699,WornSlot=19},
            1,3,19,new(1234567u,45),raw.ToImmutableArray(),[]);
        var source=new LocalItemAsset(Guid.NewGuid(),Emblem(2510046),2,0,298,new(0,0),new byte[119].ToImmutableArray(),[]);
        var carried=target with {InstanceId=Guid.NewGuid(),Location=0};
        var catalog=new Catalog();
        var command=new LocalEquipmentEmblemCommand(12,request.Target,request.Reference,
            request.Rows.Select(row=>new LocalEmblemSlot(row.Slot,row.Reference,row.Socket)).ToImmutableArray()){TargetLocation=request.TargetLocation};
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,character.Id,0,[]){Items=[target,source]};
        var plan=LocalEquipmentEmblemRules.Plan(account,assets,command,catalog,Now);
        LocalEquipmentEmblemRules.ValidatePlan(account,assets,plan);
        var result=plan.Assets.Items.Single();
        Check.Equal(target.InstanceId,result.InstanceId);
        Check.Equal((byte)3,result.Location);
        Check.Equal(2510046,BinaryPrimitives.ReadInt32LittleEndian(result.Raw119.AsSpan(61,4)));
        Check.Equal(2510046,BinaryPrimitives.ReadInt32LittleEndian(result.Raw119.AsSpan(65,4)));
        Check.Equal(new LocalEmblemRemaining(298,0),plan.Remaining.Single());

        var collision=assets with {Items=[target,source,carried]};
        var selected=LocalEquipmentEmblemRules.Plan(account,collision,command,catalog,Now);
        LocalEquipmentEmblemRules.ValidatePlan(account,collision,selected);
        Check.Equal(carried,selected.Assets.Items.Single(row=>row.InstanceId==carried.InstanceId));
        var bagCommand=command with {TargetLocation=bagRequest.TargetLocation};
        var bagPlan=LocalEquipmentEmblemRules.Plan(account,collision,bagCommand,catalog,Now);
        LocalEquipmentEmblemRules.ValidatePlan(account,collision,bagPlan);
        Check.Equal(target,bagPlan.Assets.Items.Single(row=>row.InstanceId==target.InstanceId));
        Check.Equal(2510046,BinaryPrimitives.ReadInt32LittleEndian(
            bagPlan.Assets.Items.Single(row=>row.InstanceId==carried.InstanceId).Raw119.AsSpan(61,4)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(account,collision,
            command with {TargetReference=uint.MaxValue-1},catalog,Now));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(account,assets,
            command with {Rows=command.Rows.SetItem(0,command.Rows[0] with {Reference=2510001})},catalog,Now));
        return Task.CompletedTask;
    }

    private static Task Packets()
    {
        var writer=new PacketWriter(24);writer.U8(3).U16(9).U32(401342329).U8(1).U16(289).U32(490185290).U8(0);
        var body=new byte[24];writer.Bytes().CopyTo(body,0);
        var decoded=LocalEmblemPackets.ReadAvatar(body);
        Check.Equal((byte)3,decoded.Space);Check.Equal((ushort)9,decoded.Target);Check.Equal(401342329u,decoded.Reference);
        Check.Equal(new LocalEmblemRowView(289,490185290,0),decoded.Rows.Single());
        body[23]=1;Check.Throws<ProtocolException>(()=>LocalEmblemPackets.ReadAvatar(body));
        body[23]=0;body[0]=2;Check.Throws<ProtocolException>(()=>LocalEmblemPackets.ReadAvatar(body));
        Check.Bytes([0,19,0],LocalEmblemPackets.Rejected());
        var ack=LocalEmblemPackets.Accepted([new(290,3),new(289,1)]);
        Check.Bytes([1,2,0x21,0x01,1,0,0,0,0x22,0x01,3,0,0,0],ack);
        var socketWriter=new PacketWriter(16);socketWriter.U16(9).U32(700001).U16(289);
        var socketBody=new byte[16];socketWriter.Bytes().CopyTo(socketBody,0);
        Check.Equal((ushort)289,LocalEmblemPackets.ReadSocket(socketBody).Material);
        Check.Bytes([1,1,0x21,0x01,20,0,0,0],LocalEmblemPackets.Accepted([new(289,20)]));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await Create();var catalog=new Catalog();var store=f.AssetsStore;
        ushort equipment=Slot(f,700001),material=Slot(f,LocalEquipmentSocketRules.MaterialTemplate),cSlot=Slot(f,2520000),aSlot=Slot(f,2500000);
        // 201 embeds one C emblem into the avatar's native C socket.
        var avatarPlan=LocalEmblemRules.Plan(f.Account,f.Assets,
            new LocalEmblemCommand(201,1,0,490185290,[new LocalEmblemSlot(cSlot,490185290,0)]),catalog,Now);
        LocalEmblemRules.ValidatePlan(f.Account,f.Assets,avatarPlan);
        Check.Equal(new LocalEmblemRemaining(cSlot,1),avatarPlan.Remaining.Single());
        var sockets=avatarPlan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Slot==0).Avatar!.Sockets;
        Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(sockets.AsSpan(0,2)));
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(2,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(8,4)));
        Check.Throws<InvalidDataException>(()=>LocalEmblemRules.Plan(f.Account,f.Assets,
            new LocalEmblemCommand(201,1,0,490185290,[new LocalEmblemSlot(aSlot,490185290,0)]),catalog,Now));
        // The native client may feed one stack into several sockets in one request.
        var sharedStack=LocalEmblemRules.Plan(f.Account,f.Assets,
            new LocalEmblemCommand(201,1,0,490185290,[new LocalEmblemSlot(cSlot,490185290,0),new LocalEmblemSlot(cSlot,490185290,1)]),catalog,Now);
        Check.Equal(new LocalEmblemRemaining(cSlot,0),sharedStack.Remaining.Single());
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(
            sharedStack.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Slot==0).Avatar!.Sockets.AsSpan(8,4)));
        using(var write=await store.PrepareAvatarEmblemAsync(f.Account,f.Assets,avatarPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Assets=await store.ReadAssetsAsync(f.Account,default);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==2520000).Count);
        var avatar=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Slot==0);
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(
            avatar.Avatar!.Sockets.AsSpan(2,4)));
        // 908 opens the two native coat sockets, then 907 embeds the remaining C emblem.
        var openPlan=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,
            new LocalEquipmentSocketCommand(908,equipment,700001,material),catalog,Now);
        LocalEquipmentSocketRules.ValidatePlan(f.Account,f.Assets,openPlan);
        string before=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_emblem BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='emblem rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try { using var write=await store.PrepareEquipmentSocketAsync(f.Account,f.Assets,openPlan,default);write.Commit(); }
                catch(LocalEntryPersistenceException error)
                {
                    Check.True(error.InnerException is MySqlException {Number:1644} fault&&fault.Message=="emblem rollback");
                    throw;
                }
            });
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_emblem");}
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));
        Check.Equal(before,await f.ReadFactsAsync());
        Check.Equal(0,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001).Raw119[60]);
        using(var write=await store.PrepareEquipmentSocketAsync(f.Account,f.Assets,openPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var opened=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001);
        Check.Equal((byte)2,opened.Raw119[60]);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(opened.Raw119.AsSpan(61,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(opened.Raw119.AsSpan(65,4)));
        Check.True(LocalItemRules.All(f.Assets).All(x=>x.Template.TemplateId!=LocalEquipmentSocketRules.MaterialTemplate));
        var embedPlan=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,
            new LocalEquipmentEmblemCommand(907,opened.Slot,700001,[new LocalEmblemSlot(cSlot,490185290,0)]),catalog,Now);
        LocalEquipmentEmblemRules.ValidatePlan(f.Account,f.Assets,embedPlan);
        Check.Equal(new LocalEmblemRemaining(cSlot,0),embedPlan.Remaining.Single());
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,
            new LocalEquipmentEmblemCommand(907,opened.Slot,700001,[new LocalEmblemSlot(aSlot,2500000,0)]),catalog,Now));
        using(var write=await store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,embedPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var embedded=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001);
        cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(saved,default);
        Check.True(LocalSpecialAssetsRules.Same(avatar,saved.Selected!.Gameplay.SpecialAssets.Items.Single()));
        Check.True(LocalItemRules.Same(embedded,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001)));
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(embedded.Raw119.AsSpan(61,4)));
        Check.True(LocalItemRules.All(f.Assets).All(x=>x.Template.TemplateId!=2520000));

        f.Account=saved;
        await ReplaceWornEquipmentInStorage(f,catalog,embedded);
    }

    private static async Task ReplaceWornEquipmentInStorage(QuestCinematicTests.Fixture f,Catalog catalog,LocalItemAsset embedded)
    {
        var store=f.AssetsStore;
        async Task MoveAsync(LocalItemAsset item,byte destination,ushort slot)
        {
            var move=new LocalAssetMove(10,item.Location,item.Slot,item.Template.TemplateId,0,destination,slot,0,0,uint.MaxValue,0,0);
            var next=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,move).Next;
            using var write=await store.PrepareAssetsAsync(f.Account,f.Assets,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }

        ushort wornSlot=embedded.Template.WornSlot;
        await MoveAsync(embedded,3,wornSlot);
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            new LocalAssetGrant(embedded.Template,1,new(1234567u,45)),
            new LocalAssetGrant(Emblem(2520001),1,new(0,0)));
        using(var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var carried=LocalItemRules.All(f.Assets).Single(row=>row.Location==0&&row.Template.TemplateId==embedded.Template.TemplateId);
        await MoveAsync(carried,0,wornSlot);

        var inventory=LocalItemRules.All(f.Assets).ToArray();
        var bagCopy=inventory.Single(row=>row.Location==0&&row.Slot==wornSlot);
        var wornCopy=inventory.Single(row=>row.Location==3&&row.Slot==wornSlot);
        var source=inventory.Single(row=>row.Location==0&&row.Template.TemplateId==2520001);
        Check.Equal(bagCopy.Template,wornCopy.Template);
        Check.Equal(embedded.InstanceId,wornCopy.InstanceId);
        Check.Equal(carried.InstanceId,bagCopy.InstanceId);
        Check.Equal(1u,source.Count);
        var request=new LocalEquipmentEmblemCommand(11,wornSlot,wornCopy.Template.TemplateId,
            [new LocalEmblemSlot(source.Slot,source.Template.TemplateId,0)]){TargetLocation=3};
        var plan=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,request,catalog,Now);
        Check.Equal(new LocalEmblemRemaining(source.Slot,0),plan.Remaining.Single());
        string before=await f.ReadFactsAsync();
        // The exhausted source is deleted before the changed equipment row is updated.
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_worn_emblem BEFORE UPDATE ON local_item_assets FOR EACH ROW
            BEGIN
                IF OLD.location=3 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='worn emblem rollback';
                END IF;
            END
            """);
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try { using var write=await store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,plan,default);write.Commit(); }
                catch(LocalEntryPersistenceException error)
                {
                    Check.True(error.InnerException is MySqlException {Number:1644} fault&&fault.Message=="worn emblem rollback");
                    throw;
                }
            });
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_worn_emblem");}
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));
        Check.Equal(before,await f.ReadFactsAsync());

        using(var write=await store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var reloaded=await cold.ReadAssetsAsync(saved,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,reloaded));
        var rows=LocalItemRules.All(reloaded).ToArray();
        Check.True(LocalItemRules.Same(bagCopy,rows.Single(row=>row.Location==0&&row.Slot==wornSlot)));
        Check.True(LocalEmblemRules.SameExceptEquipmentSockets(wornCopy,
            rows.Single(row=>row.Location==3&&row.Slot==wornSlot)));
        Check.Equal(2520001,BinaryPrimitives.ReadInt32LittleEndian(
            rows.Single(row=>row.InstanceId==wornCopy.InstanceId).Raw119.AsSpan(61,4)));
        Check.True(rows.All(row=>row.InstanceId!=source.InstanceId));
    }
}
