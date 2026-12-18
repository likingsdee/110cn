using System.Buffers.Binary;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    internal static async Task RosterLayoutTcp()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();Guid databaseId;
        await using(var f=await Fixture.Create(database))
        {
            databaseId=f.DatabaseId;using var client=await Open(f);await List(client);
            for(int n=0;n<4;n++)await Create(client,"SORT"+(char)('A'+n),(ushort)(2+n),(byte)(n+1),"SORTA");
            await Send(client,295,Convert.FromHexString("000100030000000001000000"),20);
            await Send(client,295,Convert.FromHexString("000000010000000102000000"),21);
            await Send(client,295,Convert.FromHexString("000000030000000101000000"),22);
            await Send(client,4,[1,0],23);
            Check.Bytes([1],(await ReadExpected(client,1,295,20)).Body);
            Check.Bytes([1],(await ReadExpected(client,1,295,21)).Body);
            Check.Bytes([0,0,0],(await ReadExpected(client,1,295,22)).Body);
            var selected=await ReadExpected(client,1,4,23);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));
            await ReadExpected(client,0,1378,23);
            await Send(client,7,[],24);await ReadExpected(client,1,7,24);
            AssertLayoutRoster((await ReadExpected(client,0,2,24)).Body);
        }
        await using var restarted=await Fixture.Create(database,restartDatabaseId:databaseId);
        using var reconnect=await Open(restarted);AssertLayoutRoster((await List(reconnect)).Body);
        await Send(reconnect,4,[0,0],30);
        var cold=await ReadExpected(reconnect,1,4,30);Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(cold.Body.AsSpan(9)));
        await ReadExpected(reconnect,0,1378,30);
    }
    private static void AssertLayoutRoster(byte[] body)
    {
        Check.Equal((byte)2,body[0]);Check.Equal((byte)4,body[1]);int at=15;
        string[] names=["SORTD","SORTC","SORTA","SORTB"];byte[] showcase=[0,0,1,2];
        for(int index=0;index<4;index++)
        {
            Check.Equal((ushort)index,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at)));at+=2;
            int length=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)));at+=4;
            Check.Equal(names[index],ActorText().GetString(body.AsSpan(at,length)));at+=length+7;
            int worn=body[at++];at+=19*worn;
            Check.Equal(showcase[index],body[at+65]);at+=68;
        }
        Check.Equal(body.Length-10,at);
    }
}
