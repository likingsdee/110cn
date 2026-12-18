using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ActualBroadItems()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);items.PrepareGm(490701707);
        var catalog=items.Teleports;var teleport=catalog.Get(490701707);
        Check.True(teleport is not null,catalog.UnavailableReason??"Missing actual teleport definition");
        Check.Equal((byte)60,teleport!.Item.MinimumLevel);Check.Equal(10000U,teleport.CooldownMilliseconds);
        Check.True(teleport.Destinations.Contains(new LocalTownPoint(39,0,582,177,5)));
        var restoredItems=new LocalPvfItemTemplates(resources);restoredItems.Prepare([490701707]);
        Check.True(restoredItems.Teleports.Get(490701707) is {} restoredTeleport
            &&LocalItemRules.SameBoxSourceTemplate(teleport.Item,restoredTeleport.Item),"Owned item startup preparation must retain teleport eligibility");
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),resources:resources,specialResources:true,weight:1000000000);
        using var socket=await h.Connect();ushort sequence=110;bool hasFood=false,hasRune=false;
        foreach(var (id,count,special) in new (uint,uint,bool)[]{(490701707,111,false),(607,2,false),(3600,1,false),
            (10600191,2,true),(90000,2,false),(2050,2,false),(26001,1,false),(33900,1,false),(24,7,false),
            (106530427,1,true),(412580025,1,true),(53180,1,true),(100330962,1,true),(400960001,1,true),(39113,1,true)})
        {
            await Send(socket,$"//item {id} {count}",sequence);
            await h.Dispatched(sequence);
            Check.True(h.Sink.Traces.Any(t=>t.Opcode==176&&t.Payload?.Sequence==sequence&&t.Outcome=="LocalGmGranted"),
                $"GM {id}: "+string.Join(" | ",h.Sink.Traces.Where(t=>t.Opcode==176&&t.Payload?.Sequence==sequence).Select(t=>t.Outcome+": "+t.Detail)));
            var assets=h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var account=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var ordinary=LocalItemRules.All(assets).Where(r=>r.Template.TemplateId==id).OrderBy(r=>r.Slot).ToArray();
            if(!special&&ordinary.All(row=>row.Location==0))
            {
                var delta=(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body;
                Check.Equal(3+153*ordinary.Length,delta.Length);
                Check.Bytes(new PacketWriter().U8(0).U16((ushort)ordinary.Length).Bytes(),delta[..3]);
                for(int i=0;i<ordinary.Length;i++)
                {
                    int offset=3+153*i;
                    Check.Bytes(new PacketWriter().U16(ordinary[i].Slot).U32(id).Bytes(),delta[offset..(offset+6)]);
                }
            }
            else
            {
                foreach(ushort opcode in new ushort[]{13,14,53})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
                CommerceIntegrationTests.AssertMileageSnapshot((await LocalEntryTests.ReadExpected(socket,0,413,sequence)).Body);
                hasFood|=id==24;
                hasRune|=id==10600191;
                if(hasFood)
                {var pets=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)7,pets.Body[0]);}
                if(hasRune)
                {
                    var runeBag=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)46,runeBag.Body[0]);
                    await LocalEntryTests.ReadExpected(socket,0,14,sequence);
                }
                await LocalEntryTests.ReadExpected(socket,0,13,sequence);
                Check.Bytes([47,0,0],(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body);
                Check.Bytes([48,0,0],(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body);
                if(special)
                {
                    foreach(ushort opcode in new ushort[]{13,13,105,14,14,14})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
                    if(hasRune)
                    {
                        var runeBag=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)46,runeBag.Body[0]);
                        await LocalEntryTests.ReadExpected(socket,0,14,sequence);
                    }
                }
            }
            var details=account.Selected!.Gameplay.SpecialAssets.Items.Where(r=>r.Template.TemplateId==id).ToArray();
            if(id==10600191)
            {
                Check.Equal(0,ordinary.Length);
                Check.Equal(2,details.Length);
                Check.True(details.All(r=>r.Location==46&&r.Slot is >=80 and <=319&&r.Template.Kind==LocalSpecialItemKind.RuneStone));
            }
            Check.Equal((ulong)count,ordinary.Aggregate(0UL,(sum,row)=>sum+row.Count)+(ulong)details.Length);
            Check.True(ordinary.All(row=>row.InstanceId!=Guid.Empty&&row.Raw119.Length==119));
            Check.True(details.All(row=>row.InstanceId!=Guid.Empty&&LocalSpecialAssetsRules.DetailIdentity(row)!=Guid.Empty));
            if(id==106530427)Check.True(details.Single().Attributes.ExpiresAt>DateTimeOffset.UtcNow.AddDays(299).ToUnixTimeSeconds());
            if(id==412580025)Check.Equal((byte)2,details.Single().Template.InitialAvatarSocketCount);
            if(id==39113)
            {
                long? expiry=details.Single().Attributes.ExpiresAt;
                Check.True(expiry>DateTimeOffset.UtcNow.AddDays(6).ToUnixTimeSeconds()&&expiry<=DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds());
            }
            sequence++;
        }
        await NoReply(socket);
        var savedAccount=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await ColdStore(h.Fixture,h.Carrying);
        var restored=await cold.ReadLocalEntryAsync(savedAccount.OwnerGuid,savedAccount.Epoch,default);
        Check.True(LocalItemRules.SameProfile(savedAccount.Selected!.Gameplay,restored.Selected!.Gameplay));
        var savedAssets=h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(LocalItemRules.SameAssets(savedAssets,await cold.ReadAssetsAsync(restored,default)));
    }
}
