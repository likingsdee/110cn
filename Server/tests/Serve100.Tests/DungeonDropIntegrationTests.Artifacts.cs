using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private sealed class ArtifactSource : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,null,123456789,45){Artifact=new(63501,LocalSpecialItemKind.PetArtifact,27,45,1,ushort.MaxValue,new('A',64))}];
    }
    private static async Task ArtifactDrops()
    {
        await using var f=await Fixture.Create(dropCatalog:new ArtifactSource());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"ARTIFACT",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] notice=await Kill(socket,Death(402,id),20,10);
        Check.Equal(135,notice.Length);Check.Equal(63501U,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(10)));
        Check.Equal(123456789U,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(14)));
        Check.True(f.Character.Gameplay.SpecialAssets.Items.IsEmpty);
        async Task<byte[]> Pick(ushort sequence,bool replay)
        {
            await LocalEntryTests.Send(socket,43,ItemPickup,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,sequence)).Body);
            if(!replay)
            {
                var picked=(await LocalEntryTests.ReadExpected(socket,0,39,sequence)).Body;
                Check.Equal(19,picked.Length);Check.Equal((ushort)160,BinaryPrimitives.ReadUInt16LittleEndian(picked.AsSpan(16)));
            }
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body);
            var pet=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;
            Check.Equal((byte)7,pet[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(pet.AsSpan(1)));
            Check.Equal((ushort)160,BinaryPrimitives.ReadUInt16LittleEndian(pet.AsSpan(3)));
            Check.Equal(63501U,BinaryPrimitives.ReadUInt32LittleEndian(pet.AsSpan(5)));
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body[0]);
            return pet;
        }
        var first=await Pick(21,false);var item=f.Character.Gameplay.SpecialAssets.Items.Single();long revision=f.Character.Revision;
        Check.Bytes(first,await Pick(22,true));Check.Equal(revision,f.Character.Revision);
        Check.Equal(item.InstanceId,f.Character.Gameplay.SpecialAssets.Items.Single().InstanceId);
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==39&&t.Payload?.Sequence==22));
    }
}
