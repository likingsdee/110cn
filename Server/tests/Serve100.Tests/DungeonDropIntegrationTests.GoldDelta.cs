using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task GoldPickupDelta()
    {
        await using var f=await Fixture.Create(dropCatalog:new BurstGoldDrops(),acquisitionProjection:true);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GOLDDELTA",2);
        await SeedBurstProfile(f,id);
        // The rich fixture stores its seventy rows in personal cargo. Move one
        // before selection so recovery must preserve an ordinary inventory row.
        await using(var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true))
        {
            using var move=db.CreateCommand();
            move.CommandText="UPDATE local_item_assets SET location=0,slot=57 WHERE character_id=@id AND location=2 AND slot=0";
            move.Parameters.AddWithValue("@id",id);Check.Equal(1,await move.ExecuteNonQueryAsync(f.Token));
        }
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        await Kill(socket,Death(402,id),20,10);
        await LocalEntryTests.Send(socket,43,ItemPickup,21);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,21)).Body);
        var notice=(await LocalEntryTests.ReadExpected(socket,0,39,21)).Body;
        Check.Equal(55,notice.Length);Check.Equal(17U,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(7)));
        AssertGoldDelta((await LocalEntryTests.ReadExpected(socket,0,14,21)).Body,17);
        // A subsequent request proves there was no queued full replacement
        // after the delta. N13 resets the client's ordinary inventory objects.
        await Barrier(socket,22);
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==13&&t.Payload?.Sequence==21));
        Check.Equal(17L,f.Assets.Gold);Check.Equal(70,f.Assets.Items.Length);
        var committed=f.Assets;

        await LocalEntryTests.Send(socket,43,ItemPickup,23);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,23)).Body);
        AssertGoldDelta((await LocalEntryTests.ReadExpected(socket,0,14,23)).Body,17);
        var recovery=(await LocalEntryTests.ReadExpected(socket,0,13,23)).Body;
        Check.Equal((byte)0,recovery[0]);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(recovery.AsSpan(3)));
        Check.Equal(17U,BinaryPrimitives.ReadUInt32LittleEndian(recovery.AsSpan(11)));
        Check.Bytes(Core(57,1000,1,0),recovery.AsSpan(5+2*153,119).ToArray());
        await Barrier(socket,24);
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==39&&t.Payload?.Sequence==23));
        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(account,f.Token)));
    }

    private static void AssertGoldDelta(byte[] body,uint balance)
    {
        var expected=new byte[156];expected[1]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(9),balance);
        Check.Bytes(expected,body);
    }
}
