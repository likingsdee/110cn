using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    private static async Task NearbyRuneIsolation()
    {
        await using var f=await Fixture.Create(townState:0);
        var a=await f.Open(1);
        await Seed(a,1,100400002);
        int start=f.Sink.Traces.Count;
        // Entering beside an already equipped player must not receive that
        // player's identity-less N13/list46 or N14/worn inventory updates.
        var b=await f.Open(2);
        await Seed(b,2,100400003);
        await Barriers(a,b);
        var beforeA=a.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var beforeB=b.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        int writes=f.Store.Prepared;
        await Inspect(a,b);
        await Inspect(b,a);
        await Invite(a,b);
        await Answer(b,a,true);
        await Rosters(1,0,[(0,a),(1,b)],a,b);
        await Barriers(a,b);
        await Inspect(a,b);
        await Inspect(b,a);
        Check.True(f.Sink.Traces.Skip(start).All(t=>t.Outcome!="Sent"||t.Class!=0||t.Opcode is not (13 or 14)),
            "Foreign actor projection included receiver-scoped inventory packets");
        Check.True(ReferenceEquals(beforeA,a.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(ReferenceEquals(beforeB,b.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(writes,f.Store.Prepared);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));

        async Task Seed(Peer peer,int accountNumber,uint template)
        {
            var account=peer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var character=account.Selected!;
            var worn=RuneEquipmentTests.Item(id:template) with {Location=3,Slot=34};
            var bag=RuneEquipmentTests.Item(slot:7,id:template+10,skill:10);
            var changed=character with {Gameplay=character.Gameplay with {SpecialAssets=new([worn,bag])},Revision=character.Revision+1};
            LocalAccountSnapshot saved;
            using(var write=await f.Store.PrepareSaveAsync(account,account with
                {Selected=changed,Characters=account.Characters.Replace(character,changed)},false,default))
            {write.Commit();saved=write.Proposed;}
            await peer.Session.SubmitAsync(new PublishFixtureStates([saved]));
            f.Characters[accountNumber]=saved.Characters;
            // Self inventory projection remains available and contains this
            // owner's committed rows; only peer broadcasts must exclude it.
            var refresh=LocalSpecialAssetsModule.RuneRefresh(changed);
            Check.Equal(2,refresh.Length);
            Check.Equal((byte)46,refresh[0].Body[0]);
            Check.Equal(template+10,U32(refresh[0].Body,5));
            Check.Equal(template,U32(refresh[1].Body,5));
        }

        async Task Inspect(Peer viewer,Peer subject)
        {
            await viewer.Send(8,[(byte)subject.Character,(byte)(subject.Character>>8),3]);
            var frame=await viewer.Expect(0,2,0,actor:false);
            var actor=LocalEntryTests.WalkActor(frame.Body,3,channel:19);
            Check.Equal(subject.Character,actor.Id);
            uint expected=subject.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items
                .Single(row=>row.Location==3&&row.Slot==34).Template.TemplateId;
            Check.Equal(expected,actor.Wear[34]);
            await Barriers(viewer,subject);
        }
    }
}
