using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneEquipmentTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Rune bag legacy mixed pages repair atomically with complete identities rollback and cold recovery",LegacyBagRepair);
        yield return("Talisman equipment MySQL rollback replay stale owner and cold restoration preserve complete instance identity",Storage);
        yield return("Rune socket real TCP1651 and1652 MySQL rollback replay complete inventory and cold restoration",SocketTcp);
        yield return("Talisman removal TCP19 returns its socketed runes atomically and preserves the adjacent group",RemoveWithRunesTcp);
    }
    private static async Task<QuestCinematicTests.Fixture> Create(bool mysql=true)
    {
        var f=mysql?await QuestCinematicTests.Fixture.CreateMySql():await QuestCinematicTests.Fixture.Create("rune-equipment-tcp");
        try
        {
            LocalSpecialAssetGrant Grant(uint id,uint skill)
            {
                var row=Item(id:id,skill:skill);
                return new(row.Template,row.Attributes,row.Core153.SetItem(117,0).SetItem(118,0).SetItem(147,0))
                    {Rune=row.Rune! with {DetailId=Guid.Empty}};
            }
            var character=f.Account.Selected!;
            var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[Grant(100400002,9),Grant(100400003,10)]);
            await f.Save(character with {Level=100,Gameplay=profile with {Progression=profile.Progression with {GrowType=0x11}}});
            return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private sealed record BootOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RuneEquipmentBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        private readonly ICommandExecutor _inner=new LocalSpecialAssetsExecutor(f.AssetsStore,
            new LocalPotionExecutor(f.AssetsStore,new PotionTests.Catalog(),new FoundationExecutor()));
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"RuneEquipmentBoot"}
                ?ValueTask.FromResult(new CommandEffect("RuneEquipmentBoot",new BootOutcome(f.Account,f.Assets)))
                :_inner.ExecuteAsync(command,context,token);
    }
    private static void Sync(QuestCinematicTests.Fixture f,GameSession owner)
    {f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;}
    private static async Task<LocalSpecialAssetsOutcome> Run(GameSession owner,LocalAssetMove move)
        =>(LocalSpecialAssetsOutcome)(await owner.SubmitAsync(new LocalSpecialAssetsMoveCommand(move))).Outcome!;
    private static async Task Storage()
    {
        await using var f=await Create();await using var owner=new GameSession(8,new Bootstrap(f));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RuneEquipmentBoot"));
        var original=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==100400002);
        var request=Equip(original);var facts=await f.ReadFactsAsync();var revision=f.Assets.Revision;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_rune_wear BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rune wear rollback'");
        try
        {
            Check.Equal(LocalSpecialAssetsStatus.PersistenceFailure,(await Run(owner,request)).Result);
            Check.Equal(facts,await f.ReadFactsAsync());
            Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_rune_wear");}
        Check.Equal(LocalSpecialAssetsStatus.Moved,(await Run(owner,request)).Result);Sync(f,owner);
        Check.Equal(revision+1,f.Assets.Revision);SameAt(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),3,34);
        facts=await f.ReadFactsAsync();Check.Equal(LocalSpecialAssetsStatus.Replayed,(await Run(owner,request)).Result);Check.Equal(facts,await f.ReadFactsAsync());
        var second=f.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.Location==46);
        Check.Equal(LocalSpecialAssetsStatus.Moved,(await Run(owner,Equip(second,36) with {Sequence=2})).Result);Sync(f,owner);
        var snapshot=f.Account.Selected!.Gameplay.SpecialAssets;
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(snapshot,restored.Selected!.Gameplay.SpecialAssets));
        await f.Reconnect(Guid.NewGuid());Check.True(LocalSpecialAssetsRules.SameState(snapshot,f.Account.Selected!.Gameplay.SpecialAssets));
        facts=await f.ReadFactsAsync();Check.Equal(LocalSpecialAssetsStatus.LeaseLost,(await Run(owner,request with {Sequence=3})).Result);
        Check.Equal(facts,await f.ReadFactsAsync());
    }
    private static byte[] Body(LocalAssetMove move)
    {
        var bytes=new byte[28];bytes[0]=move.SourceList;BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1),move.SourceSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(3),move.SourceTemplate);BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(7),move.Count);
        bytes[11]=move.DestinationList;BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12),move.DestinationSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14),move.DestinationTemplate);BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(18),move.DestinationStack);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22),move.ActorIndex);bytes[26]=move.State0;bytes[27]=move.State1;return bytes;
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort opcode,ushort sequence)
    {
        var packet=await LocalEntryTests.Read(socket);Check.Equal(cls,packet.Class);Check.Equal(opcode,packet.Opcode);Check.Equal(sequence,packet.Sequence);return packet;
    }
    private static async Task Tcp()
    {
        await using var f=await Create(false);
        var potion=PotionTests.Template(10);
        var stocked=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(potion,2,DateTimeOffset.UtcNow));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,stocked,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        ushort potionSlot=f.Assets.Items.Single(row=>row.Template.TemplateId==10).Slot;
        await using var owner=new GameSession(8,new Bootstrap(f));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RuneEquipmentBoot"));
        var routes=LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([])).Concat(LocalPotionModule.Routes()).ToArray();var handler=routes.Single(x=>x.Key.Opcode==19).Value;
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        var original=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==100400002);
        var request=Equip(original);await LocalEntryTests.Send(socket,19,Body(request),1);await Success(1,Convert.FromHexString("012E000001000000032200"));Sync(f,owner);
        SameAt(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),3,34);
        var facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,19,Body(request),1);await Success(1,Convert.FromHexString("012E000001000000032200"));Check.Equal(facts,await f.ReadFactsAsync());
        await LocalEntryTests.Send(socket,19,Body(request with {SourceSlot=319}),2);
        Check.Bytes(Convert.FromHexString("0004002E0300000000"),(await Expected(socket,1,19,2)).Body);Check.Equal(facts,await f.ReadFactsAsync());
        var remove=new LocalAssetMove(3,3,34,original.Template.TemplateId,1,46,ushort.MaxValue,0,0,uint.MaxValue,0,0);
        await LocalEntryTests.Send(socket,19,Body(remove),3);await Success(3,Convert.FromHexString("01032200010000002E0000"));Sync(f,owner);
        SameAt(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),46,0);
        // A send error occurs after COMMIT; retry projects the same committed instance.
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,4,Body(request)),TransportKind.Game,PacketDirection.ClientToServer);
        var failed=new RouteContext(owner,(_,_)=>throw new IOException("synthetic talisman send failure"),(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,failed,default));Sync(f,owner);
        SameAt(original,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),3,34);
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,19,Body(request),4);await Success(4,Convert.FromHexString("012E000001000000032200"));Check.Equal(facts,await f.ReadFactsAsync());
        var use=new PacketWriter(15).U16(potionSlot).U8(0).U32(1).U32(10).U32(0).Bytes();
        await LocalEntryTests.Send(socket,44,use,5);
        Check.Bytes(LocalPotionPackets.Accepted(LocalPotionPackets.Read(use)),(await Expected(socket,1,44,5)).Body);
        Check.Equal((byte)0,(await Expected(socket,0,14,5)).Body[0]);
        Sync(f,owner);Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==10).Count);
        await server.StopAsync();Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);

        async Task Success(ushort sequence,byte[] ack)
        {
            Check.Bytes(ack,(await Expected(socket,1,19,sequence)).Body);
            Check.True((await Expected(socket,0,2,sequence)).Body.Length>0);
            Check.Equal((byte)46,(await Expected(socket,0,13,sequence)).Body[0]);
            var worn=(await Expected(socket,0,14,sequence)).Body;Check.Equal(462,worn.Length);Check.Equal((ushort)34,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(3)));
        }
    }
    private static async Task RemoveWithRunesTcp()
    {
        await using var f = await Create();
        var character = f.Account.Selected!;
        var talismans = character.Gameplay.SpecialAssets.Items.OrderBy(r => r.Slot).ToArray();
        var profile = LocalSpecialMoveRules.Plan(f.Account, character.Gameplay, Equip(talismans[0])).Next;
        profile = LocalSpecialMoveRules.Plan(f.Account, profile, Equip(talismans[1], 35)).Next;
        var grants = Enumerable.Range(0, 4).Select(i =>
        {
            var template = Stone(id: (uint)(10605201 + i), camp: (byte)(1 + i)).Template;
            var product = new LocalGiftSpecialProduct(template, ImmutableDictionary<byte, ushort>.Empty, 0, 0, 1);
            return LocalGiftSpecialRewards.Create(product, 0, DateTimeOffset.UtcNow);
        }).ToImmutableArray();
        await f.Save(character with { Gameplay = LocalSpecialAssetsRules.PlanGrant(profile, grants) });
        await using var owner = new GameSession(8, new Bootstrap(f));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("RuneEquipmentBoot"));
        var stones = f.Account.Selected!.Gameplay.SpecialAssets.Items.Where(r => r.RuneStone is not null).OrderBy(r => r.Slot).ToArray();
        ushort[] sockets = [320, 322, 323];
        for (int i = 0; i < sockets.Length; i++)
        {
            var stone = stones[i + 1];
            var result = await owner.SubmitAsync(new LocalRuneEquipCommand((ushort)(i + 1), sockets[i], stone.Slot, stone.Template.TemplateId));
            Check.Equal(LocalSpecialAssetsStatus.Moved, ((LocalSpecialAssetsOutcome)result.Outcome!).Result);
        }
        Sync(f, owner);
        var routes = LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([]));
        await using var server = new TcpServer(new() { ChannelPort = 0, GamePort = 0 }, new RouteRegistry(routes),
            new MemorySink(), NullLogger.Instance, () => owner);
        await server.StartAsync();
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await socket.ConnectAsync(IPAddress.Loopback, server.GamePort, timeout.Token);
        var remove = new LocalAssetMove(4, 3, 34, talismans[0].Template.TemplateId, 1, 46, ushort.MaxValue, 0, 0, uint.MaxValue, 0, 0);
        string facts = await f.ReadFactsAsync();
        long revision = f.Assets.Revision;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_detach_group BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic group rollback'");
        try
        {
            await LocalEntryTests.Send(socket, 19, Body(remove), 4);
            Check.Bytes(Convert.FromHexString("000400032E00000000"), (await Expected(socket, 1, 19, 4)).Body);
            Check.Equal(facts, await f.ReadFactsAsync());
        }
        finally { await f.ExecuteMySqlAsync("DROP TRIGGER fail_detach_group"); }

        await RemoveAndCheckProjection();
        Sync(f, owner);
        Check.Equal(revision + 1, f.Assets.Revision);
        var expected = f.Account.Selected!.Gameplay.SpecialAssets;
        for (int i = 0; i < stones.Length; i++)
            SameAt(stones[i], expected.Items.Single(r => r.InstanceId == stones[i].InstanceId), 46, i == 3 ? (ushort)323 : stones[i].Slot);
        SameAt(talismans[0], expected.Items.Single(r => r.InstanceId == talismans[0].InstanceId), 46, 0);
        SameAt(talismans[1], expected.Items.Single(r => r.InstanceId == talismans[1].InstanceId), 3, 35);
        facts = await f.ReadFactsAsync();
        await RemoveAndCheckProjection();
        Check.Equal(facts, await f.ReadFactsAsync());
        var cold = await f.ColdMySqlStoreAsync();
        var restored = await cold.ReadLocalEntryAsync(f.Account.OwnerGuid, f.Account.Epoch, default);
        Check.True(LocalSpecialAssetsRules.SameState(expected, restored.Selected!.Gameplay.SpecialAssets));
        await server.StopAsync();

        async Task RemoveAndCheckProjection()
        {
            await LocalEntryTests.Send(socket, 19, Body(remove), 4);
            Check.Bytes(Convert.FromHexString("01032200010000002E0000"), (await Expected(socket, 1, 19, 4)).Body);
            await Expected(socket, 0, 2, 4);
            var bag = (await Expected(socket, 0, 13, 4)).Body;
            Check.Equal((byte)46, bag[0]);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1));
            Check.Equal(5, count);
            var slots = Enumerable.Range(0, count).ToDictionary(
                i => BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3 + 153 * i)),
                i => BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5 + 153 * i)));
            Check.True(slots.Keys.Order().SequenceEqual(new ushort[] {0,80,81,82,323}));
            Check.Equal(talismans[0].Template.TemplateId, slots[0]);
            for (int i = 0; i < count; i++)
            {
                ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3 + 153 * i));
                Check.Equal(slot == 0 ? talismans[0].Attributes.QualitySeed : 1u,
                    BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(9 + 153 * i)));
            }
            for (int i = 0; i < stones.Length; i++)
                Check.Equal(stones[i].Template.TemplateId, slots[i == 3 ? (ushort)323 : stones[i].Slot]);
            var worn = (await Expected(socket, 0, 14, 4)).Body;
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5)));
            Check.Equal(talismans[1].Template.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(158)));
        }
    }
    private static async Task SocketTcp()
    {
        await using var f=await Create();var character=f.Account.Selected!;
        var talisman=character.Gameplay.SpecialAssets.Items.First();
        var worn=LocalSpecialMoveRules.Plan(f.Account,character.Gameplay,Equip(talisman)).Next;
        var template=Stone().Template;var product=new LocalGiftSpecialProduct(template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
        var granted=LocalSpecialAssetsRules.PlanGrant(worn,[LocalGiftSpecialRewards.Create(product,0,DateTimeOffset.UtcNow)]);
        await f.Save(character with {Gameplay=granted});
        await using var owner=new GameSession(8,new Bootstrap(f));await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("RuneEquipmentBoot"));
        var routes=LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([])).ToArray();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        var original=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.RuneStone is not null);
        byte[] equip=new byte[8];BinaryPrimitives.WriteUInt16LittleEndian(equip,320);
        BinaryPrimitives.WriteUInt16LittleEndian(equip.AsSpan(2),original.Slot);BinaryPrimitives.WriteUInt32LittleEndian(equip.AsSpan(4),original.Template.TemplateId);
        string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_rune_socket BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rune socket rollback'");
        try
        {
            await LocalEntryTests.Send(socket,1651,equip,1);Check.Bytes([0,0,0],(await Expected(socket,1,1651,1)).Body);
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_rune_socket");}
        await LocalEntryTests.Send(socket,1651,equip,2);await Success(1651,2,Convert.FromHexString("01400100000000"));Sync(f,owner);
        SameAt(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.RuneStone is not null),46,320);
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,1651,equip,2);await Success(1651,2,Convert.FromHexString("01400100000000"));
        Check.Equal(facts,await f.ReadFactsAsync());
        await LocalEntryTests.Send(socket,1651,new byte[8],3);Check.Bytes([0,0,0],(await Expected(socket,1,1651,3)).Body);
        Check.Equal(facts,await f.ReadFactsAsync());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,restored.Selected!.Gameplay.SpecialAssets));
        var restoredBag=LocalSpecialAssetsModule.RuneBagPacket(restored.Selected);
        Check.True(Enumerable.Range(0,BinaryPrimitives.ReadUInt16LittleEndian(restoredBag.AsSpan(1)))
            .Any(n=>BinaryPrimitives.ReadUInt16LittleEndian(restoredBag.AsSpan(3+n*153))==320));
        await LocalEntryTests.Send(socket,1652,Convert.FromHexString("4001"),4);await Success(1652,4,Convert.FromHexString("014001"));Sync(f,owner);
        SameAt(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.RuneStone is not null),46,80);
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,1652,Convert.FromHexString("4001"),4);
        await Success(1652,4,Convert.FromHexString("014001"));Check.Equal(facts,await f.ReadFactsAsync());
        BinaryPrimitives.WriteUInt16LittleEndian(equip.AsSpan(2),80);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1651,5,equip),TransportKind.Game,PacketDirection.ClientToServer);
        var handler=routes.Single(x=>x.Key.Opcode==1651).Value;
        var failed=new RouteContext(owner,(_,_)=>throw new IOException("synthetic rune socket send failure"),(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,failed,default));Sync(f,owner);
        SameAt(original,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.RuneStone is not null),46,320);
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,1651,equip,5);await Success(1651,5,Convert.FromHexString("01400100000000"));
        Check.Equal(facts,await f.ReadFactsAsync());
        await server.StopAsync();Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
        await f.Reconnect(Guid.NewGuid());SameAt(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.RuneStone is not null),46,320);

        async Task Success(ushort opcode,ushort sequence,byte[] ack)
        {
            var bag=(await Expected(socket,0,13,sequence)).Body;Check.Equal((byte)46,bag[0]);
            int count=BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1));
            Check.Equal(2,count);
            int runeOffset=3+153*Enumerable.Range(0,count).Single(i=>
                BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+153*i))==original.Template.TemplateId);
            Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(runeOffset+6)));
            Check.Equal(opcode==1652?(ushort)80:(ushort)320,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(runeOffset)));
            Check.Equal(462,(await Expected(socket,0,14,sequence)).Body.Length);Check.Bytes(ack,(await Expected(socket,1,opcode,sequence)).Body);
        }
    }
}
