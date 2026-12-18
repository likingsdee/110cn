using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task SummonDeathTcp(bool loseCommit=false)
    {
        var template=PotionTests.Template(8008);var potions=new LocalPvfPotionCatalog();
        Check.True(potions.Prepare(template,NativeApcPotionTests.ResourceText));
        await using var f=await Fixture.Create(potions:potions);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SUMMONTCP",2);
        // Independent fixture seed before selection loads inventory into the owner.
        await using(var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true))
        await using(var transaction=await db.BeginTransactionAsync(f.Token))
        {
            await InsertFixtureItem(db,transaction,id,template,0,65,new byte[119],f.Token);
            await transaction.CommitAsync(f.Token);
        }
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] report=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(report,402);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(4),ushort.MaxValue);report[30]=1;
        Convert.FromHexString("11F1180055000000000000000100").CopyTo(report,31);
        await LocalEntryTests.Send(socket,39,report,11);
        Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,11)).Body);
        var owner=f.Owner;var before=f.Account;
        f.Faults.LoseNextCommit=loseCommit;
        await LocalEntryTests.Send(socket,44,Convert.FromHexString("410000796C0000481F000000000000"),12);
        if(loseCommit)
        {
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
                catch(SocketException){Check.True(true);}
            }
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.True(ReferenceEquals(f.Faults.Error,owner.UncertainCommit!.Cause));Check.True(!owner.Snapshot.Active);
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>()!);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.NativeSummon is null);
            Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Opcode==44&&t.Payload?.Sequence==12));
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,30);await SelectTown(f,reconnect,id,31);
            Check.True(f.Assets.Items.IsEmpty);Check.Equal(1,f.Assets.Receipts.Count);Check.True(f.Run.NativeSummon is null);
            var reopened=await f.ColdStoreAsync();var idleAccount=f.Account;var idleAssets=f.Assets;
            await LocalEntryTests.Send(reconnect,39,report,34);await Barrier(reconnect,35);
            Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.Equal(idleAccount,f.Account);
            Check.True(LocalItemRules.SameAssets(idleAssets,await reopened.ReadAssetsAsync(idleAccount,f.Token)));

            // The Ready dungeon returns an explicit denial for an unbound summon actor.
            await Enter(f,reconnect,id,40,atEntrance:true);
            var readyAccount=f.Account;var readyAssets=f.Assets;
            await LocalEntryTests.Send(reconnect,39,report,50);
            Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(reconnect,1,39,50)).Body);
            await Barrier(reconnect,51);
            Check.True(f.Run.DeadActors.IsEmpty&&f.Run.GroundDrops.IsEmpty&&f.Run.NativeSummon is null);
            Check.Equal(0,f.Drops.Calls);Check.Equal(readyAccount,f.Account);
            Check.True(LocalItemRules.SameAssets(readyAssets,await reopened.ReadAssetsAsync(readyAccount,f.Token)));
            return;
        }
        Check.Bytes(Convert.FromHexString("01410000796C0000481F0000"),(await LocalEntryTests.ReadExpected(socket,1,44,12)).Body);
        Check.ConsumableSlot((await LocalEntryTests.ReadExpected(socket,0,14,12)).Body,65,8008,0);
        Check.True(f.Run.NativeSummon is {Actor:0});Check.True(f.Assets.Items.IsEmpty);Check.Equal(1,f.Assets.Receipts.Count);
        byte[] notice=await Kill(socket,report,13,10);AssertGroundNotice(notice,402,id,0x01920001,1,ItemReward);
        Check.Equal((ushort)24,f.Run.NativeSummon!.Actor);Check.Equal(2,f.Assets.Receipts.Count);
        long revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,report,14);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,14)).Body);
        await Barrier(socket,15);Check.Equal(revision,f.Character.Revision);Check.Equal(1,f.Drops.Calls);
        BinaryPrimitives.WriteUInt32LittleEndian(report,403);report[33]=25;
        await LocalEntryTests.Send(socket,39,report,16);
        Check.Bytes([0,0x93,1],(await LocalEntryTests.ReadExpected(socket,1,39,16)).Body);
        report[33]=24;notice=await Kill(socket,report,17,20);AssertGroundNotice(notice,403,id,0x01930001,2,GoldReward);
        Check.True(f.Run.ClearedRooms.Contains((0,0)));Check.Equal(2,f.Drops.Calls);
    }
}
