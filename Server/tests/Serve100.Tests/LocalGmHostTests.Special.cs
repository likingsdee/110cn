using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task SpecialItems()
    {
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),specialItems:LocalGmSpecialTests.Product);
        using var socket=await h.Connect();ushort sequence=90;
        foreach(uint id in new[]{LocalGmSpecialTests.Avatar,LocalGmSpecialTests.Pet,LocalGmSpecialTests.Artifact})
        {
            await Send(socket,$"//item {id}",sequence);await ReadSpecialProjection(socket,sequence,id);
            await h.Dispatched(sequence,"LocalGmGranted");sequence++;
        }
        Check.Equal(3,h.Owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(3,h.Store.PreparedWrites);Check.True(h.Sink.Traces.Where(t=>t.Outcome=="Sent").All(t=>t.Opcode!=176));
    }
    private static async Task ReadSpecialProjection(Socket socket,ushort sequence,uint granted)
    {
        // Existing ordinary absolute projections first; no invented GM success ACK.
        var ordinary=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)0,ordinary.Body[0]);
        await LocalEntryTests.ReadExpected(socket,0,14,sequence);await LocalEntryTests.ReadExpected(socket,0,53,sequence);
        CommerceIntegrationTests.AssertMileageSnapshot((await LocalEntryTests.ReadExpected(socket,0,413,sequence)).Body);
        var cargo=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)2,cargo.Body[0]);
        Check.Bytes([47,0,0],(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body);
        Check.Bytes([48,0,0],(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body);
        var avatar=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)1,avatar.Body[0]);
        if(granted==LocalGmSpecialTests.Avatar||granted==1000000)
        {Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(avatar.Body.AsSpan(3)));Check.Equal(granted,BinaryPrimitives.ReadUInt32LittleEndian(avatar.Body.AsSpan(7)));}
        var pets=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)7,pets.Body[0]);
        var details=await LocalEntryTests.ReadExpected(socket,0,105,sequence);
        if(granted==LocalGmSpecialTests.Pet||granted==100330962)
        {
            Check.Equal(granted,BinaryPrimitives.ReadUInt32LittleEndian(pets.Body.AsSpan(5)));
            uint serial=BinaryPrimitives.ReadUInt32LittleEndian(pets.Body.AsSpan(9));Check.True(serial!=0);
            Check.Equal((byte)1,details.Body[0]);Check.Equal(serial,BinaryPrimitives.ReadUInt32LittleEndian(details.Body.AsSpan(1)));
        }
        if(granted==LocalGmSpecialTests.Artifact||granted==400960001)
            Check.True(Enumerable.Range(0,BinaryPrimitives.ReadUInt16LittleEndian(pets.Body.AsSpan(1)))
                .Any(n=>BinaryPrimitives.ReadUInt32LittleEndian(pets.Body.AsSpan(3+153*n+2))==granted));
        await LocalEntryTests.ReadExpected(socket,0,14,sequence);
        var wornPet=await LocalEntryTests.ReadExpected(socket,0,14,sequence);
        Check.Equal(156,wornPet.Body.Length);Check.Bytes([3,1,0,26,0,255,255,255,255],wornPet.Body[..9]);
        await LocalEntryTests.ReadExpected(socket,0,14,sequence);
        await NoReply(socket);
    }
    private static async Task ActualSpecialItems()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),resources:resources,specialResources:true);
        using var socket=await h.Connect();ushort sequence=100;
        foreach(uint id in new uint[]{1000000,100330962,400960001})
        {
            Check.True(h.Items!.Get(id) is null);await Send(socket,$"//item {id}",sequence);
            await ReadSpecialProjection(socket,sequence,id);await h.Dispatched(sequence,"LocalGmGranted");sequence++;
        }
        var actual=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(3,actual.Selected!.Gameplay.SpecialAssets.Items.Length);Check.True(h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.IsEmpty);
        var cold=await ColdStore(h.Fixture,h.Carrying);
        var saved=await cold.ReadLocalEntryAsync(actual.OwnerGuid,actual.Epoch,default);
        Check.True(LocalItemRules.SameProfile(actual.Selected.Gameplay,saved.Selected!.Gameplay));
    }
}
