using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task EquipmentRoomTcp()
    {
        foreach(ushort slot in new ushort[]{12,21})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
            // Empty adjacent rooms isolate equipment projection from monster/clear qualification.
            var start=new LocalDungeonRoom(0,0,901,[]);var next=new LocalDungeonRoom(1,0,902,[]);
            await using var f=await Seed("equipment-room-"+slot,room:start,owner:owner.Id,token:deadline.Token);
            f.Run=f.Run with {Definition=f.Run.Definition! with {Rooms=[start,next],BossX=1,BossY=0}};
            var template=new LocalItemTemplate(408030089,slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,
                9,64,slot,1,45,1,1,new string('A',64))
                {WornSlotIsNative=slot!=12,WeaponQualification=LocalWeaponQualification.None};
            await SaveAssets(f,LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                new LocalAssetGrant(template,1,new(123,45)),new LocalAssetGrant(template,1,new(456,44))));
            var initial=f.Account.Selected!.Gameplay.Progression;
            bootstrap.Fixture=f;
            bootstrap.Inner=new LocalAssetsExecutor(f.Store,new LocalDungeonExecutor(f.Store,new ExitTowns(),
                new ExitCatalog(f.Run.Definition!),new FoundationExecutor(),f.Store));
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
            await using var running=server=new TcpServer(new(){ChannelPort=0,GamePort=0},
                RouteRegistry.Foundation(LocalAssetsModule.Routes(entry.Routes()),false),new MemorySink(),NullLogger.Instance,()=>owner);
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var registration=deadline.Token.Register(client.Dispose);
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            var equip=ClearedEquipMove(slot);
            await Equip(equip,1);await Move(1,2);
            await Equip(equip with {SourceSlot=10,DestinationTemplate=template.TemplateId},4);await Move(0,5);
            var unequip=equip with {SourceList=3,SourceSlot=slot,DestinationList=0,DestinationSlot=9};
            await Equip(unequip,7);await Equip(unequip,7);await Move(1,8);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            // Seed uses an old fatigue day; the first new room resets the day then charges one.
            Check.Equal((ushort)(initial.FatigueLimit-1),account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(initial.Hp,account.Selected.Gameplay.Progression.Hp);
            Check.Equal(initial.Mp,account.Selected.Gameplay.Progression.Mp);
            Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,
                await f.Store.ReadAssetsAsync(account,deadline.Token)));
            Check.Equal(f.Run.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);

            async Task Equip(LocalAssetMove move,ushort sequence)
            {
                var before=owner.Snapshot.Get<LocalDungeonState>()!;
                var body=new PacketWriter(28).U8(move.SourceList).U16(move.SourceSlot).U32(move.SourceTemplate).U32(move.Count)
                    .U8(move.DestinationList).U16(move.DestinationSlot).U32(move.DestinationTemplate).U32(move.DestinationStack)
                    .U32(move.ActorIndex).U8(move.State0).U8(move.State1).Bytes();
                await LocalEntryTests.Send(client,19,body,sequence);
                Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(client,1,19,sequence)).Body[0]);
                await LocalEntryTests.ReadExpected(client,0,13,sequence);await LocalEntryTests.ReadExpected(client,0,14,sequence);
                Check.Equal(before,owner.Snapshot.Get<LocalDungeonState>()!);
            }
            async Task Move(byte x,ushort sequence)
            {
                // Reading this ACK proves the previous equip/replay left no N2 actor rebuild queued.
                var body=new byte[100];body[0]=x;
                await LocalEntryTests.Send(client,45,body,sequence);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
                var map=await LocalEntryTests.ReadExpected(client,0,29,sequence);Check.Equal(x,map.Body[0]);
                await LocalEntryTests.ReadExpected(client,0,36,sequence);
                Check.Equal(LocalDungeonPhase.Loading,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                sequence++;
                await LocalEntryTests.Send(client,37,new byte[8],sequence);
                await LocalEntryTests.ReadExpected(client,1,37,sequence);
                foreach(ushort opcode in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(client,0,opcode,sequence);
                Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
        }
    }
}
