using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Actual loopback TCP, standard lifecycle/owner and native-shaped complete
// requests. Resource data is synthetic; these tests do not observe client UI.
internal static class FateHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases() => [];

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate real TCP event bootstrap NPC entry layered map collection five-phase mail and NPC0 return",Flow);
        yield return("Fate real TCP native NPC entry refuses missing8884 and ordinary aux cannot reward outside an activity",EntryQuestGate);
        yield return("Fate real TCP Obes return sentinel21 and24 persists the frozen Seria point and exact replay",NpcSentinelReturn);
        yield return("Fate real TCP Obes explicit return21 and24 validates position preserves refusals replay and reconnect",NpcExplicitReturn);
        yield return("Fate real TCP committed result ACK send failure preserves exact mail UIDs and daily claims after reconnect",SendFailure);
        yield return("Fate real TCP native9/reference16 empty consumption retains business-refused connections without asset changes",EmptyConsumption);
        yield return("Fate real TCP native faction12 returns scoped acknowledgements and retains the connection and durable facts",Faction);
        yield return("Fate real TCP ability report then native node19 keeps the socket and retries without duplicate points",AbilityAndNativeNode);
        yield return("Fate real TCP refused nodes and stale pickups retain the run through real MySQL rollback and retry",GameplayBusinessRefusals);
        yield return("Fate real TCP collection slot7 uses object pickup39 and recovers the committed UID after reconnect",CollectionPickupNotice);
        yield return("Fate real TCP loading death and abandonment refusals preserve the run through MySQL rollback",SceneReportRefusals);
        yield return("Fate real TCP committed abandonment ACK failure reconnects to the same reward facts",AbandonSendFailure);
        yield return("Fate real TCP native camp shop pickup and death result preserve rewards through return",NativeDeathFlow);
        yield return("Fate box real TCP native6/8 ACK160 complete bag/common45 rejection replay and reconnect",StageBoxes);
        yield return("Fate box real TCP lost committed ACK reloads exact shared material UID without a second reward",StageBoxSendFailure);
    }
    private static readonly DateTimeOffset Now=new(2026,10,13,5,0,0,TimeSpan.Zero);
    private static LocalFateDefinition BoxDefinition()
    {
        var source=new LocalItemTemplate(499,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64));
        var material=source with {TemplateId=498,StackLimit=1000,AccountCommonInventory=true};
        return FateRulesTests.Definition() with {StageBoxes=ImmutableDictionary<uint,LocalFateBoxRule>.Empty.Add(499,new(source,material,10,1))};
    }
    internal static async Task SharedDungeonRefusals(bool openBox)
    {
        var definition=BoxDefinition();var catalog=new Catalog(definition);
        await using var party=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2,
            decorate:(_,inner)=>new LocalPartyDungeonGuardExecutor(inner));
        var member=party.Players[1];var account=member.Account;
        var inventory=LocalAssetMutations.PlanChange(account,party.Store.Accounts[account.Account].Assets,[],
            [new(definition.StageBoxes[499].Source,1,new(0,0))],new());
        inventory=inventory with {Items=[inventory.Items.Single() with {InstanceId=Guid.NewGuid()}]};
        party.Store.Accounts[account.Account]=new(account,inventory);
        await member.Publish(inventory);
        Check.True((await party.Enter()).Accepted);await party.Load();
        var before=member.Session.Snapshot.Modules;int commits=party.Store.Commits;
        var routes=LocalFateBoxModule.Routes(LocalFateModule.Routes(LocalCommerceModule.Routes(),catalog),catalog);
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),sink,NullLogger.Instance,()=>member.Session);
        await server.StartAsync();
        using var socket=await BlackExileHostTests.Connect(server.GamePort);
        if(openBox)
        {
            ushort slot=inventory.Items.Single().Slot;
            await LocalEntryTests.Send(socket,160,new PacketWriter().U16(slot).U32(1).Bytes(),1);
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,160,1)).Body);
        }
        else
        {
            await LocalEntryTests.Send(socket,18,Convert.FromHexString("040000001000200000"),1);
            Check.Bytes(Convert.FromHexString("0000000400000008001800"),(await LocalEntryTests.ReadExpected(socket,1,18,1)).Body);
            await LocalEntryTests.Send(socket,18,Convert.FromHexString("00000000010000000000000000000000"),2);
            Check.Bytes(Convert.FromHexString("0000000400000008001800"),(await LocalEntryTests.ReadExpected(socket,1,18,2)).Body);
            await LocalEntryTests.Send(socket,1896,new byte[12],3);
        }
        // Authorization must still be refused on this socket, with no unsolicited activity projection.
        await LocalEntryTests.Send(socket,1918,[],4);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1918,4)).Body);
        Check.Equal(0,sink.Count("RejectedProtocol"));Check.Equal(commits,party.Store.Commits);
        Check.True(before!.SequenceEqual(member.Session.Snapshot.Modules!));
    }
    private static async Task StageBoxes()
    {
        var definition=BoxDefinition();await using var fixture=await Network.Create(definition,seedGrants:[new(definition.StageBoxes[499].Source,4,new(0,0))]);
        Guid uid;long revision;
        using(var socket=await fixture.Open())
        {
            var initial=await fixture.EnterTown(socket,10);Check.Bytes([45,0,0],initial.Single(p=>p.Opcode==13 && p.Body[0]==45).Body);
            // The first granted box occupies quick slot3 in the seeded role.
            byte[] body=Convert.FromHexString("030001000000");
            async Task ReadOpened(ushort seq,uint remaining,uint material)
            {
                // Independent literal: mode0, one account-bound display row0/5.
                Check.Bytes(Convert.FromHexString("0100F3010000030001000000000000000100F20100000A0000000005"),
                    (await LocalEntryTests.ReadExpected(socket,1,160,seq)).Body);
                var bag=await LocalEntryTests.ReadExpected(socket,0,13,seq);Check.Equal((byte)0,bag.Body[0]);
                var source=bag.Body[(5+2*153)..];
                Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(source));
                Check.Equal(499U,BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(2)));
                Check.Equal(remaining,BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(6)));
                var common=await LocalEntryTests.ReadExpected(socket,0,13,seq);Check.Equal(156,common.Body.Length);
                Check.Equal((byte)45,common.Body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(common.Body.AsSpan(1)));
                Check.Equal(498U,BinaryPrimitives.ReadUInt32LittleEndian(common.Body.AsSpan(5)));
                Check.Equal(material,BinaryPrimitives.ReadUInt32LittleEndian(common.Body.AsSpan(9)));
            }
            await LocalEntryTests.Send(socket,160,body,30);await ReadOpened(30,3,10);
            revision=fixture.Character.Revision;uid=fixture.Assets.Items.Single(row=>row.Location==45).InstanceId;
            await LocalEntryTests.Send(socket,160,body,30);await ReadOpened(30,3,10);Check.Equal(revision,fixture.Character.Revision);
            await LocalEntryTests.Send(socket,160,Convert.FromHexString("030002000000"),30);
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,160,30)).Body);Check.Equal(revision,fixture.Character.Revision);
            await LocalEntryTests.Send(socket,160,Convert.FromHexString("0300010000000000"),31);await ReadOpened(31,2,20);
            Check.Equal(uid,fixture.Assets.Items.Single(row=>row.Location==45).InstanceId);
            await LocalEntryTests.Send(socket,160,Convert.FromHexString("FFFF01000000"),32);
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,160,32)).Body);
            await LocalEntryTests.ReadExpected(socket,0,488,32);
            await LocalEntryTests.Send(socket,1715,new byte[17],33);await LocalEntryTests.ReadExpected(socket,1,1715,33);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using var replacement=await fixture.Open();var projected=await fixture.EnterTown(replacement,40);
        var materialRow=fixture.Assets.Items.Single(row=>row.Location==45);Check.Equal(uid,materialRow.InstanceId);Check.Equal(20U,materialRow.Count);
        Check.Equal(20U,BinaryPrimitives.ReadUInt32LittleEndian(projected.Single(p=>p.Opcode==13 && p.Body[0]==45).Body.AsSpan(9)));
        Check.Equal(2,fixture.Assets.Receipts.Count(pair=>pair.Key.StartsWith("fate-box:",StringComparison.Ordinal)));
        Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task StageBoxSendFailure()
    {
        var definition=BoxDefinition();await using var fixture=await Network.Create(definition,seedGrants:[new(definition.StageBoxes[499].Source,1,new(0,0))]);
        Guid uid;
        using(var socket=await fixture.Open())
        {
            await fixture.EnterTown(socket,10);fixture.FailBoxSend=true;
            await LocalEntryTests.Send(socket,160,Convert.FromHexString("030001000000"),30);
            await fixture.Owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
            await Check.Eventually(()=>fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="DispatchFailed" && trace.Opcode==160));
            uid=fixture.Assets.Items.Single(row=>row.Location==45).InstanceId;Check.Equal(10U,fixture.Assets.Items.Single(row=>row.Location==45).Count);
            Check.True(!fixture.Assets.Items.Any(row=>row.Location==0));Check.True(fixture.Owner.UncertainCommit is null);
        }
        using var replacement=await fixture.Open();await fixture.EnterTown(replacement,40);
        Check.Equal(uid,fixture.Assets.Items.Single(row=>row.Location==45).InstanceId);Check.Equal(10U,fixture.Assets.Items.Single(row=>row.Location==45).Count);
        await LocalEntryTests.Send(replacement,160,Convert.FromHexString("030001000000"),50);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(replacement,1,160,50)).Body);
        await LocalEntryTests.ReadExpected(replacement,0,488,50);
        Check.Equal(10U,fixture.Assets.Items.Single(row=>row.Location==45).Count);Check.Equal(1,fixture.Assets.Receipts.Count(pair=>pair.Key.StartsWith("fate-box:",StringComparison.Ordinal)));
    }
    private static byte[] NpcTown(LocalTownPoint target,LocalTownPoint source,uint npc)=>new PacketWriter(24)
        .U32(target.Town).U8((byte)target.Area).U16(target.X).U16(target.Y).U8(target.Direction)
        .U32(source.Town).U16(source.Area).U32(npc).U8(0).Raw(new byte[3]).Bytes();
    private static async Task NpcExplicitReturn()
    {
        // Independently transcribed live body: camp135/0 -> Seria38/1 at492/258.
        byte[] native=Convert.FromHexString("2600000001EC010201058700000000000000000000");
        foreach(int width in new[]{21,24})
        {
            var definition=FateRulesTests.Definition();await using var fixture=await Network.Create(definition);
            var target=new LocalTownPoint(38,1,492,258,5);
            using(var socket=await fixture.Open())
            {
                await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);
                var before=fixture.Character;string gameplay=JsonSerializer.Serialize(before.Gameplay);
                var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                ushort seq=30;
                foreach(var invalid in new[]{target with {Town=39},target with {Area=0},target with {X=32768},
                    target with {Y=32768},target with {Direction=4}})
                {
                    byte[] rejected=NpcTown(invalid,definition.Town.Camp,0);
                    await LocalEntryTests.Send(socket,36,width==21?rejected[..21]:rejected,seq);
                    var reply=await LocalEntryTests.ReadExpected(socket,1,36,seq++);
                    Check.Equal(8,reply.Body.Length);Check.Bytes([0,0,0],reply.Body[..3]);
                    Check.Equal((uint)invalid.Town,BinaryPrimitives.ReadUInt32LittleEndian(reply.Body.AsSpan(3)));
                    Check.Equal((byte)invalid.Area,reply.Body[7]);Check.Equal(before,fixture.Character);
                }
                byte[] wrongOrigin=NpcTown(target,definition.Town.Camp with {Area=1},0);
                await LocalEntryTests.Send(socket,36,width==21?wrongOrigin[..21]:wrongOrigin,seq);
                Check.Bytes(Convert.FromHexString("0000002600000001"),(await LocalEntryTests.ReadExpected(socket,1,36,seq++)).Body);
                Check.Equal(before,fixture.Character);
                byte[] body=width==21?native:[..native,0,0,0];
                await LocalEntryTests.Send(socket,36,body,seq);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,seq)).Body);
                await LocalEntryTests.ReadExpected(socket,0,24,seq++);
                Check.Equal(target,LocalTownRules.Point(fixture.Character));Check.Equal(before.Revision+1,fixture.Character.Revision);
                Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));
                var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                Check.True(LocalItemRules.SameAssets(assets,after));
                var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
                Check.Equal(target,LocalTownRules.Point(durable.Characters.Single()));
                long revision=fixture.Character.Revision;
                await LocalEntryTests.Send(socket,36,body,seq);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,seq)).Body);
                await LocalEntryTests.ReadExpected(socket,0,24,seq);Check.Equal(revision,fixture.Character.Revision);
                Check.True(fixture.Owner.Snapshot.Active);Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));
            }
            using var replacement=await fixture.Open();await fixture.EnterTown(replacement,60);
            Check.Equal(definition.Town.Seria,LocalTownRules.Point(fixture.Character));
            Check.Equal(definition.Town.Camp,fixture.Character.RoomReturnPoint!);
        }
    }
    private static async Task NpcSentinelReturn()
    {
        // Independent literal from the observed NPC return request, not built
        // with the production canonicalizer. The three-byte tail is coder8's view.
        byte[] native=Convert.FromHexString("FFFFFFFFFF00000000058700000000000000000000");
        foreach(int width in new[]{21,24})
        {
            var definition=FateRulesTests.Definition();await using var fixture=await Network.Create(definition);
            using var socket=await fixture.Open();await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);
            var before=fixture.Character;string gameplay=JsonSerializer.Serialize(before.Gameplay);
            var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            byte[] body=width==21?native:[..native,0,0,0];
            await LocalEntryTests.Send(socket,36,body,30);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,30)).Body);
            var town=await LocalEntryTests.ReadExpected(socket,0,24,30);
            Check.Equal((byte)definition.Town.Seria.Town,town.Body[0]);Check.Equal((byte)definition.Town.Seria.Area,town.Body[1]);
            Check.Equal(definition.Town.Seria,LocalTownRules.Point(fixture.Character));Check.Equal(before.Revision+1,fixture.Character.Revision);
            Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));
            Check.Equal(LocalTownRules.Point(before),fixture.Character.RoomReturnPoint!);
            var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(assets.Gold,after.Gold);Check.Equal(assets.Coin,after.Coin);Check.Equal(assets.Cera,after.Cera);
            Check.Equal(assets.AccountRevision,after.AccountRevision);Check.Equal(JsonSerializer.Serialize(assets.Items),JsonSerializer.Serialize(after.Items));
            var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
            Check.Equal(definition.Town.Seria,LocalTownRules.Point(durable.Characters.Single()));
            long revision=fixture.Character.Revision;
            await LocalEntryTests.Send(socket,36,body,31);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,31)).Body);
            await LocalEntryTests.ReadExpected(socket,0,24,31);Check.Equal(revision,fixture.Character.Revision);
            Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));
            await LocalEntryTests.Send(socket,36,NpcTown(definition.Town.Seria,definition.Town.Camp,0),32);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,32)).Body);
            await LocalEntryTests.ReadExpected(socket,0,24,32);Check.Equal(revision,fixture.Character.Revision);
            Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
        }
        // The marker and a claimed previous camp cannot authorize a warp
        // from a fresh ordinary-town session. The same Game route still decides.
        await using var outside=await Network.Create(FateRulesTests.Definition());
        using(var socket=await outside.Open())
        {
            await outside.EnterTown(socket,10);var before=outside.Character;
            await LocalEntryTests.Send(socket,36,native,30);
            Check.Bytes(Convert.FromHexString("0000002600000001"),(await LocalEntryTests.ReadExpected(socket,1,36,30)).Body);
            Check.True(outside.Owner.Snapshot.Active);
            Check.Equal(before,outside.Character);
        }
        using var replacement=await outside.Open();await outside.EnterTown(replacement,40);
        Check.Equal(outside.Definition.Town.Seria.Town,outside.Character.Town);
    }
    private static byte[] EnterBody(uint dungeon)
    {var body=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(body,dungeon);body[9]=255;body[10]=255;return body;}

    private static async Task Flow()
    {
        int rolls=0;var definition=FateRulesTests.Definition((_,_)=>++rolls==1?101:0);
        await using var fixture=await Network.Create(definition);using var socket=await fixture.Open();
        var initial=await fixture.EnterTown(socket,10);
        Check.True(initial.Any(packet=>packet.Opcode==108 && packet.Class==0));
        Check.Bytes(new byte[]{44,0,0},initial.Single(packet=>packet.Opcode==13 && packet.Body[0]==44).Body);
        Check.Equal(178,initial.Single(packet=>packet.Opcode==2055).Body.Length);
        Check.Equal((byte)100,fixture.Character.Level);Check.Equal((ushort)0,fixture.Character.Gameplay.Progression.Fatigue);
        await fixture.AuxiliaryReports(socket,150,active:false);
        await fixture.Camp(socket,20);Check.Equal((ushort)135,fixture.Character.Town);
        string queryProfile=JsonSerializer.Serialize(fixture.Character.Gameplay);
        await LocalEntryTests.Send(socket,1894,new byte[16],29);
        var emptyResult=await LocalEntryTests.ReadExpected(socket,1,1894,29);
        // Matched reference BodyBuilder initializes each absent reward item ID
        // to -1, including an unbound result query; quantities remain zero.
        var emptyResultBytes=Convert.FromHexString("010000000000000000"+
            "FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000"+
            "0000000000000000");Check.Bytes(emptyResultBytes,emptyResult.Body);
        Check.Equal(queryProfile,JsonSerializer.Serialize(fixture.Character.Gameplay));
        await fixture.CancelSelector(socket,30);
        var progression=fixture.Character.Gameplay.Progression;
        await fixture.EnterRun(socket,21);
        await fixture.AuxiliaryReports(socket,160,active:true);
        var firstRun=fixture.Run.RunId;Check.True(firstRun!=Guid.Empty);
        LocalFateGroundDrop? ground=null;
        for(int phase=0;phase<5;phase++)foreach(int node in new[]{0,1,2})
        {
            ushort sequence=(ushort)(40+phase*10+node);
            var notice=await fixture.Node(socket,phase,node,sequence,expectGround:phase==0 && node==2);
            if(phase==0 && node==2)
            {
                Check.Equal(166,notice!.Body.Length);
                ground=fixture.Character.Gameplay.Fate.Run!.Drops.Single();
                Check.Equal((uint)ground.SceneSlot,BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(6)));
                Check.Equal(ground.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(12)));
                Check.Equal(fixture.Character.Id,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body));
                Check.Equal(ground.X,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body.AsSpan(2)));
                Check.Equal(ground.Y,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body.AsSpan(4)));
                // An exact, unclaimed Boss retry must reproject the same
                // ground before its ACK without reserving or rolling again.
                long groundRevision=fixture.Character.Revision;
                var repeated=await fixture.Node(socket,0,2,142,expectGround:true);
                Check.Bytes(notice.Body,repeated!.Body);Check.Equal(groundRevision,fixture.Character.Revision);
                Check.Equal(ground,fixture.Character.Gameplay.Fate.Run!.Drops.Single());Check.Equal(1,rolls);
                var pickup=FateRulesTests.Pickup(ground).CompleteBody.ToArray();
                await LocalEntryTests.Send(socket,43,pickup,43);await fixture.ReadPickup(socket,43);
                Guid uid=fixture.Assets.Items.Single(row=>row.Location==44).InstanceId;
                Check.True(uid!=Guid.Empty);long revision=fixture.Character.Revision;
                await LocalEntryTests.Send(socket,43,pickup,44);await fixture.ReadPickup(socket,44,replay:true);
                Check.Equal(uid,fixture.Assets.Items.Single(row=>row.Location==44).InstanceId);Check.Equal(revision,fixture.Character.Revision);
                await fixture.Node(socket,0,2,45);Check.Equal(revision,fixture.Character.Revision);Check.Equal(1,rolls);
            }
        }
        Check.True(ground is not null);Check.Equal(150,fixture.Character.Gameplay.Fate.ArchangelPoints);
        Check.True(!fixture.Run.DungeonCleared && fixture.Run.ClearedRooms.IsEmpty);
        byte[] result=await fixture.Result(socket,100);Check.Equal(57,result.Length);
        Check.Equal(5,BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(1)));Check.Equal(150,BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(5)));
        Check.Equal(5,fixture.Character.Gameplay.Mailbox.Mails.Length);Check.Equal(5,fixture.Character.Gameplay.Fate.DailyClaims.Count);
        var mailUids=fixture.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId).ToArray();
        Check.Equal(5,mailUids.Distinct().Count());Check.True(mailUids.All(uid=>uid!=Guid.Empty));
        long settledRevision=fixture.Character.Revision;
        Check.Bytes(result,await fixture.Result(socket,101));Check.Equal(settledRevision,fixture.Character.Revision);
        Check.Equal(1,fixture.Character.Gameplay.Fate.FullClears);
        await LocalEntryTests.Send(socket,42,[],102);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,42,102)).Body);
        Check.Bytes(new byte[]{1,125,4,0,0},(await LocalEntryTests.ReadExpected(socket,0,474,102)).Body);
        await LocalEntryTests.ReadExpected(socket,0,23,102);await LocalEntryTests.ReadExpected(socket,0,24,102);
        Check.Equal(progression,fixture.Character.Gameplay.Progression);Check.Equal(LocalDungeonPhase.Idle,fixture.Run.Phase);
        Check.True(fixture.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(454,207,5),103);
        var restored=new List<WirePacket>();
        await Until(socket,0,120,103,restored);Check.True(!fixture.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        Check.True(restored.Any(packet=>packet.Class==0 && packet.Opcode==97));
        Check.True(!restored.Any(packet=>packet.Class==0 && packet.Opcode==99));
        // Exercise both supported native widths in the same real owner flow:
        // finalized24 on entry, original21 on the NPC0 exit.
        await LocalEntryTests.Send(socket,36,Convert.FromHexString("FFFFFFFFFF00000000058700000000000000000000"),104);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,104)).Body);
        var returned=await LocalEntryTests.ReadExpected(socket,0,24,104);Check.Equal((byte)38,returned.Body[0]);Check.Equal((byte)1,returned.Body[1]);
        Check.Equal((ushort)38,fixture.Character.Town);Check.Equal((ushort)1,fixture.Character.Area);
        Check.True(mailUids.SequenceEqual(fixture.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId)));
        Check.True(fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode==28 && trace.Payload?.Sequence==23));
        Check.True(!fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode is 46 or 69 or 70 or 71));
        Check.True(!fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome is "RejectedProtocol" or "DispatchFailed"));
        Check.Equal(0L,fixture.Assets.Gold);Check.Equal(0U,fixture.Character.Gameplay.Progression.Experience);
        // Existing unread rewards remain available without being announced
        // again when authorizing another activity run.
        Check.True(fixture.Character.Gameplay.Mailbox.Mails.All(mail=>!mail.Read&&!mail.Deleted));
        string oldMail=JsonSerializer.Serialize(fixture.Character.Gameplay.Mailbox);
        await fixture.Camp(socket,105);await fixture.Authorize(socket,106);
        Check.Equal(oldMail,JsonSerializer.Serialize(fixture.Character.Gameplay.Mailbox));
    }

    private static async Task EntryQuestGate()
    {
        var definition=FateRulesTests.Definition();await using var fixture=await Network.Create(definition,entryQuest:false);
        using(var socket=await fixture.Open())
        {
            await fixture.EnterTown(socket,10);var before=JsonSerializer.Serialize(fixture.Character.Gameplay);
            await LocalEntryTests.Send(socket,36,NpcTown(definition.Town.Camp,definition.Town.Seria,definition.Town.CampNpc),20);
            Check.Bytes(Convert.FromHexString("0000008700000000"),(await LocalEntryTests.ReadExpected(socket,1,36,20)).Body);
            Check.True(fixture.Owner.Snapshot.Active);
            Check.Equal((ushort)38,fixture.Character.Town);Check.Equal((ushort)1,fixture.Character.Area);
            Check.Equal(before,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(0,fixture.Character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8884));
        }
        // Persist only the synthetic introduction completion in the isolated fixture.
        await SqlAsync(fixture.Database,"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Quests.Cleared.\"8884\"',1);");
        using var replacement=await fixture.Open();await fixture.EnterTown(replacement,30);await fixture.Camp(replacement,40);
        Check.Equal((ushort)135,fixture.Character.Town);Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));
        Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
        // Existing ordinary46 routing remains active outside a Fate run and
        // cannot acquire event completion or ordinary settlement rewards.
        string ordinaryProfile=JsonSerializer.Serialize(fixture.Character.Gameplay),ordinaryAssets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;
        await LocalEntryTests.Send(replacement,46,new byte[42],41);
        await fixture.Owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        await Check.Eventually(()=>fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="RejectedProtocol" && trace.Opcode==46 && trace.Payload?.Sequence==41));
        Check.Equal(ordinaryProfile,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(ordinaryAssets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
        Check.True(!fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode==46));
    }

    private static async Task SendFailure()
    {
        var definition=FateRulesTests.Definition();await using var fixture=await Network.Create(definition,failResultSend:true);
        Guid[] uids;
        using(var socket=await fixture.Open())
        {
            await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);await fixture.EnterRun(socket,21);
            for(int phase=0;phase<5;phase++)foreach(int node in new[]{0,1,2})await fixture.Node(socket,phase,node,(ushort)(40+phase*10+node));
            await LocalEntryTests.Send(socket,1894,new byte[16],100);
            await fixture.Owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
            await Check.Eventually(()=>fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="DispatchFailed" && trace.Opcode==1894 && trace.Payload?.Sequence==100));
            Check.True(fixture.Character.Gameplay.Fate.Run!.Settled);Check.Equal(1,fixture.Character.Gameplay.Fate.FullClears);
            Check.Equal(5,fixture.Character.Gameplay.Fate.DailyClaims.Count);Check.Equal(5,fixture.Character.Gameplay.Mailbox.Mails.Length);
            uids=fixture.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId).ToArray();
            Check.True(!fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode==1894));
            Check.Equal(1,fixture.Sink.Memory.Count("DispatchFailed"));Check.True(fixture.Owner.UncertainCommit is null);
        }
        using var replacement=await fixture.Open();await fixture.EnterTown(replacement,110);
        Check.True(uids.SequenceEqual(fixture.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId)));
        Check.Equal(5,fixture.Character.Gameplay.Fate.DailyClaims.Count);
        await fixture.ReenterCamp(replacement,118);await fixture.EnterRun(replacement,120,select:true);
        for(int phase=0;phase<5;phase++)foreach(int node in new[]{0,1,2})await fixture.Node(replacement,phase,node,(ushort)(140+phase*10+node));
        await fixture.Result(replacement,200);
        Check.Equal(2,fixture.Character.Gameplay.Fate.FullClears);Check.Equal(5,fixture.Character.Gameplay.Mailbox.Mails.Length);
        Check.True(uids.SequenceEqual(fixture.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId)));
    }

    private static async Task EmptyConsumption()
    {
        await using var fixture=await Network.Create(FateRulesTests.Definition());using var socket=await fixture.Open();
        await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);
        string camp=JsonSerializer.Serialize(fixture.Character.Gameplay);long campRevision=fixture.Character.Revision;
        await LocalEntryTests.Send(socket,18,Convert.FromHexString("040000001000200001"),30);
        Check.Bytes(Convert.FromHexString("0000000400000008001800"),(await LocalEntryTests.ReadExpected(socket,1,18,30)).Body);
        Check.Equal(camp,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(campRevision,fixture.Character.Revision);
        // The next complete flow is also a connection/packet-order barrier:
        // a refused report must not retire the owner or emit an extra notice.
        await fixture.EnterRun(socket,40);
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;var runId=fixture.Run.RunId;
        ushort sequence=60;
        foreach(string hex in new[]{"00000000010000000000000000000000","04000000100020000100000000000000",
            "040000001000200000","040000001000200001"})
        {
            await LocalEntryTests.Send(socket,18,Convert.FromHexString(hex),sequence);
            Check.Bytes(Convert.FromHexString("010400000008001800"),(await LocalEntryTests.ReadExpected(socket,1,18,sequence)).Body);
            Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
            Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);sequence++;
        }
        // Tag16 is the reference empty item-space field. A nonzero value
        // cannot authorize inventory consumption, even in an active event.
        await LocalEntryTests.Send(socket,18,Convert.FromHexString("02000000100100000000000000000000"),80);
        await fixture.Owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        await Check.Eventually(()=>fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="RejectedProtocol" && trace.Opcode==18 && trace.Payload?.Sequence==80));
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(runId,fixture.Run.RunId);Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
        Check.Equal(1,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
        Check.True(!fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode==18 && trace.Payload?.Sequence==80));
        Check.Equal(5,fixture.Sink.Memory.Traces.Count(trace=>trace.Outcome=="Sent" && trace.Opcode==18));
    }

    private static async Task NativeDeathFlow()
    {
        var definition=FateRulesTests.Definition((_,_)=>101);
        await using var fixture=await Network.Create(definition,fateProfile:LocalFateProfile.Empty with {ArchangelPoints=100,FullClears=1});
        using var socket=await fixture.Open();await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);
        ushort sequence=30;
        foreach(int action in new[]{1,1,4,3,4,5,6})
        {
            byte[] body=action is 3 or 6?new PacketWriter(8).I32(4171).I32(action).Bytes():new PacketWriter(12).I32(4171).I32(action).I32(1).Bytes();
            await LocalEntryTests.Send(socket,681,body,sequence);await LocalEntryTests.ReadExpected(socket,0,2055,sequence);
            Check.Bytes([..Convert.FromHexString("014B100000"),..new byte[40]],(await LocalEntryTests.ReadExpected(socket,1,681,sequence++)).Body);
            if(action==3)
            {
                Check.True(fixture.Character.Gameplay.Fate.Blessings.All(value=>value==0));Check.Equal(1,fixture.Character.Gameplay.Fate.Sins[0]);
                long resetRevision=fixture.Character.Revision;
                await LocalEntryTests.Send(socket,681,body,(ushort)(sequence-1));await LocalEntryTests.ReadExpected(socket,0,2055,(ushort)(sequence-1));
                Check.Bytes([..Convert.FromHexString("014B100000"),..new byte[40]],(await LocalEntryTests.ReadExpected(socket,1,681,(ushort)(sequence-1))).Body);
                Check.Equal(resetRevision,fixture.Character.Revision);
            }
        }
        Check.True(fixture.Character.Gameplay.Fate.Blessings.All(value=>value==0));Check.True(fixture.Character.Gameplay.Fate.Sins.All(value=>value==0));
        await fixture.EnterRun(socket,50);sequence=70;
        string early=JsonSerializer.Serialize(fixture.Character.Gameplay),earlyAssets=JsonSerializer.Serialize(fixture.Assets);
        byte[] earlyReply=await fixture.Result(socket,sequence++,new byte[8]);Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(earlyReply.AsSpan(1)));
        Check.Equal(early,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(earlyAssets,JsonSerializer.Serialize(fixture.Assets));
        await LocalEntryTests.Send(socket,72,[1,2,1],sequence);
        Check.Bytes([0,0,0,2],(await LocalEntryTests.ReadExpected(socket,1,72,sequence++)).Body);
        Check.Equal(LocalDungeonPhase.Ready,fixture.Run.Phase);
        foreach(int node in new[]{0,1,3})await fixture.Node(socket,0,node,sequence++);
        int product=checked((int)definition.Collection[0].Template.TemplateId);
        byte[] shop=new PacketWriter(24).I32(4171).I32(8).I32(0).I32(product).I32(100).I32(300).Bytes();
        string shopState=JsonSerializer.Serialize(fixture.Character.Gameplay),shopAssets=JsonSerializer.Serialize(fixture.Assets);
        await LocalEntryTests.Send(socket,681,shop,sequence);
        Check.Bytes([..Convert.FromHexString("014B100000"),..new byte[40]],(await LocalEntryTests.ReadExpected(socket,1,681,sequence++)).Body);
        foreach(string hex in new[]{"4B10000008000000010000005B00000064000000D4000000","4B10000008000000020000006D41DC172C0100004C000000"})
        {
            await LocalEntryTests.Send(socket,681,Convert.FromHexString(hex),sequence);
            Check.Bytes([..Convert.FromHexString("014B100000"),..new byte[40]],(await LocalEntryTests.ReadExpected(socket,1,681,sequence++)).Body);
        }
        await LocalEntryTests.Send(socket,681,FateRulesTests.Shop(91,1,99).CompleteBody[..24].ToArray(),sequence);
        Check.Bytes([..Convert.FromHexString("000A004B100000"),..new byte[40]],(await LocalEntryTests.ReadExpected(socket,1,681,sequence++)).Body);
        Check.Equal(shopState,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(shopAssets,JsonSerializer.Serialize(fixture.Assets));
        await fixture.Node(socket,0,2,sequence++,expectGround:true);
        var ground=fixture.Character.Gameplay.Fate.Run!.Drops.Single();var pickup=FateRulesTests.Pickup(ground).CompleteBody[..20].ToArray();
        await LocalEntryTests.Send(socket,43,pickup,sequence);await fixture.ReadPickup(socket,sequence++);
        var collected=fixture.Assets.Items.Single(row=>row.Location==44);long pickupRevision=fixture.Character.Revision;
        await LocalEntryTests.Send(socket,43,pickup,sequence);await fixture.ReadPickup(socket,sequence++,replay:true);
        Check.Equal(collected.InstanceId,fixture.Assets.Items.Single(row=>row.Location==44).InstanceId);Check.Equal(pickupRevision,fixture.Character.Revision);
        await LocalEntryTests.Send(socket,40,new byte[6],sequence);
        Check.Bytes([(byte)fixture.Character.Id,(byte)(fixture.Character.Id>>8),0,0],(await LocalEntryTests.ReadExpected(socket,0,32,sequence++)).Body);
        byte[] result=await fixture.Result(socket,sequence++,new byte[8]);Check.Equal(57,result.Length);
        Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(1)));Check.Equal(30,BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(5)));
        var mail=fixture.Character.Gameplay.Mailbox.Mails.Single();var uid=mail.Attachments.Single().Asset.InstanceId;
        long revision=fixture.Character.Revision;string assets=JsonSerializer.Serialize(fixture.Assets);
        Check.Bytes(result,await fixture.Result(socket,sequence++,new byte[8]));Check.Equal(revision,fixture.Character.Revision);
        Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));Check.Equal(uid,fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        var changed=new byte[8];changed[0]=1;await LocalEntryTests.Send(socket,1894,changed,sequence);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1894,sequence++)).Body);
        string exitGameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),exitAssets=JsonSerializer.Serialize(fixture.Assets);
        await LocalEntryTests.Send(socket,72,[2,2,1],sequence);
        Check.Bytes([1,2,2],(await LocalEntryTests.ReadExpected(socket,1,72,sequence++)).Body);
        Check.Equal(exitGameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(exitAssets,JsonSerializer.Serialize(fixture.Assets));
        await LocalEntryTests.Send(socket,72,[1,2,1],sequence);
        Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(socket,1,72,sequence)).Body);
        await LocalEntryTests.ReadExpected(socket,0,474,sequence);await LocalEntryTests.ReadExpected(socket,0,23,sequence);
        await LocalEntryTests.ReadExpected(socket,0,24,sequence++);
        Check.Equal(LocalDungeonPhase.Idle,fixture.Run.Phase);Check.True(fixture.Character.Gameplay.Progression.Hp>0);
        Check.True(!fixture.Owner.Snapshot.Get<LocalFateState>()!.Authorized);
        long exitRevision=fixture.Character.Revision;
        // Changing the option on an already committed exit is a different request.
        await LocalEntryTests.Send(socket,72,[1,0,1],sequence);
        Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,72,sequence++)).Body);
        await LocalEntryTests.Send(socket,72,[1,2,1],sequence);
        Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(socket,1,72,sequence++)).Body);
        Check.Equal(exitRevision,fixture.Character.Revision);
        // Exact replay is ACK-only. A second scene teardown would appear before
        // this heartbeat and fail the strict packet reader.
        var duringRecovery=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(duringRecovery.AsSpan(13),0x78563412);
        await LocalEntryTests.Send(socket,1715,duringRecovery,sequence);
        Check.Bytes(Convert.FromHexString("0112345678"),(await LocalEntryTests.ReadExpected(socket,1,1715,sequence++)).Body);
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(definition.Town.Camp.X,definition.Town.Camp.Y,5),sequence);
        await Until(socket,0,120,sequence++);
        var ping=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(13),0x78563412);
        await LocalEntryTests.Send(socket,1715,ping,sequence);Check.Bytes(Convert.FromHexString("0112345678"),(await LocalEntryTests.ReadExpected(socket,1,1715,sequence)).Body);
        Check.Equal(uid,fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Equal(collected.InstanceId,fixture.Assets.Items.Single(row=>row.Location==44).InstanceId);
        Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task AbilityAndNativeNode()
    {
        await using var fixture=await Network.Create(FateRulesTests.Definition());using var socket=await fixture.Open();
        await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);
        ushort sequence=30;
        byte[] Report(uint kind)
        {var body=Convert.FromHexString("000000000000000078563412");BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),kind);return body;}
        async Task Ping()
        {
            var ping=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(13),0x78563412);
            await LocalEntryTests.Send(socket,1715,ping,sequence);
            Check.Bytes(Convert.FromHexString("0112345678"),(await LocalEntryTests.ReadExpected(socket,1,1715,sequence++)).Body);
        }
        // A structurally valid but out-of-run report grants no reply or state.
        await LocalEntryTests.Send(socket,1896,Report(2),sequence++);await Ping();
        await fixture.EnterRun(socket,40);sequence=60;
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;
        foreach(uint kind in new uint[]{0,1,2,2,3,uint.MaxValue})
        {await LocalEntryTests.Send(socket,1896,Report(kind),sequence++);await Ping();}
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
        byte[] node=Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABAC000000000000");
        await LocalEntryTests.Send(socket,1919,node,sequence);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1919,sequence)).Body);
        await LocalEntryTests.ReadExpected(socket,0,2055,sequence++);
        Check.Equal(1,fixture.Character.Gameplay.Fate.Run!.CompletedNodes.Count);
        // The initial node grants zero points. Advance to a ten-point node
        // before checking that its replay retains the same durable receipts.
        node[14]=1;
        foreach(int attempt in new[]{0,1})
        {
            await LocalEntryTests.Send(socket,1896,Report(2),sequence++);
            await LocalEntryTests.Send(socket,1919,node,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1919,sequence)).Body);
            await LocalEntryTests.ReadExpected(socket,0,2055,sequence++);
            Check.Equal(2,fixture.Character.Gameplay.Fate.Run!.CompletedNodes.Count);
            Check.Equal(10,fixture.Character.Gameplay.Fate.ArchangelPoints);
            Check.Equal(10,fixture.Character.Gameplay.Fate.Run.EarnedPoints);
            if(attempt==0){gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay);assets=JsonSerializer.Serialize(fixture.Assets);revision=fixture.Character.Revision;shared=fixture.Account.AssetRevision;}
            else
            {
                Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
                Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
            }
        }
        await Ping();Check.True(fixture.Owner.Snapshot.Active);
        Check.Equal(0,fixture.Sink.Memory.Count("UnsupportedOpcode"));
        Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task GameplayBusinessRefusals()
    {
        await using var fixture=await Network.Create(FateRulesTests.Definition((_,_)=>101));using var socket=await fixture.Open();
        await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);await fixture.EnterRun(socket,40);
        ushort sequence=60;Guid runId=fixture.Run.RunId;
        async Task Refused(ushort opcode,byte[] body,byte[] expected)
        {
            await fixture.Refused(socket,opcode,body,expected,sequence);sequence+=2;
            Check.Equal(runId,fixture.Run.RunId);
        }
        byte[] Node(int phase,int node)
        {var body=new byte[19];body[13]=checked((byte)phase);body[14]=checked((byte)node);return body;}
        Task FailCommit()=>SqlAsync(fixture.Database,"CREATE TRIGGER fate_gameplay_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic activity rollback'");
        Task RestoreCommit()=>SqlAsync(fixture.Database,"DROP TRIGGER fate_gameplay_failure");
        await Refused(1919,Node(1,0),[0,0,0]); // A future phase does not grant points.
        await FailCommit();await Refused(1919,Node(0,0),[0,0,0]);await RestoreCommit();
        foreach(int node in new[]{0,1,2})
        {
            await fixture.Node(socket,0,node,sequence,expectGround:node==2);
            sequence++;
        }
        byte[] changedNode=Node(0,2);changedNode[0]=1;
        await Refused(1919,changedNode,[0,0,0]); // Accepted-node identity remains exact.
        var ground=fixture.Character.Gameplay.Fate.Run!.Drops.Single();
        byte[] pickup=FateRulesTests.Pickup(ground).CompleteBody[..20].ToArray();
        byte[] unknown=pickup.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(unknown,uint.MaxValue);
        await Refused(43,unknown,[0,4,0]);
        byte[] wrongPosition=pickup.ToArray();wrongPosition[12]^=1;
        await Refused(43,wrongPosition,[0,4,0]);
        await FailCommit();await Refused(43,pickup,[0,4,0]);await RestoreCommit();
        await LocalEntryTests.Send(socket,43,pickup,sequence);await fixture.ReadPickup(socket,sequence++);
        Guid collected=fixture.Assets.Items.Single(row=>row.Location==44).InstanceId;
        byte[] changedPickup=pickup.ToArray();changedPickup[6]^=1;
        await Refused(43,changedPickup,[0,4,0]); // Repeated telemetry cannot change the durable receipt.
        await LocalEntryTests.Send(socket,43,pickup,sequence);await fixture.ReadPickup(socket,sequence++,replay:true);
        Check.Equal(collected,fixture.Assets.Items.Single(row=>row.Location==44).InstanceId);
        await fixture.Node(socket,1,1,sequence++); // The same run still reaches its next phase.
        await Refused(43,pickup,[0,4,0]); // Old-phase ground cannot enter the new scene.
        Check.Equal(1,fixture.Character.Gameplay.Fate.Run!.Phase);Check.Equal(40,fixture.Character.Gameplay.Fate.ArchangelPoints);
        Check.Equal(1,fixture.Assets.Items.Count(row=>row.Location==44));
        Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task CollectionPickupNotice()
    {
        var definition=FateRulesTests.Definition((_,_)=>108) with
            {BossPositions=Enumerable.Range(0,5).Select(_=>new LocalFateBossPosition(705,469)).ToImmutableArray()};
        await using var fixture=await Network.Create(definition);using var socket=await fixture.Open();
        await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);await fixture.EnterRun(socket,40);
        foreach(int node in new[]{0,1,2})await fixture.Node(socket,0,node,(ushort)(60+node),expectGround:node==2);
        Check.Equal((ushort)1,fixture.Character.Id);Check.Equal(1U,fixture.Character.Gameplay.Fate.Run!.Drops.Single().ObjectKey);
        // Frozen native20 telemetry shape from the reported incident, used
        // with independent synthetic resource/owner facts, not a UI replay.
        byte[] pickup=Convert.FromHexString("010000000004C702E001FE7AC102D501887FE10E");
        var expected=Convert.FromHexString("01000000010000000000000000000100070000");
        Guid uid=Guid.Empty;long revision=0,shared=0;
        foreach(ushort sequence in new ushort[]{70,71})
        {
            await LocalEntryTests.Send(socket,43,pickup,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,sequence)).Body);
            if(sequence==70)Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,39,sequence)).Body);
            var collection=await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            Check.Equal((byte)44,collection.Body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(collection.Body.AsSpan(1)));
            Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(collection.Body.AsSpan(3)));
            await LocalEntryTests.ReadExpected(socket,0,2055,sequence);
            var item=fixture.Assets.Items.Single(row=>row.Location==44);Check.Equal((ushort)7,item.Slot);
            if(sequence==70){uid=item.InstanceId;revision=fixture.Character.Revision;shared=fixture.Account.AssetRevision;}
            else{Check.Equal(uid,item.InstanceId);Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);}
        }
        socket.Dispose();using var replacement=await fixture.Open();var bootstrap=await fixture.EnterTown(replacement,80);
        var restored=bootstrap.Single(packet=>packet.Opcode==13 && packet.Body[0]==44);
        Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(restored.Body.AsSpan(3)));
        Check.Equal(uid,fixture.Assets.Items.Single(row=>row.Location==44).InstanceId);
        Check.Equal(1,fixture.Assets.Receipts.Count(row=>row.Key.StartsWith("fate-pickup:",StringComparison.Ordinal)));
        Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
        Check.Equal(0,fixture.Sink.Memory.Traces.Count(trace=>trace.Outcome=="Sent" && trace.Direction=="ServerToClient" && trace.Opcode==41));
    }
    private static async Task SceneReportRefusals()
    {
        await using var fixture=await Network.Create(FateRulesTests.Definition());using var socket=await fixture.Open();
        await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);await fixture.Authorize(socket,30);
        // Authorized selection is owned by Fate, even before there is a run.
        // C42 must not escape to the ordinary executor and return another DTO.
        await fixture.Refused(socket,37,new byte[8],[0,0,0],32);
        await fixture.Refused(socket,40,new byte[6],[0,0,0],34);
        await fixture.Refused(socket,42,[],[0,0,0],36);
        await fixture.EnterRun(socket,40);Guid runId=fixture.Run.RunId;
        const string trigger="CREATE TRIGGER fate_scene_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic scene report rollback'";
        await SqlAsync(fixture.Database,trigger);
        await fixture.Refused(socket,40,new byte[6],[0,0,0],60);
        await SqlAsync(fixture.Database,"DROP TRIGGER fate_scene_failure");
        foreach(int node in new[]{0,1,2})await fixture.Node(socket,0,node,(ushort)(64+node));
        Check.Equal(runId,fixture.Run.RunId);Check.Equal(1,fixture.Character.Gameplay.Fate.Run!.CompletedPhases.Count);
        await SqlAsync(fixture.Database,trigger);
        await fixture.Refused(socket,42,[],[0,0,0],70);
        await SqlAsync(fixture.Database,"DROP TRIGGER fate_scene_failure");
        await fixture.Node(socket,1,1,72);Check.Equal(runId,fixture.Run.RunId);
        await LocalEntryTests.Send(socket,40,new byte[6],73);
        Check.Bytes([1,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,32,73)).Body);
        var changedDeath=new byte[6];changedDeath[0]=1;
        await fixture.Refused(socket,40,changedDeath,[0,0,0],74);
        await SqlAsync(fixture.Database,trigger);
        await fixture.Refused(socket,42,[],[0,0,0],76);
        await SqlAsync(fixture.Database,"DROP TRIGGER fate_scene_failure");
        await LocalEntryTests.Send(socket,42,[],78);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,42,78)).Body);
        await LocalEntryTests.ReadExpected(socket,0,474,78);await LocalEntryTests.ReadExpected(socket,0,23,78);await LocalEntryTests.ReadExpected(socket,0,24,78);
        await LocalEntryTests.ReadExpected(socket,0,97,78);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,0,99,78)).Body);
        Check.Equal(LocalDungeonPhase.Idle,fixture.Run.Phase);Check.True(fixture.Character.Gameplay.Progression.Hp>0);
        Check.True(fixture.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        Check.True(fixture.Character.Gameplay.Fate.Run!.Settled);Check.Equal(1,fixture.Character.Gameplay.Fate.DailyClaims.Count);
        var uid=fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId;Check.True(uid!=Guid.Empty);
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(454,207,5),79);await Until(socket,0,120,79);
        socket.Dispose();using var replacement=await fixture.Open();await fixture.EnterTown(replacement,90);
        Check.Equal(uid,fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Equal(1,fixture.Character.Gameplay.Fate.DailyClaims.Count);
        Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task AbandonSendFailure()
    {
        await using var fixture=await Network.Create(FateRulesTests.Definition());Guid uid;
        using(var socket=await fixture.Open())
        {
            await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);await fixture.EnterRun(socket,40);
            foreach(int node in new[]{0,1,2})await fixture.Node(socket,0,node,(ushort)(60+node));
            fixture.FailReturnSend=true;await LocalEntryTests.Send(socket,42,[],70);
            await fixture.Owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
            await Check.Eventually(()=>fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="DispatchFailed" && trace.Opcode==42 && trace.Payload?.Sequence==70));
            Check.Equal(LocalDungeonPhase.Idle,fixture.Run.Phase);Check.True(fixture.Character.Gameplay.Fate.Run!.Settled);
            uid=fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId;
            Check.True(uid!=Guid.Empty && fixture.Character.Gameplay.Progression.Hp>0);Check.True(fixture.Owner.UncertainCommit is null);
            Check.True(!fixture.Sink.Memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode==42));
        }
        using var replacement=await fixture.Open();await fixture.EnterTown(replacement,80);
        Check.Equal(uid,fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Equal(1,fixture.Character.Gameplay.Fate.DailyClaims.Count);
        await fixture.ReenterCamp(replacement,98);
        await fixture.EnterRun(replacement,100);foreach(int node in new[]{0,1,2})await fixture.Node(replacement,0,node,(ushort)(120+node));
        await LocalEntryTests.Send(replacement,40,new byte[6],130);await LocalEntryTests.ReadExpected(replacement,0,32,130);
        await fixture.Result(replacement,131,new byte[8]);
        Check.Equal(uid,fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Equal(1,fixture.Character.Gameplay.Fate.DailyClaims.Count);Check.Equal(1,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task Faction()
    {
        await using var fixture=await Network.Create(FateRulesTests.Definition());using var socket=await fixture.Open();
        await fixture.EnterTown(socket,10);await fixture.Camp(socket,20);
        ushort sequence=30;
        byte[] Choice(int value)
        {var body=Convert.FromHexString("4B1000000900000000000000");BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),value);return body;}
        // Valid native shape outside the loaded run is a business refusal,
        // not the pre-fix parser exception that closed the socket.
        await LocalEntryTests.Send(socket,681,Choice(0),sequence);
        Check.Bytes([..Convert.FromHexString("0000004B100000"),..new byte[40]],(await LocalEntryTests.ReadExpected(socket,1,681,sequence)).Body);
        await fixture.EnterRun(socket,40);
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;var run=fixture.Run.RunId;
        sequence=60;
        foreach(int choice in new[]{0,0,1,1,-1,2})
        {
            await LocalEntryTests.Send(socket,681,Choice(choice),sequence);
            byte[] expected=choice is 0 or 1?[..Convert.FromHexString("014B100000"),..new byte[40]]
                :[..Convert.FromHexString("0000004B100000"),..new byte[40]];
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,681,sequence++)).Body);
        }
        var ping=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(13),0x78563412);
        await LocalEntryTests.Send(socket,1715,ping,sequence);
        Check.Bytes(Convert.FromHexString("0112345678"),(await LocalEntryTests.ReadExpected(socket,1,1715,sequence)).Body);
        Check.True(fixture.Owner.Snapshot.Active);Check.Equal(run,fixture.Run.RunId);
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
        Check.Equal(0,fixture.Sink.Memory.Count("RejectedProtocol"));Check.Equal(0,fixture.Sink.Memory.Count("DispatchFailed"));
    }
    private static async Task<WirePacket> Until(Socket socket,byte packetClass,ushort opcode,ushort sequence,ICollection<WirePacket>? observed=null)
    {
        for(int i=0;i<80;i++){var packet=await LocalEntryTests.Read(socket);observed?.Add(packet);if(packet.Class==packetClass && packet.Opcode==opcode){Check.Equal(sequence,packet.Sequence);return packet;}}
        throw new InvalidDataException("Expected activity projection terminator was absent");
    }
    private static async Task SqlAsync(MySqlTestDatabase database,string sql)
    {
        await using var db=await database.Factory.OpenAsync(default);
        using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
    }
    private sealed class Catalog(LocalFateDefinition definition) : ILocalFateCatalog
    {public LocalFateDefinition? Definition=>definition;}
    private sealed class OrdinaryTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38 && area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>IsRoom(town,area) && level>=1 && x<=short.MaxValue && y<=short.MaxValue;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public LocalTownPoint? RoomEntry(ushort town,byte level)=>town==38?new(38,1,450,234,5):null;
    }
    private sealed class Network : IAsyncDisposable
    {
        public required MySqlStateStore Store;public required MySqlTestDatabase Database;
        public required MySqlWriteLease Lease;public required DiagnosticTap Sink;
        public required LocalFateDefinition Definition;public TcpServer Server=null!;public LocalEntryModule Entry=null!;
        public ConcurrentQueue<GameSession> Sessions {get;}=new();public bool FailResultSend;public bool FailBoxSend;public bool FailReturnSend;private int _disposed;
        public GameSession Owner=>Sessions.Last(session=>session.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Character=>Account.Selected!;
        public LocalAssetsSnapshot Assets=>Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        public LocalDungeonState Run=>Owner.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public static async Task<Network> Create(LocalFateDefinition definition,bool entryQuest=true,bool failResultSend=false,LocalFateProfile? fateProfile=null,LocalAssetGrant[]? seedGrants=null)
        {
            string folder=Path.Combine(Program.Work,"fate-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            Network? fixture=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                var store=new MySqlStateStore(lease);
                LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
                using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
                var quests=LocalQuestState.Empty with {Cleared=entryQuest?ImmutableDictionary<ushort,byte>.Empty.Add(8884,1):ImmutableDictionary<ushort,byte>.Empty};
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                    {Gameplay=new([],new(0,13,0,0,0,156,20261013,100,80),quests,true)};
                if(fateProfile is not null)template=template with {Gameplay=template.Gameplay! with {Fate=fateProfile}};
                using(var create=await store.PrepareCreateAsync(account,"FateTcp",template,1,default)){create.Commit();account=create.Proposed;}
                if(seedGrants is not null)
                {
                    var selected=account.Characters.Single();
                    using(var select=await store.PrepareSaveAsync(account,account with {Selected=selected,Phase=LocalEntryPhase.TownReady},false,default))
                    {select.Commit();account=select.Proposed;}
                    var before=await store.ReadAssetsAsync(account,default);var next=LocalAssetsRules.PlanGrant(account,before,seedGrants);
                    using var grant=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);grant.Commit();account=grant.ProposedAccount;
                }
                await SqlAsync(database,"UPDATE local_entry_characters SET level=100,state=0;");
                await store.ReleaseOwnerAsync(account.OwnerGuid,default);
                fixture=new Network{Store=store,Database=database,Lease=lease,Sink=new(Path.Combine(folder,"frames.jsonl")),Definition=definition,FailResultSend=failResultSend};
                await fixture.StartAsync();
                return fixture;
            }
            catch
            {
                if(fixture is not null)await fixture.DisposeAsync();
                else
                {
                    try{if(lease is not null)await lease.DisposeAsync();}
                    finally{await database.DisposeAsync();}
                }
                throw;
            }
        }
        private async Task StartAsync()
        {
            var catalog=new Catalog(Definition);var towns=new LocalFateTownRoutes(new OrdinaryTowns(),catalog);
            Entry=new(Store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>Server.GamePort);
            var ordinary=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalAssetsModule.Routes(Entry.Routes())))
                .Concat(LocalCommerceModule.Routes());
            var routes=LocalFateBoxModule.Routes(LocalFateModule.Routes(ordinary,catalog),catalog)
                .Select(route=>new KeyValuePair<RouteKey,IFrameHandler>(route.Key,new FailSendHandler(this,route.Value)));
            Server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),Sink,NullLogger.Instance,
                ()=>
                {
                    ICommandExecutor inner=new LocalAssetsExecutor(Store,new LocalEntryExecutor(Store,new LocalEntryTests.SyntheticTemplates(),towns));
                    inner=new LocalCommerceExecutor(Store,CommerceTests.FixtureCatalog(),new CommerceIntegrationTests.Items(),inner);
                    inner=new LocalRevivalExecutor(Store,inner);
                    inner=new LocalDungeonSettlementExecutor(Store,Store,inner);
                    var session=new GameSession(8,new ChannelEntryExecutor(new LocalFateBoxExecutor(Store,catalog,new LocalFateExecutor(Store,catalog,inner,()=>Now,_=>0))));
                    Sessions.Enqueue(session);return session;
                },Entry);
            await Server.StartAsync();
        }
        public async Task<Socket> Open()
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try{await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await LocalEntryTests.ReadLogin(socket,Server.GamePort);return socket;}
            catch{socket.Dispose();throw;}
        }
        public async Task<List<WirePacket>> EnterTown(Socket socket,ushort sequence)
        {
            await LocalEntryTests.Send(socket,8,[255,255,2],sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);
            await LocalEntryTests.Send(socket,4,[0,0],++sequence);await LocalEntryTests.ReadExpected(socket,1,4,sequence);await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
            await LocalEntryTests.Send(socket,120,[],++sequence);var packets=new List<WirePacket>();
            for(int i=0;i<60;i++)
            {
                var packet=await LocalEntryTests.Read(socket);packets.Add(packet);Check.Equal(sequence,packet.Sequence);
                if(packet.Class==0 && packet.Opcode==2055)break;if(i==59)throw new InvalidDataException("Fate bootstrap state was absent");
            }
            // With no Battle Pass schedule N108 includes the four permanent raid entries.
            // Each 15-byte row has a U16 event ID, three zero U32 fields and a zero detail count.
            // The final U8 extra count is also zero.
            ushort[] events=[4171,2554,2156,266,2535,414,2284,462,482,2449];
            var visibility=new byte[2+15*events.Length+1];
            BinaryPrimitives.WriteUInt16LittleEndian(visibility,(ushort)events.Length);
            for(int i=0;i<events.Length;i++)
                BinaryPrimitives.WriteUInt16LittleEndian(visibility.AsSpan(2+15*i),events[i]);
            Check.Equal((byte)0,packets[0].Class);Check.Equal((ushort)108,packets[0].Opcode);Check.Bytes(visibility,packets[0].Body);
            // The unchanged frozen event menu is published once per selection;
            // the confirmation keeps the ordinary ACK/Mode1 synchronization.
            await LocalEntryTests.Send(socket,120,[],++sequence);
            await LocalEntryTests.ReadExpected(socket,1,120,sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);
            Check.Equal(LocalEntryPhase.TownReady,Account.Phase);return packets;
        }
        public async Task Camp(Socket socket,ushort sequence)
        {
            await LocalEntryTests.Send(socket,36,NpcTown(Definition.Town.Camp,Definition.Town.Seria,Definition.Town.CampNpc),sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,36,sequence)).Body);
            var camp=await LocalEntryTests.ReadExpected(socket,0,24,sequence);Check.Equal((byte)135,camp.Body[0]);Check.Equal((byte)0,camp.Body[1]);
        }
        public async Task ReenterCamp(Socket socket, ushort sequence)
        {
            Check.Equal(Definition.Town.Seria, LocalTownRules.Point(Character));
            await LocalEntryTests.Send(socket, 1918, [], sequence);
            Check.Bytes(new byte[3], (await LocalEntryTests.ReadExpected(socket, 1, 1918, sequence)).Body);
            await Camp(socket, checked((ushort)(sequence + 1)));
        }
        public async Task Authorize(Socket socket,ushort sequence)
        {
            int mailCount=Character.Gameplay.Mailbox.Mails.Length;
            await LocalEntryTests.Send(socket,1918,[],sequence);
            await LocalEntryTests.ReadExpected(socket,0,13,sequence);await LocalEntryTests.ReadExpected(socket,0,2055,sequence);await LocalEntryTests.ReadExpected(socket,0,5,sequence);
            var grant=await LocalEntryTests.ReadExpected(socket,1,1918,sequence);Check.Equal(15,grant.Body.Length);Check.Equal((byte)1,grant.Body[0]);
            Check.True(grant.Body.AsSpan(5).IndexOfAnyExcept((byte)0)<0);
            if(Character.Gameplay.Mailbox.Mails.Length>mailCount)
            {await LocalEntryTests.ReadExpected(socket,0,97,sequence);await LocalEntryTests.ReadExpected(socket,0,99,sequence);}
            await MailBarrier(socket,sequence);
        }
        public async Task CancelSelector(Socket socket,ushort sequence)
        {
            string gameplay=JsonSerializer.Serialize(Character.Gameplay);
            // Town entry saved the character position. Compare against the
            // qualified durable asset revision, rather than its older cache.
            string assets=JsonSerializer.Serialize(await Store.ReadAssetsAsync(Account,default));
            await Authorize(socket,sequence);Check.Equal(LocalDungeonPhase.Selecting,Run.Phase);
            await LocalEntryTests.Send(socket,132,[],++sequence);
            await LocalEntryTests.ReadExpected(socket,0,23,sequence);await LocalEntryTests.ReadExpected(socket,0,24,sequence);
            Check.Equal(LocalDungeonPhase.Idle,Run.Phase);Check.Equal(LocalFateState.Empty,Owner.Snapshot.Get<LocalFateState>()!);
            Check.True(Owner.Snapshot.Get<LocalTownRecovery>()!.Current(Account));
            Check.Equal(gameplay,JsonSerializer.Serialize(Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(Assets));
            await LocalEntryTests.Send(socket,1918,[],++sequence);
            Check.Bytes(new byte[3],(await LocalEntryTests.ReadExpected(socket,1,1918,sequence)).Body);
            await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(Definition.Town.Camp.X,Definition.Town.Camp.Y,5),++sequence);
            await Until(socket,0,120,sequence);Check.True(!Owner.Snapshot.Get<LocalTownRecovery>()!.Current(Account));
            Check.Equal(LocalFateState.Empty,Owner.Snapshot.Get<LocalFateState>()!);
        }
        public async Task EnterRun(Socket socket,ushort sequence,bool select=false)
        {
            var progressionBefore=Character.Gameplay.Progression;
            await Authorize(socket,sequence);
            if(select)
            {await LocalEntryTests.Send(socket,15,new byte[4],++sequence);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,sequence)).Body);}
            // Rejected C16 must not switch scene or publish a run. This also
            // catches an incorrectly sent N27 before the rejection ACK.
            var rejected=EnterBody(Definition.DungeonId);rejected[4]=1;
            var stateBefore=Run;long revisionBefore=Character.Revision;
            await LocalEntryTests.Send(socket,16,rejected,++sequence);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
            Check.Equal(stateBefore,Run);Check.Equal(revisionBefore,Character.Revision);
            await LocalEntryTests.Send(socket,16,EnterBody(Definition.DungeonId),++sequence);
            // Native C1918 -> C16 skips ordinary C15, so accepted entry must
            // prepare scene2 before N28/N29. Read all eight frames strictly.
            Check.Bytes(new byte[47],(await LocalEntryTests.ReadExpected(socket,0,27,sequence)).Body);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
            Check.Bytes([1,(byte)Character.Id,(byte)(Character.Id>>8),1],
                (await LocalEntryTests.ReadExpected(socket,0,3,sequence)).Body);
            var info=await LocalEntryTests.ReadExpected(socket,0,28,sequence);Check.Equal(36,info.Body.Length);Check.Equal((byte)11,info.Body[18]);
            Check.Equal(Definition.DungeonId,BinaryPrimitives.ReadUInt32LittleEndian(info.Body));
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,0,1774,sequence)).Body);
            Check.Bytes(new byte[]{1,125,4,0,0,0,0,0,0,0,0,0,0,0,0,0,0},(await LocalEntryTests.ReadExpected(socket,0,473,sequence)).Body);
            Check.Bytes(new byte[]{1,0,125,4,0,0},(await LocalEntryTests.ReadExpected(socket,0,475,sequence)).Body);
            var layered=await LocalEntryTests.ReadExpected(socket,0,29,sequence);Check.Equal(65,layered.Body.Length);
            Check.Equal((byte)1,layered.Body[13]);Check.Equal((byte)2,layered.Body[18]);Check.Equal(400005147U,BinaryPrimitives.ReadUInt32LittleEndian(layered.Body.AsSpan(14)));
            for(int index=0;index<2;index++)
            {
                int offset=19+21*index;Check.Equal((ushort)(Run.ActorFirst+index),BinaryPrimitives.ReadUInt16LittleEndian(layered.Body.AsSpan(offset+6)));
                Check.Equal(index==0?407003951U:500000186U,BinaryPrimitives.ReadUInt32LittleEndian(layered.Body.AsSpan(offset+8)));
                Check.Equal((byte)100,layered.Body[offset+12]);
                Check.Equal(100U,BinaryPrimitives.ReadUInt32LittleEndian(layered.Body.AsSpan(offset+16)));
            }
            Check.Equal(LocalDungeonPhase.Loading,Run.Phase);
            Check.Equal(progressionBefore,Character.Gameplay.Progression);
            var firstRun=Run.RunId;long revision=Character.Revision;
            await LocalEntryTests.Send(socket,16,EnterBody(Definition.DungeonId),++sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
            Check.Equal(firstRun,Run.RunId);Check.Equal(revision,Character.Revision);
            // The next expected frame is ACK37: any replayed preparation/buff/map
            // notice would fail the strict reader instead of resetting the scene.
            await LocalEntryTests.Send(socket,37,new byte[8],++sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,sequence)).Body);
            await LocalEntryTests.ReadExpected(socket,0,37,sequence);await LocalEntryTests.ReadExpected(socket,0,30,sequence);await LocalEntryTests.ReadExpected(socket,0,3,sequence);
            Check.Equal(LocalDungeonPhase.Ready,Run.Phase);
        }
        public async Task<WirePacket?> Node(Socket socket,int phase,int node,ushort sequence,bool expectGround=false)
        {
            await LocalEntryTests.Send(socket,1919,FateRulesTests.Node(phase,node).CompleteBody.ToArray(),sequence);
            var ground=expectGround?await LocalEntryTests.ReadExpected(socket,0,40,sequence):null;
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1919,sequence)).Body);await LocalEntryTests.ReadExpected(socket,0,2055,sequence);
            return ground;
        }
        public async Task AuxiliaryReports(Socket socket,ushort sequence,bool active)
        {
            string gameplay=JsonSerializer.Serialize(Character.Gameplay),assets=JsonSerializer.Serialize(Assets);
            long revision=Character.Revision,shared=Account.AssetRevision;var runId=Run.RunId;
            int responses=Sink.Memory.Traces.Count(trace=>trace.Outcome=="Sent" && trace.Opcode is 46 or 69 or 70 or 71 or 117 or 449 or 1929 or 1930);
            ushort[] opcodes=active?[46,69,70,71,117,449,1929,1930]:[449,1929,1930];
            foreach(ushort opcode in opcodes)
            {
                // The ordinary-shaped bodies make the pre-fix settlement
                // routes usable. Other event payloads remain opaque reports.
                byte[] body=opcode switch {46=>new byte[42],69 or 70=>[],71=>[0],117=>new byte[39],_=>[0xA5,0x5A,0xFF]};
                await LocalEntryTests.Send(socket,opcode,body,sequence++);
            }
            var ping=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(13),0x78563412);
            await LocalEntryTests.Send(socket,1715,ping,sequence);
            Check.Bytes(Convert.FromHexString("0112345678"),(await LocalEntryTests.ReadExpected(socket,1,1715,sequence++)).Body);
            if(active)
            {
                await LocalEntryTests.Send(socket,18,Convert.FromHexString("00000000010000000000000000000000"),sequence);
                Check.Bytes(Convert.FromHexString("010400000008001800"),(await LocalEntryTests.ReadExpected(socket,1,18,sequence)).Body);
            }
            Check.True(Owner.Snapshot.Active);Check.Equal(runId,Run.RunId);
            Check.Equal(gameplay,JsonSerializer.Serialize(Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(Assets));
            Check.Equal(revision,Character.Revision);Check.Equal(shared,Account.AssetRevision);
            Check.Equal(responses,Sink.Memory.Traces.Count(trace=>trace.Outcome=="Sent" && trace.Opcode is 46 or 69 or 70 or 71 or 117 or 449 or 1929 or 1930));
        }
        public async Task Refused(Socket socket,ushort opcode,byte[] body,byte[] expected,ushort sequence)
        {
            string gameplay=JsonSerializer.Serialize(Character.Gameplay),assets=JsonSerializer.Serialize(Assets);
            string dungeon=JsonSerializer.Serialize(Run),fate=JsonSerializer.Serialize(Owner.Snapshot.Get<LocalFateState>());
            long revision=Character.Revision,shared=Account.AssetRevision;
            var durableBefore=await Store.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,default);
            await LocalEntryTests.Send(socket,opcode,body,sequence);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,opcode,sequence)).Body);
            // A processed heartbeat detects extra success projections and
            // proves the refused request left this same connection usable.
            var ping=new byte[17];BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(13),0x78563412);
            await LocalEntryTests.Send(socket,1715,ping,++sequence);
            Check.Bytes(Convert.FromHexString("0112345678"),(await LocalEntryTests.ReadExpected(socket,1,1715,sequence)).Body);
            var durableAfter=await Store.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,default);
            Check.Equal(JsonSerializer.Serialize(durableBefore),JsonSerializer.Serialize(durableAfter));
            Check.Equal(gameplay,JsonSerializer.Serialize(Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(Assets));
            Check.Equal(dungeon,JsonSerializer.Serialize(Run));Check.Equal(fate,JsonSerializer.Serialize(Owner.Snapshot.Get<LocalFateState>()));
            Check.Equal(revision,Character.Revision);Check.Equal(shared,Account.AssetRevision);Check.True(Owner.Snapshot.Active);
        }
        public async Task ReadPickup(Socket socket,ushort sequence,bool replay=false)
        {
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,sequence)).Body);
            if(!replay)Check.Equal(19,(await LocalEntryTests.ReadExpected(socket,0,39,sequence)).Body.Length);
            var collection=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)44,collection.Body[0]);Check.Equal(156,collection.Body.Length);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(collection.Body.AsSpan(1)));await LocalEntryTests.ReadExpected(socket,0,2055,sequence);
        }
        public async Task<byte[]> Result(Socket socket,ushort sequence,byte[]? body=null)
        {
            int mailCount=Character.Gameplay.Mailbox.Mails.Length;
            await LocalEntryTests.Send(socket,1894,body??new byte[16],sequence);var result=await LocalEntryTests.ReadExpected(socket,1,1894,sequence);
            await LocalEntryTests.ReadExpected(socket,0,2055,sequence);
            if(Character.Gameplay.Mailbox.Mails.Length>mailCount)
            {
                await LocalEntryTests.ReadExpected(socket,0,97,sequence);
                Check.Bytes([(byte)Character.Gameplay.Mailbox.Mails.Length,0],(await LocalEntryTests.ReadExpected(socket,0,99,sequence)).Body);
            }
            await MailBarrier(socket,sequence);return result.Body;
        }
        private static async Task MailBarrier(Socket socket,ushort sequence)
        {
            ushort barrier=checked((ushort)(sequence+2000));
            await LocalEntryTests.Send(socket,120,[],barrier);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,barrier)).Body);
        }
        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            try
            {
                if(Server is not null)
                {
                    await Server.DisposeAsync();
                    Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(session=>session.Completion.IsCompleted));
                }
            }
            finally
            {
                try{Entry?.Dispose();}
                finally
                {
                    try{await Sink.DisposeAsync();}
                    finally
                    {
                        try{await Lease.DisposeAsync();}
                        finally{await Database.DisposeAsync();}
                    }
                }
            }
        }
    }
    private sealed class FailSendHandler(Network fixture,IFrameHandler inner) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // A real TCP request reaches the actual Fate handler and commits;
            // only its outbound transport delegate is replaced for one result.
            if(fixture.FailResultSend && packet.Opcode==1894)
            {fixture.FailResultSend=false;context=context with {SendAsync=(_,_)=>ValueTask.FromException(new IOException("Injected Fate result ACK send failure after COMMIT"))};}
            if(fixture.FailBoxSend && packet.Opcode==160)
            {fixture.FailBoxSend=false;context=context with {SendAsync=(_,_)=>ValueTask.FromException(new IOException("Injected Fate box ACK send failure after COMMIT"))};}
            if(fixture.FailReturnSend && packet.Opcode==42)
            {fixture.FailReturnSend=false;context=context with {SendAsync=(_,_)=>ValueTask.FromException(new IOException("Injected Fate abandonment ACK send failure after COMMIT"))};}
            return inner.HandleAsync(packet,context,token);
        }
    }
    private sealed class DiagnosticTap(string path) : IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,1);public MemorySink Memory {get;}=new();
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token){await Memory.RecordAsync(trace,token);await _file.RecordAsync(trace,token);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
}
