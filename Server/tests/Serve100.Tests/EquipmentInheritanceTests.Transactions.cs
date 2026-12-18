using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class EquipmentInheritanceTests
{
    private static Task Packets()
    {
        byte[] body=Convert.FromHexString("1200C0D5FB051300C1D5FB052BA23F1D");
        Check.Equal(new LocalEquipmentInheritanceRequest(18,100390336,19,100390337,490709547),LocalEquipmentInheritancePackets.Read(body));
        Check.Bytes(Convert.FromHexString("011200C0D5FB051300C1D5FB05"),LocalEquipmentInheritancePackets.Succeeded(18,100390336,19,100390337));
        foreach(var wrong in new[]{body[..15],body.Concat(new byte[]{0}).ToArray(),new byte[16],Convert.FromHexString("1200C0D5FB051200C1D5FB05FFFFFFFF"),Convert.FromHexString("1200C0D5FB051300C1D5FB05FEFFFFFF")})
            Check.Throws<ProtocolException>(()=>LocalEquipmentInheritancePackets.Read(wrong));
        var bag=new LocalBagItemView(18,100390336,123,0,new byte[119],true){Inherited=true,FusionSource=1234};
        var native=LocalAssetsPackets.ItemRow(bag);Check.Equal((byte)6,native[0x7b]);Check.Equal(1234u,BinaryPrimitives.ReadUInt32LittleEndian(native.AsSpan(0x7c)));
        Check.True(native.Where((_,i)=>i>=119&&i!=123&&i is not (>=124 and <=127)).All(v=>v==0));
        Check.Equal((byte)6,LocalEquipmentSelectionPackets.NativeRow(LocalEquipmentSelectionPackets.CommerceView(bag))[123]);
        // The three features share core123; none may replace another feature's bit.
        var restricted=bag with {EpicExchangeInstance=true,DisjointRestricted=true,BanTransportStone=true};
        var combined=LocalAssetsPackets.ItemRow(restricted);
        var expected=(byte[])native.Clone();expected[119]=1;expected[109]=1;expected[123]=7;
        Check.Bytes(expected,combined);
        Check.Bytes(expected,LocalEquipmentSelectionPackets.NativeRow(LocalEquipmentSelectionPackets.CommerceView(restricted)));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ItemRow(restricted with {Equipment=false}));
        var actor=LocalEquipmentPackets.ActorRow(new(25,100390336,123,0,new byte[119]){Inherited=true});
        Check.Bytes(Convert.FromHexString("0100000002000000000400000000000000"),actor[^17..]);
        return Task.CompletedTask;
    }
    private static async Task Rejections()
    {
        await using var f=await Seed();var c=new Catalog();var before=f.Assets;var command=Request(before);
        foreach(var bad in new[]{command with {TemplateId=1},command with {MaterialTemplateId=1},command with {SourceSlot=command.Slot},
            command with {List=3},command with {PortableTemplateId=0},command with {PortableTemplateId=-2}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,bad,c,c,0));
        foreach(uint id in new[]{Source,Target})
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[] {
            r=>r with {Attributes=r.Attributes with {Locked=true}},r=>r with {Attributes=r.Attributes with {ExpiresAt=1}},
            r=>r with {Attributes=r.Attributes with {Binding=1}},r=>r with {Detail=[1]},r=>r with {Raw119=r.Raw119.SetItem(61,1)},
            r=>r with {Template=r.Template with {ResourceHash=new('B',64)}},r=>r with {Location=2,Slot=1}})
        {
            var invalid=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.Template.TemplateId==id?mutate(r):r));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,invalid,command,c,c,0));
        }
        var noMaterial=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(r=>r.Template.TemplateId!=EquipmentCraftTests.Material));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,noMaterial,command,c,c,0));
        var portable=LocalEquipmentCraftRules.Plan(f.Account,noMaterial,Request(noMaterial,(int)Voucher),c,c,0);
        Check.Equal(1u,Item(portable.Assets,Voucher).Count);Check.Equal(noMaterial.Gold,portable.Assets.Gold);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,noMaterial,f.Account.Selected!,portable.Assets,c,c);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[] {r=>r with {Attributes=r.Attributes with {Locked=true}},r=>r with {Attributes=r.Attributes with {ExpiresAt=1}}})
        {
            var invalid=LocalItemRules.WithItems(noMaterial,LocalItemRules.All(noMaterial).Select(r=>r.Template.TemplateId==Voucher?mutate(r):r));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,invalid,Request(invalid,(int)Voucher),c,c,0));
        }
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,LocalEquipmentCraftRules.Plan(f.Account,before,command,c,c,0).Assets,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"InheritanceBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand cmd,CommandContext context,CancellationToken token)=>cmd is ObserveFrameCommand
        ?ValueTask.FromResult(new CommandEffect("Boot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(cmd,context,token);}
    public static async Task MySql()
    {
        foreach(bool portable in new[]{false,true})
        {
            await using var database=await MySqlTestDatabase.CreateAsync();await RoundTrip(portable,database);
        }
    }
    private static async Task RoundTrip(bool portable,MySqlTestDatabase? database=null)
    {
        await using var f=await Seed(database);var c=new Catalog();
        await SocketBoth(f,c);
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,c,c,new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var before=f.Assets;var request=Request(before,portable?(int)Voucher:-1);
        var frames=new List<WirePacket>();
        var ctx=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalEquipmentCraftModule.Routes().Single(r=>r.Key.Opcode==1722).Value;
        var body=new PacketWriter(16).U16(request.SourceSlot).U32(Source).U16(request.Slot).U32(Target).I32(request.PortableTemplateId).Bytes();
        async Task Send(ushort seq){frames.Clear();await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1722,seq,false,body,[]),ctx,default);}
        async Task Sql(string value){if(database is null){f.Sql(value);return;}await using var connection=await database.Factory.OpenAsync(default);using var cmd=connection.CreateCommand();cmd.CommandText=value;await cmd.ExecuteNonQueryAsync();}
        // Fail specifically while writing the recipient's replacement sockets.
        string guard=$"NEW.slot={request.Slot} AND hex(substr(NEW.raw119,61,9))='{Convert.ToHexString(SocketBytes(Item(before,Source)))}'";
        await Sql("CREATE TRIGGER fail_inheritance BEFORE UPDATE ON local_item_assets "+(database is null
            ?$"WHEN {guard} BEGIN SELECT RAISE(ABORT,'inheritance rollback'); END"
            :$"FOR EACH ROW BEGIN IF {guard} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='inheritance rollback'; END IF; END"));
        try{await Send(10);Check.Equal((byte)0,frames.Single().Body[0]);}finally{await Sql("DROP TRIGGER fail_inheritance");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        var lost=ctx with {SendAsync=(_,_)=>throw new IOException("injected post-commit send failure"),NativeRequestPosition=11,NativeRequestIsNew=true};
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1722,11,false,body,[]),lost,default));
        ctx=ctx with {NativeRequestPosition=11,NativeRequestIsNew=false};
        await Send(11);Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(1,1722)}),string.Join(',',frames.Select(p=>$"{p.Class}/{p.Opcode}/{Convert.ToHexString(p.Body)}")));
        Check.Bytes(LocalEquipmentInheritancePackets.Succeeded(request.SourceSlot,Source,request.Slot,Target),frames.Last().Body);
        byte[] n14=frames[0].Body;
        Check.Bytes(new byte[9],NativeBodyRow(n14,request.SourceSlot).AsSpan(60,9).ToArray());
        Check.Bytes(SocketBytes(Item(before,Source)),NativeBodyRow(n14,request.Slot).AsSpan(60,9).ToArray());
        Check.Equal((byte)2,NativeBodyRow(n14,request.Slot)[123]);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var committed=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)12,Item(committed,Target).Attributes.Reinforcement);Check.Equal((byte)0,Item(committed,Source).Attributes.Reinforcement);
        Check.True(Item(committed,Target).Attributes.Inherited);Check.Equal(Item(before,Source).InstanceId,Item(committed,Source).InstanceId);Check.Equal(Item(before,Target).InstanceId,Item(committed,Target).InstanceId);
        Check.Bytes(new byte[9],SocketBytes(Item(committed,Source)));
        Check.Bytes(SocketBytes(Item(before,Source)),SocketBytes(Item(committed,Target)));
        Check.Equal(portable?1u:2u,Item(committed,Voucher).Count);Check.Equal(portable?20u:18u,Item(committed,EquipmentCraftTests.Material).Count);
        await Send(11);Check.Equal((byte)1,frames.Last().Body[0]);ctx=ctx with {NativeRequestPosition=12,NativeRequestIsNew=false};await Send(12);Check.Equal((byte)0,frames.Single().Body[0]);
        Check.True(LocalItemRules.SameAssets(committed,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        // A stale request remains forbidden even when the target again contains transferable state.
        var reverse=request with {Sequence=13,SourceSlot=request.Slot,Slot=request.SourceSlot,TemplateId=Source,MaterialTemplateId=Target,NativeRequestPosition=13,NativeRequestIsNew=false};
        var denied=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(reverse)).Outcome!;Check.True(denied.Result is null);
        Check.True(LocalItemRules.SameAssets(committed,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.Reconnect(Guid.NewGuid());Check.True(LocalItemRules.SameAssets(committed with {Epoch=f.Assets.Epoch},f.Assets));
        if(database is not null)
        {
            var cold=await f.ColdMySqlStoreAsync();
            Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));
        }
        Check.Equal((byte)2,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(Item(f.Assets,Target)))[123]);
        var carried=Item(f.Assets,Target);
        var actor=LocalEquipmentPackets.ActorRow(new(14,Target,carried.Attributes.QualitySeed,carried.Attributes.Durability,carried.Raw119.ToArray()){Inherited=carried.Attributes.Inherited});
        Check.Bytes(SocketBytes(Item(before,Source)),actor.AsSpan(29,9).ToArray());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,before,committed,c,c,default);});
    }
    private static byte[] NativeBodyRow(byte[] body,ushort slot)
    {
        for(int offset=3;offset<body.Length;offset+=153)
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset))==slot)return body.AsSpan(offset,153).ToArray();
        throw new InvalidDataException("N14 omitted the changed equipment");
    }
    private static async Task SocketBoth(QuestCinematicTests.Fixture f,Catalog c)
    {
        var grants=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(c.Get(2749124)!,2,new(0,0)),new(c.Get(2520000)!,1,new(0,0)),new(c.Get(2520001)!,1,new(0,0))],new());
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var (id,emblem,socket) in new (uint,uint,byte)[]{(Source,2520000,0),(Target,2520001,1)})
        {
            ushort slot=Item(f.Assets,id).Slot;
            var opened=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,new(1,slot,0,Item(f.Assets,2749124).Slot),c,now);
            using(var w=await f.AssetsStore.PrepareEquipmentSocketAsync(f.Account,f.Assets,opened,default))
            {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
            var embedded=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,new(2,slot,0,[new(Item(f.Assets,emblem).Slot,0,socket)]),c,now);
            using(var w=await f.AssetsStore.PrepareEquipmentEmblemAsync(f.Account,f.Assets,embedded,default))
            {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        }
    }
}
