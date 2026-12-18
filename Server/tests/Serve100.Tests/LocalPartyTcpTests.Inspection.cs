using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    private static async Task NearbyInspection()
    {
        await using var f=await Fixture.Create(townState:0,townRoutes:new SharedTowns(),townArea:0);
        var a=await f.Open(1);var b=await f.Open(2);await Barriers(a,b);
        // Distinct durable subject facts make accidental requester projection fail.
        var original=b.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var character=original.Selected!;
        var weapon=new LocalItemAsset(Guid.NewGuid(),new(1001,LocalItemKind.Weapon,0,99,12,1,10,1,ushort.MaxValue,new('A',64)),
            1,1,12,new(12345,10),[..new byte[119]],[]);
        var changed=character with {Stats=new(character.Stats.Values.SetItem("hp_max",333).SetItem("mp_max",222)),
            Worn=[weapon],Revision=character.Revision+1};
        LocalAccountSnapshot prepared;
        using(var write=await f.Store.PrepareSaveAsync(original,original with {
            Selected=changed,Characters=original.Characters.Replace(character,changed)},false,default))
        {write.Commit();prepared=write.Proposed;}
        await b.Session.SubmitAsync(new PublishFixtureStates([prepared]));
        f.Characters[2]=f.Characters[2].Replace(f.Characters[2].Single(row=>row.Id==changed.Id),changed);
        Check.True(a.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Stats.Get("hp_max")!=changed.Stats.Get("hp_max"));
        await Inspect(a,b);await Inspect(b,a);
        foreach(var invalid in new[]{MenuRequest(a.Character),MenuRequest(ushort.MaxValue),MenuRequest(b.Character)[..7]})
        {
            var seq=await a.Send(10,invalid);
            Check.Bytes([0,0,0,15],(await a.Expect(1,10,seq)).Body);
        }
        var reserved=MenuRequest(b.Character);
        reserved[9]=1;
        var rejected=await a.Send(10,reserved);
        Check.Bytes([0,0,0,15],(await a.Expect(1,10,rejected)).Body);
        await Barriers(a,b);
        await Invite(a,b);await Answer(b,a,true);
        await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        await Inspect(a,b);await Inspect(b,a);
        var solo=await f.Open(3);await Barriers(a,b,solo);
        await Inspect(solo,b);await Inspect(b,solo);
        var move=new PacketWriter().U32(38).U8(1).U16(433).U16(311).U8(5).U32(38).U8(0).Raw(new byte[6]).Bytes();
        var moved=await solo.Send(36,move);
        await LocalEntryTests.ReadExpected(solo.Socket,0,23,moved);
        await LocalEntryTests.ReadExpected(solo.Socket,0,24,moved);
        var outOfArea=await a.Send(10,MenuRequest(solo.Character));
        Check.Bytes([0,0,0,15],(await a.Expect(1,10,outOfArea)).Body);
        await Barriers(a,b,solo);
        Check.True(a.Session.Snapshot.Active&&b.Session.Snapshot.Active);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));

        async Task Inspect(Peer viewer,Peer target)
        {
            Check.True(viewer.Character!=target.Character);
            Check.True(viewer.CanInteract(target.Character),"The native menu must remain enabled before choosing inspection");
            var requester=viewer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var subject=target.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            int writes=f.Store.Prepared;
            // Opening the menu and choosing inspection are separate client actions.
            ushort uid=target.Character;
            var seq=await viewer.Send(10,MenuRequest(uid));
            Check.Bytes([1],(await viewer.Expect(1,10,seq)).Body);
            ushort party=target.PartyId==0?ushort.MaxValue:target.PartyId;
            Check.Bytes([(byte)uid,(byte)(uid>>8),15,0,0,0,0,(byte)party,(byte)(party>>8)],
                (await viewer.Expect(0,7,0)).Body);
            await viewer.Send(8,[(byte)target.Character,(byte)(target.Character>>8),3]);
            var packet=await viewer.Expect(0,2,0,actor:false);
            Check.Equal((byte)3,packet.Body[0]);
            var actor=LocalEntryTests.WalkActor(packet.Body,3,channel:19);
            Check.Equal(target.Character,actor.Id);
            Check.Equal(checked((uint)subject.Selected!.Stats.Get("hp_max")),U32(actor.Stats,0));
            Check.Equal(checked((uint)subject.Selected.Stats.Get("mp_max")),U32(actor.Stats,4));
            Check.Equal(subject.Selected.Worn.Length,actor.Wear.Count);
            foreach(var row in subject.Selected.Worn)Check.Equal(row.Template.TemplateId,actor.Wear[checked((byte)row.Slot)]);
            // Drain both original send pumps: an unsolicited Mode3 sent to the
            // subject would be rejected by the ordinary actor observer here.
            await Barriers(viewer,target);
            Check.True(ReferenceEquals(requester,viewer.Session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(subject,target.Session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal(writes,f.Store.Prepared);
            Check.True(viewer.CanInteract(target.Character));
        }

        static byte[] MenuRequest(ushort uid)=>[(byte)uid,(byte)(uid>>8),15,0,0,0,0,0,0,0,0,0,0];
    }
}
