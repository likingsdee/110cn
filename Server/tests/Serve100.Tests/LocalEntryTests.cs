using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Real loopback TCP with synthetic resource templates; these tests do not observe the DNF UI.</summary>
internal static partial class LocalEntryTests
{
    // Recorded job0/job2 options; test identities and complete vectors are independently synthetic.
    private static readonly byte[] KnownCreateOptions=[0,0,0,0,0,0,255,0,1,0,0,0];
    private static readonly byte[] SyntheticExit=ProtocolTests.Sample("synthetic_C2S_exit.bin");
    private static readonly byte[] SyntheticQuestRequest=ProtocolTests.Sample("synthetic_C2S_quest.bin");
    private static readonly byte[] SyntheticQuestFailure=ProtocolTests.Sample("synthetic_S2C_quest_failure.bin");
    private static readonly byte[] SyntheticSceneComplete=ProtocolTests.Sample("synthetic_S2C_scene_complete.bin");
    private static readonly byte[] SyntheticActorRemove=ProtocolTests.Sample("synthetic_S2C_actor_remove.bin");
    private static readonly byte[] Bootstrap=Convert.FromHexString("002400000001");
    private const string SyntheticChannelScript="[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native login ACK1 follows C1 and fences replay without readmission",NativeLoginRequestOrdering);
        yield return("Native login real TCP waits for C1 and returns its matching ACK1",NativeLoginTcpOrdering);
        yield return("Local entry name lookup default store reads current names and fences retired identities",NameLookupFallback);
        foreach(var test in CharacterInspectionCases())yield return test;
        foreach(var test in LocalClientPreferenceTests.Cases())yield return test;
        yield return("Native channel clock rejects truncated identities and preserves unrelated actor fields",NativeClockVectors);
        yield return("Hotkeys native vectors and malformed length boundaries",HotkeyVectors);
        yield return("Game options native vectors and malformed save boundaries",GameOptionVectors);
        yield return("Quick chat native two-block ten-slot vectors and malformed save boundaries",QuickChatVectors);
        yield return("Local entry duplicate town coordinates reuse the published snapshot without another write",DuplicatePosition);
        yield return("Completed native C120 marks ordinary town channel ready for commerce",TownChannelReadyAfterNativeOpening);
        yield return("Local entry character and ordinary channel selection reset saved room position to the resource home before movement",RoomCenterSelection);
        yield return("Local entry independent synthetic exit frame and source-defined create tail boundaries",Vectors);
        yield return("Local entry synthetic scene124 actor9 complete frames CRC and independent field bounds",SceneControlVectors);
        yield return("Local entry synthetic complete quest31 request refusal CRC and native failure view",QuestRejectionVectors);
        yield return("Local entry synthetic Chinese actor modes independently consume complete native fields",ActorLayouts);
        yield return("Local entry native town bar cache projects owned condition without changing actor health fields",TownBarProjection);
        if(!string.IsNullOrWhiteSpace(Program.ExternalFixtures))
        {
            yield return("External local entry scene flags precede mode0 and captured nonempty wear consumes complete fields",CapturedActorLayouts);
            yield return("External original retry quest31 complete request and refusal remain independent bytes",ExternalQuestPair);
            yield return("External three original scene124 actor9 pairs match selected actor and precede town scene",CapturedSceneControls);
        }
        yield return("Local entry synthetic native PVF index raw5 bounds and source path semantics",SyntheticIndex);
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Local entry name lookup TCP uses one fenced query and preserves names phases and retired owners",NameLookupTcp);
        foreach(var test in LocalClientPreferenceTests.MySqlCases())yield return test;
        yield return("Party leave native request TCP replay preserves town facts and rejects active or retired owners",PartyLeaveTcp);
        yield return("Native channel clock real TCP admission reconnect and all published identities precede ACK1",NativeClockConnections);
        yield return("Hotkeys TCP save reconnect replace duplicate and character isolation",HotkeyRoundTrip);
        yield return("Hotkeys prepare COMMIT rollback and retired owner fence",HotkeyRollback);
        yield return("Game options TCP save reconnect disable and duplicate preserve character",GameOptionRoundTrip);
        yield return("Game options prepare COMMIT rollback and retired owner fence",GameOptionRollback);
        yield return("Quick chat TCP two-block save missing options deferred restore duplicate and reconnect",QuickChatRoundTrip);
        yield return("Quick chat prepare COMMIT rollback and retired owner preserve both blocks",QuickChatRollback);
        yield return("Quick chat MySQL cold account isolation stale-half and cross-field atomicity",QuickChatIsolation);
        yield return("Local entry duel195 native vectors and real TCP preflight repeats preserve character and connection",DuelChannelInfo);
        yield return("Local entry duel195 retired owner cannot send a late selector reply",DuelChannelInfoStale);
        yield return("Local entry duel channels auto select both lobbies and return without changing saved town",DuelChannelsRoundTrip);
        yield return("Local entry duel channels reject characters below native level gate",DuelChannelLevelGate);
        yield return("Local entry AI arcade button TCP navigation repeats and rejects invalid origins without saving character",DuelArcadeEntrance);
        yield return("Local entry duel room exits follow PVF roads replay and reject invalid or active battle transfers without saving",DuelRoomExits);
        yield return("Local entry AI arcade three difficulties complete native room round and leave flow",ArcadeBattleRoundTrip);
        yield return("Local entry AI arcade invalid reports and unavailable owners preserve durable facts",ArcadeBattleRejected);
        yield return("Local entry AI arcade retired owner cannot publish late room creation",ArcadeBattleStale);
        yield return("Local entry duel practice main lobby TCP creates repeats leaves and reenters without a quest or saved changes",DuelPracticeLobby);
        yield return("Local entry real TCP scene controls require current selected owner and never repeat on synchronization",SceneControlOwners);
        yield return("Local entry real TCP pending quest rejection preserves all rows and owner references in order",QuestRejectionTcp);
        yield return("Local entry real TCP invalid and unselected exited quest requests never reply or mutate characters",QuestRejectionInvalid);
        yield return("Local entry late quest lease read cannot reply or publish after TCP owner replacement",QuestRejectionStale);
        yield return("C8 character inspection real TCP returns native mode3 and preserves the selected owner",CharacterInspectionTcp);
        yield return("Local entry real TCP Chinese actor synchronization and exit follow native sequence",ActorSynchronization);
        yield return("Local entry real TCP channel account create select town exit reconnect and restart",RoundTrip);
        yield return("Default local channels register every advertised endpoint and repeated native directory requests keep the login connected",DefaultChannelDirectory);
        yield return("Local entry real TCP split and coalesced requests preserve order and complete diagnostics",SplitAndCoalesced);
        yield return("Local entry real TCP invalid names options jobs and phases leave characters unchanged",Invalid);
        yield return("Local entry male gunner native create tail accepts available name and preserves duplicate rejection on reconnect",GunnerCreate);
        yield return("Local entry source-derived empty roster probe rejects once with original sample PENDING",EmptyRosterProbe);
        yield return("Local entry real TCP 32 slots dense roster indices and fixed local database ownership",CapacityAndRosterOwnership);
        yield return("Local entry MySQL create prepare and definite pre-COMMIT failures roll back owner publication",CreateRollback);
        yield return("Local entry MySQL definite pre-COMMIT failure preserves memory and durable coordinates",PositionRollback);
        yield return("Local entry committed create reply failure restores data on TCP reconnect",CommittedSendFailure);
        yield return("Local entry replacement TCP owner rejects a canceled late prepared position",Replacement);
        yield return("Local entry bounded receive batch peer close and server stop join owners and release ports",Lifecycle);
    }

    private static Task Vectors()
    {
        var original=PacketCodec.Decode(SyntheticExit,TransportKind.Game,PacketDirection.ClientToServer);
        Check.Equal((ushort)3,original.Opcode);Check.Equal((ushort)2013,original.Sequence);
        Check.Equal((byte)0,LocalEntryPackets.ReadExitRequest(original.Body).Reason);
        Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(SyntheticExit.AsSpan(7)),IndependentCrc(SyntheticExit.AsSpan(11)));
        byte[] body=CreateBody("ENTRYA",options:KnownCreateOptions);var create=LocalEntryPackets.ReadCreateRequest(body);
        Check.Equal((byte)0,create.Job);Check.Equal("ENTRYA",create.Name);Check.Bytes(KnownCreateOptions,create.Options);
        for(byte job=0;job<16;job++)
        {
            Check.True(LocalEntryPackets.IsSupportedCreateOptions(job,create.Options));
            Check.True(LocalEntryPackets.IsSupportedCreateOptions(job,[]));
            for(int i=0;i<KnownCreateOptions.Length;i++)
            {
                var invalid=(byte[])KnownCreateOptions.Clone();if(i==8)invalid[i]=6;else invalid[i]^=1;
                Check.True(!LocalEntryPackets.IsSupportedCreateOptions(job,invalid));
            }
            for(byte grow=0;grow<=5;grow++)
            {
                var options=(byte[])KnownCreateOptions.Clone();options[8]=grow;
                Check.Equal(grow,LocalEntryPackets.ReadCreateGrowType(job,options));
            }
            Check.Equal((byte)0,LocalEntryPackets.ReadCreateGrowType(job,[]));
            Check.True(!LocalEntryPackets.IsSupportedCreateOptions(job,KnownCreateOptions[..^1]));
            Check.True(!LocalEntryPackets.IsSupportedCreateOptions(job,KnownCreateOptions.Concat(new byte[]{0}).ToArray()));
        }
        foreach(byte job in new byte[]{16,255})
        {Check.True(!LocalEntryPackets.IsSupportedCreateOptions(job,KnownCreateOptions));Check.True(!LocalEntryPackets.IsSupportedCreateOptions(job,[]));}
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadExitRequest([]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadExitRequest([0,0]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadCreateRequest([0,31,0,0,0]));
        Check.Equal((ushort)376,LocalEntryPackets.SceneIndexInitializeOpcode);
        Check.Bytes([0,0,0],LocalEntryPackets.SceneIndexInitialize());
        return Task.CompletedTask;
    }
    private static Task SceneControlVectors()
    {
        Check.Equal("3B0E8D1017FF30768B61E6BFD7704E6F88E59C8DA182CC78EE820A08279A4292",HashBytes(SyntheticSceneComplete));
        Check.Equal("F1BC0C451BC1FE43B5B8BA7AE60F634AC49ED1A70287CE47EA7379477155F168",HashBytes(SyntheticActorRemove));
        foreach(var (raw,opcode,length,sequence) in new[]{(SyntheticSceneComplete,(ushort)124,16,(ushort)2124),(SyntheticActorRemove,(ushort)9,26,(ushort)2009)})
        {
            Check.Equal(length,raw.Length);Check.Equal((byte)0,raw[0]);Check.Equal(opcode,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)));
            Check.Equal(length,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));Check.Equal(sequence,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(11)));
            Check.Equal((byte)0,raw[15]);Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);Expect(packet,0,opcode);Check.Bytes(raw[16..],packet.Body);
        }
        Check.Equal((ushort)124,LocalEntryPackets.SceneCompleteOpcode);Check.Equal((ushort)9,LocalEntryPackets.ActorDisplayOpcode);
        Check.Bytes([],SyntheticSceneComplete[16..]);Check.Bytes([],LocalEntryPackets.SceneComplete());
        Check.Equal((ushort)55,ReadActorRemove(SyntheticActorRemove[16..]));
        // Synthetic DTOs test U16 width and shared projection validation. They
        // are not captured actor bodies or a general multi-actor display parser.
        var character=new LocalCharacterView(55,"测试",0,1,0,1,new byte[92],true);
        Check.Bytes(SyntheticActorRemove[16..],LocalEntryPackets.ActorDisplayRemove(character));
        foreach(ushort id in new ushort[]{1,255,256,65535})
        {
            var body=LocalEntryPackets.ActorDisplayRemove(character with {Id=id});Check.Equal(10,body.Length);
            Check.Equal(id,ReadActorRemove(body));Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)));
        }
        foreach(var invalid in new[]{character with {Id=0},character with {Job=16},character with {Level=0},
            character with {Stats=new byte[91]},character with {Stats=new byte[93]},character with {FatigueUsed=157},character with {Name="BAD NAME"}})
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.ActorDisplayRemove(invalid));
        Check.Throws<InvalidDataException>(()=>ReadActorRemove(SyntheticActorRemove[16..^1]));
        Check.Throws<InvalidDataException>(()=>ReadActorRemove([..SyntheticActorRemove[16..],0]));
        foreach(int offset in new[]{0,2,4,6,7,8,9})
        {
            byte[] changed=SyntheticActorRemove[16..];changed[offset]=offset is 0 or 2 or 4 or 9?(byte)0:(byte)1;
            Check.Throws<InvalidOperationException>(()=>ReadActorRemove(changed));
        }
        return Task.CompletedTask;
    }
    private static ushort ReadActorRemove(byte[] body)
    {
        // Fixed fae Display(c,true): U16 count, U16 fixed9999, U16 actor,
        // Z3, U8 action3. Consume to End; no inferred quest/gear fields.
        var reader=new ActorCursor(body);reader.Word(1);reader.Word(9999);ushort id=reader.U16();Check.True(id>0);
        reader.Zero(3);reader.Byte(3);reader.End();return id;
    }
    private static Task CapturedSceneControls()
    {
        // OriginalReadonly: only the two JSONs already in the explicit33-file
        // contract. All three pairs were independently matched to complete
        // original pcap payloads; no private actor frame is embedded/copied.
        using var retry=EvidenceTests.Json("retry-decoded-frames.json");using var first=EvidenceTests.Json("first-decoded-frames.json");
        foreach(var (document,start,complete,display,completeSha,displaySha) in new[]{
            (retry,172,230,232,"A88EC475C4CA69492B2053015338A5C2CD86414E0CC33C4C65E8E226254268A5","2DAF50FFAF5A24D22EABD5E024FCEE1EF09813BF45E959ED22CDE34E1C3EB429"),
            (retry,390,448,450,"C5F61938AAB2125D9796381C2EC370EC2D61016D3CC8F68B2CF28FE69691CCD4","30577E640661DD439F660A1AAF316F3294152E37F05A3062687E96F39EEDAC6F"),
            (first,805,863,865,"420BE96BF39C870CE3B9815867DE52D421135DDDAAC2268378A47D5683642D45","DEA74A814EC727CED3043C413DE8F97AE794144400FF977097EF10C9115B38E3")})
        {
            var rows=document.RootElement.EnumerateArray().ToArray();
            int Index(int number)=>Array.FindIndex(rows,x=>x.GetProperty("pcap_packets").EnumerateArray().Any(n=>n.GetInt32()==number));
            int startIndex=Index(start),completeIndex=Index(complete),displayIndex=Index(display);
            Check.True(startIndex>=0 && completeIndex>startIndex && displayIndex==completeIndex+1 && displayIndex+1<rows.Length);
            Check.Bytes([],OriginalBody(rows[completeIndex],124));byte[] body=OriginalBody(rows[displayIndex],9);ushort actor=ReadActorRemove(body);
            Check.Equal((ushort)14,actor);Check.Equal(completeSha,HashBytes(Convert.FromHexString(rows[completeIndex].GetProperty("frame").GetString()!)));
            Check.Equal(displaySha,HashBytes(Convert.FromHexString(rows[displayIndex].GetProperty("frame").GetString()!)));
            Check.Equal(rows[completeIndex].GetProperty("tcp_stream").GetInt32(),rows[displayIndex].GetProperty("tcp_stream").GetInt32());
            Check.Equal(rows[completeIndex].GetProperty("stream_offset").GetInt32()+16,rows[displayIndex].GetProperty("stream_offset").GetInt32());
            Check.Equal(rows[displayIndex].GetProperty("stream_offset").GetInt32()+26,rows[displayIndex+1].GetProperty("stream_offset").GetInt32());
            Check.Bytes([0,0],OriginalBody(rows[displayIndex+1],120));
            int town=Array.FindIndex(rows,displayIndex+1,x=>x.GetProperty("direction").GetString()=="S2C" && x.GetProperty("opcode").GetInt32()==24);
            Check.True(town>displayIndex);Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(OriginalBody(rows[town],24).AsSpan(4)));
            int modes=0;
            for(int index=startIndex;index<completeIndex;index++)
            {
                var row=rows[index];if(row.GetProperty("direction").GetString()!="S2C" || row.GetProperty("opcode").GetInt32()!=2)continue;
                byte[] actorBody=OriginalBody(row,2);byte mode=actorBody[0];Check.True(mode is 0 or 1);
                Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(actorBody.AsSpan(mode==0?76:21)));modes++;
            }
            Check.Equal(3,modes); // mode0, minimal mode1, full mode1 in fixed fae capture
        }
        return Task.CompletedTask;
    }
    private static async Task SceneControlOwners()
    {
        // No selected owner: neither synchronization entry may initialize or
        // project a scene, in Authenticated or empty CharacterList phase.
        foreach(bool listed in new[]{false,true})foreach(ushort opcode in new ushort[]{120,143})
        {
            await using var f=await Fixture.Create();using var client=await Open(f);if(listed)await List(client);
            var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            await Send(client,opcode,opcode==143?Bootstrap:[],60);await Eof(client);await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>());Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            Check.Equal(0,SceneSent(f,124));Check.Equal(0,SceneSent(f,9));
        }
        LeaseReadGateStore? gate=null;await using var fixture=await Fixture.Create(storeFactory:s=>gate=new(s));using var old=await Open(fixture);
        await List(old);ushort id=await Create(old,"SCENEOWNER",2);
        await Send(old,4,[0,0],3);await ReadExpected(old,1,4,3);await ReadExpected(old,0,1378,3);
        var retired=fixture.GameSessions.Last();var selected=retired.Snapshot.Get<LocalAccountSnapshot>()!;
        int prepared=gate!.PreparedWrites;gate.Arm();Socket? replacement=null;
        try
        {
            await Send(old,120,[],4);await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));replacement=await Client(fixture.Server.GamePort);
            await Check.Eventually(()=>!retired.Snapshot.Active);Check.True(!retired.Completion.IsCompleted);
            Check.Equal(prepared,gate.PreparedWrites);AssertQuestState(retired,selected);Check.Equal(0,SceneSent(fixture,124));Check.Equal(0,SceneSent(fixture,9));
        }
        finally{gate.Release.TrySetResult();}
        using var current=replacement ?? throw new InvalidOperationException("Replacement connection was not created");
        await retired.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Eof(old);
        await ReadLogin(current,fixture.Server.GamePort);await List(current);await EnterTown(current,2,id,bootstrapFirst:true);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await retired.SubmitAsync(new LocalTownSyncCommand()));
        AssertQuestState(retired,selected);Check.Equal(0L,Scalar(fixture.Database,"SELECT revision FROM local_entry_characters"));
        // Every extra120/143 replies only. A later31 rejection is an ordered
        // send barrier, so an incorrectly repeated124/9 cannot hide buffered.
        byte[] batch=Frame(120,[],40).Concat(Frame(143,Bootstrap,41)).Concat(Frame(120,[],42))
            .Concat(Frame(143,Bootstrap,43)).Concat(Frame(31,QuestBody(3145),44)).ToArray();
        await CounterTests.Write(current,batch);
        Check.Bytes([0,0],(await ReadExpected(current,1,120,40)).Body);Check.Bytes([1,0],(await ReadExpected(current,1,143,41)).Body);
        Check.Bytes([0,0],(await ReadExpected(current,1,120,42)).Body);Check.Bytes([1,0],(await ReadExpected(current,1,143,43)).Body);
        AssertQuestFailure(await ReadExpected(current,1,31,44));
        await Check.Eventually(()=>SceneSent(fixture,124)==1 && SceneSent(fixture,9)==1);
        foreach(var trace in fixture.Sink.Traces.Where(t=>t.Outcome=="Sent" && t.Class==0 && t.Opcode is 124 or 9))
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(trace.Raw.AsSpan(11))); // new owner's first143
        await Send(current,3,[0],45);Check.Bytes([1,0,0,0,0],(await ReadExpected(current,1,3,45)).Body);
        await Send(current,120,[],46);await Eof(current);await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        Check.Equal(1,SceneSent(fixture,124));Check.Equal(1,SceneSent(fixture,9));
    }
    private static int SceneSent(Fixture fixture,ushort opcode)=>fixture.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Class==0 && t.Opcode==opcode);
    private static Task ActorLayouts()
    {
        // Synthetic values, including unsigned/signed boundary markers. The
        // independent layout comes from fixed fae508c CharacterPackets and
        // NativeEquipmentFields; these bytes are not an actual client capture.
        var stats=new LocalStatsView(0x01020304,0x10203040,65535,2,3,4,-1,short.MinValue,short.MaxValue,-2,
            0x11223344,65535,1,0x55667788,2,3,4,5,0x99AABBCC);
        byte[] expected=Convert.FromHexString("0403020140302010FFFF020003000400FFFF0080FF7FFEFF"
            +new string('0',72)+"44332211FFFF0100887766550200030004000500CCBBAA9964"+new string('0',14));
        Check.Equal(92,expected.Length);Check.Bytes(expected,LocalEntryPackets.Stats(stats));
        Check.Equal(stats,ReadActorStats(expected));
        var character=new LocalCharacterView(513,"测试",0,1,0,1,expected,true,Experience:0x12345678);
        byte[][] bodies=[LocalEntryPackets.Mode0(character),LocalEntryPackets.Mode1(character),LocalEntryPackets.Mode3(character)];
        byte[] modes=[0,1,3];int[] lengths=[459,168,177];
        for(int i=0;i<bodies.Length;i++)
        {
            Check.Equal(lengths[i],bodies[i].Length);var actor=WalkActor(bodies[i],modes[i]);
            Check.Equal(character.Id,actor.Id);
            if(modes[i]==0){Check.Equal("测试",actor.Name);Check.Equal(4,actor.NameBytes);Check.Equal((byte)0,actor.Job);Check.Equal((byte)1,actor.Level);}
            else{Check.Equal(character.Experience,actor.Experience);Check.Bytes(expected,actor.Stats);}
            AssertEmptyActorBody(bodies[i],modes[i],character.Id,modes[i]==0?character.Name:null);
            Check.Throws<InvalidDataException>(()=>WalkActor(bodies[i][..^1],modes[i]));
            Check.Throws<InvalidDataException>(()=>WalkActor([..bodies[i],0],modes[i]));
        }
        var full=WalkActor(LocalEntryPackets.Mode1(character,true),1);Check.Equal((ushort)0,full.BuffSkill);
        byte[] corrupt=(byte[])bodies[0].Clone();BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(78),31);
        Check.Throws<InvalidDataException>(()=>WalkActor(corrupt,0));
        corrupt=(byte[])bodies[2].Clone();BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(23),93);
        Check.Throws<InvalidDataException>(()=>WalkActor(corrupt,3));
        return Task.CompletedTask;
    }

    private static async Task ActorSynchronization()
    {
        await using var fixture=await Fixture.Create();using var client=await Open(fixture);
        await List(client);ushort id=await Create(client,"测试",2);await EnterTown(client,3,id);
        // A repeat synchronization must reply only; an unexpected reset or
        // mode3 would be read instead of this next request's expected ACK.
        await Send(client,120,[],20);Check.Bytes([0,0],(await ReadExpected(client,1,120,20)).Body);
        await Send(client,3,[0],21);Check.Bytes([1,0,0,0,0],(await ReadExpected(client,1,3,21)).Body);
    }

    private static Task QuestRejectionVectors()
    {
        Check.Equal("70DC4F360B415AFBF2E03CC343CBC201C6304DCBC0F75B794FE972FB728D9952",HashBytes(SyntheticQuestRequest));
        Check.Equal("EB7CC217CE07ED44EACC1A0D4E0AAAD6BE89450A9928E61F74328B669D645471",HashBytes(SyntheticQuestFailure));
        foreach(var (raw,direction,length,sequence) in new[]{
            (SyntheticQuestRequest,PacketDirection.ClientToServer,17,(ushort)2031),
            (SyntheticQuestFailure,PacketDirection.ServerToClient,18,(ushort)2032)})
        {
            Check.Equal(length,raw.Length);Check.Equal((byte)1,raw[0]);Check.Equal((ushort)31,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)));
            Check.Equal(length,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));Check.Equal(sequence,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(11)));
            Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
            var packet=PacketCodec.Decode(raw,TransportKind.Game,direction);Expect(packet,1,31);Check.Equal(sequence,packet.Sequence);Check.Bytes(raw,packet.Raw);
        }
        var request=PacketCodec.Decode(SyntheticQuestRequest,TransportKind.Game,PacketDirection.ClientToServer);
        Check.Bytes([31,0,0xA4,0x09],request.Body);Check.Equal((ushort)2468,LocalEntryPackets.ReadQuestAcceptRequest(request.Body).QuestId);
        AssertQuestFailure(PacketCodec.Decode(SyntheticQuestFailure,TransportKind.Game,PacketDirection.ServerToClient));
        // SourceDerived: fixed fae ClientRequests.Quest also permits a two-byte
        // ID. Native producer032C9EA0 writes echo31 + ID; ACK consumer033976D0
        // clears pending state before testing result. No quest success is tested.
        foreach(ushort id in new ushort[]{1,3145,29999})
            foreach(bool echo in new[]{false,true})Check.Equal(id,LocalEntryPackets.ReadQuestAcceptRequest(QuestBody(id,echo)).QuestId);
        foreach(byte[] body in InvalidQuestBodies())Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadQuestAcceptRequest(body));
        return Task.CompletedTask;
    }
    private static Task ExternalQuestPair()
    {
        // OriginalReadonly: use the existing SHA-pinned 33-file input. This
        // checks provenance/order using fixed original hashes; public vectors are independently synthetic;
        // no additional file or private actor frame is required or copied.
        using var original=EvidenceTests.Json("retry-decoded-frames.json");var rows=original.RootElement.EnumerateArray().ToArray();
        int request=Array.FindIndex(rows,x=>x.GetProperty("pcap_packets").EnumerateArray().Any(n=>n.GetInt32()==252));
        int failure=Array.FindIndex(rows,x=>x.GetProperty("pcap_packets").EnumerateArray().Any(n=>n.GetInt32()==256));
        Check.True(request>=0 && failure>request,"Original request252 must precede refusal256");
        Check.Equal(rows[request].GetProperty("tcp_stream").GetInt32(),rows[failure].GetProperty("tcp_stream").GetInt32());
        foreach(var (index,direction,expected,body,header) in new[]{
            (request,"C2S","DE4B2D78DF1DD3693FA28495BA13B1EB3D3FC6C005DB9D3E7CF4797F4554D20C",new byte[]{31,0,0x49,0x0C},13),
            (failure,"S2C","B7FD080383C9E6F4892D0E7B2A2E8CBA5A1ACE30CB8C525B9DA7817B1FAD8AA3",new byte[]{0,0},16)})
        {
            var row=rows[index];Check.Equal(direction,row.GetProperty("direction").GetString());Check.Equal(31,row.GetProperty("opcode").GetInt32());
            byte[] raw=Convert.FromHexString(row.GetProperty("frame").GetString()!);Check.Equal(expected,HashBytes(raw));
            Check.Bytes(body,Convert.FromHexString(row.GetProperty("body").GetString()!));Check.Bytes(body,raw[header..]);
            Check.Equal(raw.Length,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
        }
        AssertQuestFailure(PacketCodec.Decode(Convert.FromHexString(rows[failure].GetProperty("frame").GetString()!),TransportKind.Game,PacketDirection.ServerToClient));return Task.CompletedTask;
    }
    private static void AssertQuestFailure(WirePacket reply)
    {
        Expect(reply,1,31);Check.Equal(18,reply.Raw.Length);Check.Bytes([0,0],reply.Body);Check.Equal((byte)0,reply.Raw[15]);
        byte[] before=(byte[])reply.Raw.Clone();var native=LauncherCompatibility.ReceiveView(reply);
        Check.Equal((ushort)31,native.NativeOpcode);Check.Bytes([0,0,0],native.Body);
        Check.Equal(1,native.Adaptations.Count);Check.Equal("LegacyFailureErrorU8ToU16",native.Adaptations[0]);
        var result=LauncherCompatibility.WireResult(reply);Check.Equal((byte)0,result.Result);Check.Equal<ushort?>((ushort)0,result.Error);Check.Bytes([],result.Payload);
        Check.Bytes(before,reply.Raw);Check.Bytes([0,0],reply.Body);
    }
    private static byte[] QuestBody(ushort id,bool echo=true)
    {byte[] body=new byte[echo?4:2];if(echo)BinaryPrimitives.WriteUInt16LittleEndian(body,31);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(body.Length-2),id);return body;}
    private static IEnumerable<byte[]> InvalidQuestBodies()
    {
        // Length, echoed opcode, and fixed fae ID bounds are independent rules.
        yield return [];yield return [31];yield return [31,0,1];yield return [31,0,1,0,0];
        yield return [32,0,1,0];yield return [0,0,1,0];
        foreach(ushort id in new ushort[]{0,30000,65535}){yield return QuestBody(id,false);yield return QuestBody(id,true);}
    }
    private static async Task QuestRejectionTcp()
    {
        LeaseReadGateStore? observed=null;await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));
        using var client=await Open(f);await List(client);ushort id=await Create(client,"QUESTA",2);
        await Send(client,4,[0,0],3);Check.Equal((byte)1,(await ReadExpected(client,1,4,3)).Body[0]);await ReadExpected(client,0,1378,3);
        var owner=f.GameSessions.Last();Check.Equal(LocalEntryPhase.Selected,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        await RejectBatch([Frame(31,QuestBody(3145),41),Frame(31,QuestBody(3145),42)],[41,42],split:false);
        await Send(client,120,[],4);await ReadInitialization(client,4,id);Check.Equal(LocalEntryPhase.TownLoading,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        await RejectBatch([Frame(31,QuestBody(3145),43)],[43],split:false);
        await Send(client,120,[],5);await ReadConfirmation(client,5);Check.Equal(LocalEntryPhase.TownReady,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        // The independent synthetic request is split byte-by-byte; its reply uses
        // this server's request sequence, independently of the fixture reply sequence.
        await RejectBatch([SyntheticQuestRequest],[2031],split:true);
        // Deliberately repeat the synthetic sequence and ID. Every request is
        // independently refused; this is not a shared deduplication policy.
        await RejectBatch([Frame(31,QuestBody(1,false),68),Frame(31,QuestBody(29999),69),SyntheticQuestRequest,SyntheticQuestRequest],[68,69,2031,2031],split:false);
        var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;
        var direct=await owner.SubmitAsync(new LocalRejectQuestCommand(3145));var outcome=(LocalEntryOutcome)direct.Outcome!;
        Check.Equal(LocalEntryStatus.PendingQuestRejected,outcome.Status);Check.True(!outcome.ApplyState);Check.Equal(0,outcome.StateChanges.Length);
        AssertQuestState(owner,before);Check.True(ReferenceEquals(before,outcome.State));Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
        foreach(ushort invalid in new ushort[]{0,30000,65535})
        {
            var result=(LocalEntryOutcome)(await owner.SubmitAsync(new LocalRejectQuestCommand(invalid))).Outcome!;
            Check.Equal(LocalEntryStatus.Invalid,result.Status);Check.Equal(0,result.StateChanges.Length);AssertQuestState(owner,before);
            Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
        }
        Check.Equal(8,f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Received"));
        await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Sent")==8);
        await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="PENDING_QuestRejected")==8);
        var rejections=f.Sink.Traces.Where(t=>t.Opcode==31 && t.Outcome=="PENDING_QuestRejected").ToArray();
        ushort[] refusedIds=[3145,3145,3145,2468,1,29999,2468,2468];
        for(int i=0;i<refusedIds.Length;i++)Check.Equal($"quest={refusedIds[i]}; not accepted; no state/database change",rejections[i].Detail);
        foreach(var trace in f.Sink.Traces.Where(t=>t.Opcode==31 && (t.Outcome is "Received" or "Sent")))
        {
            Check.True(trace.Connection.Length>0);Check.Equal((byte?)1,trace.Class);Check.True(trace.Time!=default);
            Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(trace.Raw.AsSpan(7)),IndependentCrc(trace.Raw.AsSpan(11)));
            if(trace.Outcome=="Sent")AssertQuestFailure(PacketCodec.Decode(trace.Raw,TransportKind.Game,PacketDirection.ServerToClient));
        }
        async Task RejectBatch(byte[][] frames,ushort[] sequences,bool split)
        {
            var state=owner.Snapshot.Get<LocalAccountSnapshot>()!;string database=DatabaseRows(f.Database);int prepared=observed!.PreparedWrites;
            byte[] merged=frames.SelectMany(x=>x).ToArray();
            if(split)foreach(byte value in merged)await CounterTests.Write(client,[value]);else await CounterTests.Write(client,merged);
            foreach(ushort sequence in sequences){AssertQuestFailure(await ReadExpected(client,1,31,sequence));AssertQuestState(owner,state);}
            Check.Equal(database,DatabaseRows(f.Database));Check.Equal(prepared,observed.PreparedWrites);
        }
    }
    private static void AssertQuestState(GameSession owner,LocalAccountSnapshot before)
    {
        var after=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(ReferenceEquals(before,after),"Quest refusal must retain the actual owner module reference");
        Check.True(ReferenceEquals(before.Selected,after.Selected),"Quest refusal must retain the selected character reference");
        Check.Equal(before.Characters,after.Characters);Check.Equal(before.Selected?.Revision,after.Selected?.Revision);
        Check.Equal(before.Selected,after.Selected);Check.Equal(before.Phase,after.Phase);Check.Equal(before.Epoch,after.Epoch);
    }
    private static async Task QuestRejectionInvalid()
    {
        foreach(string phase in new[]{"Authenticated","CharacterList","Exited"})
        {
            LeaseReadGateStore? observed=null;await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));using var client=await Open(f);
            if(phase!="Authenticated")await List(client);
            if(phase=="Exited"){await Create(client,"EXITQUEST",2);await Send(client,3,[0],3);Check.Bytes([1,0,0,0,0],(await ReadExpected(client,1,3,3)).Body);}
            var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;string rows=DatabaseRows(f.Database),characters=DatabaseRows(f.Database,charactersOnly:true);int writes=observed!.PreparedWrites;
            observed.ReadRowsBeforeRelease=()=>DatabaseRows(f.Database);
            await Send(client,31,QuestBody(3145),51);await Eof(client);await Check.Eventually(()=>f.Server.ActiveConnections==0);
            AssertQuestState(owner,before);Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));Check.Equal(writes,observed.PreparedWrites);
            Check.Equal<string?>(rows,observed.RowsBeforeRelease);
            Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Sent"));
        }
        foreach(byte[] body in InvalidQuestBodies())
        {
            LeaseReadGateStore? observed=null;await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));using var client=await Open(f);
            await List(client);ushort id=await Create(client,"INVALIDQUEST",2);await EnterTown(client,3,id);
            var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;string rows=DatabaseRows(f.Database),characters=DatabaseRows(f.Database,charactersOnly:true);int writes=observed!.PreparedWrites;
            observed.ReadRowsBeforeRelease=()=>DatabaseRows(f.Database);
            await Send(client,31,body,52);await Eof(client);await Check.Eventually(()=>f.Server.ActiveConnections==0);
            AssertQuestState(owner,before);Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));Check.Equal(writes,observed.PreparedWrites);
            Check.Equal<string?>(rows,observed.RowsBeforeRelease);
            Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Sent"));
        }
        // Disconnect clears the durable owner/phase by design. The checks above
        // separate that lifecycle write from any rejected quest/character write.
    }
    private static async Task QuestRejectionStale()
    {
        LeaseReadGateStore? gate=null;await using var f=await Fixture.Create(storeFactory:s=>gate=new(s));using var old=await Open(f);
        await List(old);ushort id=await Create(old,"LATEQUEST",2);await EnterTown(old,3,id);
        var retired=f.GameSessions.Last();var before=retired.Snapshot.Get<LocalAccountSnapshot>()!;string characters=DatabaseRows(f.Database,charactersOnly:true);
        int writes=gate!.PreparedWrites;gate.Arm();Socket? replacement=null;
        try
        {
            await Send(old,31,QuestBody(3145),77);await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));replacement=await Client(f.Server.GamePort);
            await Check.Eventually(()=>!retired.Snapshot.Active);Check.True(!retired.Completion.IsCompleted,"New owner must wait for the canceled lease read");
            Check.Equal(writes,gate.PreparedWrites);AssertQuestState(retired,before);Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
            Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Sent"));
        }
        finally{gate.Release.TrySetResult();}
        using var next=replacement ?? throw new InvalidOperationException("Replacement connection was not created");
        await retired.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Eof(old);
        await ReadLogin(next,f.Server.GamePort);await List(next);await EnterTown(next,2,id);
        Check.True(f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Epoch>before.Epoch);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await retired.SubmitAsync(new LocalRejectQuestCommand(3145)));
        AssertQuestState(retired,before);Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
        Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Sent"));
        var current=f.GameSessions.Last();var state=current.Snapshot.Get<LocalAccountSnapshot>()!;string rows=DatabaseRows(f.Database);writes=gate.PreparedWrites;
        await Send(next,31,QuestBody(3145),78);AssertQuestFailure(await ReadExpected(next,1,31,78));AssertQuestState(current,state);
        Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,gate.PreparedWrites);
        await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="Sent")==1);
        Check.True(f.Sink.Traces.Where(t=>t.Opcode==31 && t.Outcome=="Sent").All(t=>BinaryPrimitives.ReadUInt16LittleEndian(t.Raw.AsSpan(11))==78));
        await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Opcode==31 && t.Outcome=="PENDING_QuestRejected")==1);
    }
    private static Task CapturedActorLayouts()
    {
        // OriginalReadonly: both JSON files are already in the existing
        // 33-file, SHA-pinned --evidence-root contract. Do not publish/copy
        // their complete frames into the public synthetic sample set.
        using var retry=EvidenceTests.Json("retry-decoded-frames.json");
        using var first=EvidenceTests.Json("first-decoded-frames.json");
        foreach(var (document,packet) in new[]{(retry,174),(retry,392),(first,807)})
        {
            var rows=document.RootElement.EnumerateArray().ToArray();
            int index=Array.FindIndex(rows,x=>x.GetProperty("pcap_packets").EnumerateArray().Any(n=>n.GetInt32()==packet));
            Check.True(index>=0 && index+1<rows.Length,"Original initialization must have its following actor frame");
            byte[] flags=OriginalBody(rows[index],376);Check.Equal(19,Convert.FromHexString(rows[index].GetProperty("frame").GetString()!).Length);
            Check.Bytes([0,0,0],flags);Check.Equal("709E80C88487A2411E1EE4DFB9F22A861492D20C4765150C0C794ABD70F8147C",HashBytes(flags));
            byte[] actor=OriginalBody(rows[index+1],2);Check.Equal((byte)0,actor[0]);
            Check.Equal(rows[index].GetProperty("tcp_stream").GetInt32(),rows[index+1].GetProperty("tcp_stream").GetInt32());
            Check.Equal(rows[index].GetProperty("stream_offset").GetInt32()+19,rows[index+1].GetProperty("stream_offset").GetInt32());
            var parsed=WalkActor(actor,0,legacyReservationFlag:true,mode0Flags:6);Check.Equal((ushort)14,parsed.Id);Check.Equal(5,parsed.NameBytes);
            Check.Equal((byte)0,parsed.Job);Check.Equal((byte)15,parsed.Level);
            Check.Equal(14,parsed.Wear.Count);Check.Equal(0x6C98U,parsed.Wear[12]);
        }
        foreach(var (packet,mode,count,sha) in new[]{
            (176,(byte)0,14,"D5B1C1B2524744EDD0E30B806E13D032B8A62E850210F1F63D34391386D79010"),
            (250,(byte)3,4,"BA2C76211865013F8A5A0BBA0FBB9047D91C916C7F4F1148695349102C0C2AC6"),
            (468,(byte)3,3,"92DEB84B0B9ACFF1F56D82E301564D9F207EBDB0ED14CE44B8C34F48211E34AC")})
        {
            var row=retry.RootElement.EnumerateArray().Single(x=>x.GetProperty("pcap_packets").EnumerateArray().Any(n=>n.GetInt32()==packet));
            byte[] body=OriginalBody(row,2);Check.Equal(sha,HashBytes(body));var actor=WalkActor(body,mode,legacyExperience32:true,legacyReservationFlag:true,mode0Flags:6);
            Check.Equal((ushort)14,actor.Id);Check.Equal(count,actor.Wear.Count);Check.Equal(0x6C98U,actor.Wear[12]);
            if(mode==3){Check.Equal(326178UL,actor.Experience);Check.Equal(17900U,BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats));}
        }
        return Task.CompletedTask;
    }
    private static string HashBytes(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] OriginalBody(JsonElement row,ushort opcode)
    {
        Check.Equal("S2C",row.GetProperty("direction").GetString());Check.Equal((int)opcode,row.GetProperty("opcode").GetInt32());
        byte[] raw=Convert.FromHexString(row.GetProperty("frame").GetString()!);Check.True(raw.Length>=16);
        Check.Equal((byte)0,raw[0]);Check.Equal(opcode,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)));
        Check.Equal(raw.Length,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));Check.Equal((byte)0,raw[15]);
        Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
        byte[] body=Convert.FromHexString(row.GetProperty("body").GetString()!);Check.Bytes(body,raw[16..]);return body;
    }
    private static Encoding ActorText()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    internal sealed record ActorFields(ushort Id,string? Name,int NameBytes,byte Job,byte Level,ulong Experience,
        byte[] Stats,ushort BuffSkill,IReadOnlyDictionary<byte,uint> Wear);
    internal static void AssertEmptyActorBody(byte[] body,byte mode,ushort id,string? name=null,uint? hp=null,uint? mp=null,byte channel=0,byte mode0SkillStyle=255)
    {
        var actor=WalkActor(body,mode,channel:channel,mode0SkillStyle:mode0SkillStyle);Check.Equal(id,actor.Id);
        if(mode==0){if(name!=null)Check.Equal(name,actor.Name);Check.Equal(14,actor.Wear.Count);foreach(var item in actor.Wear.Values)Check.Equal(uint.MaxValue,item);}
        else{Check.Equal(0,actor.Wear.Count);if(hp.HasValue)Check.Equal(hp.Value,BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats));if(mp.HasValue)Check.Equal(mp.Value,BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats.AsSpan(4)));}
    }
    internal static ActorFields WalkActor(byte[] body,byte mode,bool legacyExperience32=false,byte channel=0,byte mode0SkillStyle=255,bool legacyReservationFlag=false,byte mode0Flags=7)
    {
        // Independent bounded consumer. Layout sources are fixed fae508c
        // CharacterPackets.Mode0/1/3 and NativeEquipmentFields.CreateRow;
        // original retry pcap176/250/468 anchor real conditional wear fields.
        // Native patched blocks: 0374F2E8=71, 0374DAE7=16,
        // 0375209B=8. Restored native374A40E consumes U64 experience; stat
        // lengths are at body31/body23. Only pinned old captures explicitly
        // select the former launcher's U32 experience at body27/body19.
        var r=new ActorCursor(body);r.Byte(mode);r.Word(1);r.Byte(0);r.Byte(channel);
        string? name=null;int nameBytes=0;byte job=0,level=0;ulong experience=0;byte[] stats=[];ushort buffSkill=0;
        var wear=new Dictionary<byte,uint>();ushort id;
        if(mode==0)
        {
            byte[] appearance=r.Raw(71);id=r.U16();byte[] encoded=r.Block(30);nameBytes=encoded.Length;
            if(nameBytes<2)throw new InvalidDataException("Actor name block is empty");name=ActorText().GetString(encoded);
            job=r.U8();byte grow=r.U8();level=r.U8();Check.True(job<=15 && (grow&15)<=5 && level>0);r.Zero(3);
            // Old server captures contain the historical level-as-event-flag
            // defect. Keep those immutable samples distinct from current bytes.
            byte[] expected=new byte[71];expected[7]=1;expected[10]=legacyReservationFlag?level:(byte)0;expected[44]=1;Array.Fill(expected,(byte)255,67,4);Check.Bytes(expected,appearance);
            int count=r.U8();Check.Equal(14,count);
            for(int i=0;i<count;i++)
            {
                byte slot=r.U8();Check.Equal((byte)i,slot);uint item=r.U32();r.Block(4);r.U8();uint linked=r.U32();
                if(linked>0 && slot==9)r.Block(30);r.U32();r.U8();
                Check.True(wear.TryAdd(slot,item));
            }
            r.Dword(0);r.Zero(4);r.Dword(uint.MaxValue);r.Dword(uint.MaxValue);r.Byte(0);r.Dword(0);r.Byte(0);
            r.Dword(0);r.Block(31);r.Byte(0);r.Byte(0);r.Byte(0);r.Dword(0);r.Block(1024);r.Dword(0);r.Dword(1);
            r.Zero(4);r.Dword(0);r.Byte(0);r.Dword(0);r.Word(0);r.Byte(0);r.Byte(0);r.Word(0);
            r.Dword(0);Check.Equal(0UL,r.U64());r.Byte(mode0Flags);r.Dword(0);Check.True(r.U8()<=100,"Native town bar percentage");r.Word(0);r.Byte(0);r.Word(0);r.Byte(0);r.Word(0);r.Byte(mode0SkillStyle);r.Byte(0);r.Dword(0);
        }
        else
        {
            if(mode is not 1 and not 3)throw new InvalidDataException("Unsupported actor mode");
            r.Zero(mode==1?16:8);id=r.U16();experience=legacyExperience32?r.U32():r.U64();
            Check.Equal((mode==1?31:23)-(legacyExperience32?4:0),r.Offset);
            stats=r.Block(92);Check.Equal(92,stats.Length);_=ReadActorStats(stats);r.Byte(0);int count=r.U8();
            for(int i=0;i<count;i++)ReadWear(r,wear,!legacyExperience32);r.Dword(0);
            if(!legacyExperience32)
            {
                int jade=r.U8();Check.True(jade<=9);var slots=new HashSet<byte>();
                for(int i=0;i<jade;i++)
                {
                    byte slot=r.U8();Check.True(slot is >=200 and <=208&&slots.Add(slot));
                    Check.True(r.U32() is >0 and <uint.MaxValue);r.Raw(16);
                }
            }
            if(mode==1)
            {
                buffSkill=r.U16();r.Byte(0);r.Dword(0);r.Dword(0);r.Byte(255);
                for(int tree=0;tree<2;tree++){int skills=r.U8();for(int i=0;i<skills;i++){r.U16();r.U8();}}
                r.Byte(0);r.Zero(5);r.Dword(0);r.Dword(0);r.Dword(0);r.Byte(0);r.Byte(0);
            }
            else
            {
                r.Dword(0);r.Dword(0);r.Byte(255);r.Zero(2);r.Byte(0);r.Zero(12);r.Zero(5);r.Dword(0);
                r.Word(0);r.Dword(0);r.Block(1024);r.Byte(0);r.Byte(0);r.Dword(0);r.Byte(0);r.Byte(0);
            }
        }
        Check.True(id>0);r.End();return new(id,name,nameBytes,job,level,experience,stats,buffSkill,wear);
    }
    private static LocalStatsView ReadActorStats(byte[] bytes)
    {
        // fae Stats + native100 92-byte widths. Preserve unsigned four-stat
        // and signed elemental resistance representations independently.
        var r=new ActorCursor(bytes);uint hp=r.U32(),mp=r.U32();
        ushort strength=r.U16(),vitality=r.U16(),intelligence=r.U16(),spirit=r.U16();
        short fire=unchecked((short)r.U16()),water=unchecked((short)r.U16()),dark=unchecked((short)r.U16()),light=unchecked((short)r.U16());
        for(int i=0;i<18;i++)r.U16(); // actual status-resistance words, not a field-count skip
        uint inventory=r.U32();ushort hpRegen=r.U16(),mpRegen=r.U16();uint move=r.U32();
        ushort attack=r.U16(),cast=r.U16(),recovery=r.U16(),jump=r.U16();uint weight=r.U32();r.Byte(100);r.Zero(7);r.End();
        return new(hp,mp,strength,vitality,intelligence,spirit,fire,water,dark,light,inventory,hpRegen,mpRegen,move,attack,cast,recovery,jump,weight);
    }
    private static void ReadWear(ActorCursor r,Dictionary<byte,uint> wear,bool selectionBridge)
    {
        // Pinned original rows12/14/16/18 remain accepted. Ordinary and typed
        // special rows use the same conditional grammar, never a fixed56 skip.
        byte slot=r.U8();Check.True((slot<=32 && slot is not (24 or 26 or 30 or 31)) || slot is >=34 and <=36,"Wear slot outside proven native scope");
        uint item=r.U32();Check.True(item!=0 && item!=uint.MaxValue);Check.True(wear.TryAdd(slot,item));
        r.U32();r.U8();r.U16();uint linked=r.U32();if(linked>0 && slot==9)r.Block(30);
        r.U32();r.U8();r.U8();r.U16();if(slot<=11){r.Block(30);r.Block(4);}
        int records=r.U8();Check.True(records<=2);for(int i=0;i<records;i++){r.U32();r.Raw(4);}r.U32();
        int sockets=r.U8();Check.True(sockets<=2);for(int i=0;i<sockets;i++)r.U32();r.U16();
        int columns=r.U8();Check.True(columns<=3);for(int i=0;i<columns;i++)r.Raw(3);
        if(columns>0){r.U8();byte selected=r.U8();if(selected!=255){r.U8();r.Raw(3);}}
        r.U8();r.U8();r.U8();r.U16();r.Raw(5);r.Block(4);r.Block(8);r.U8();r.Block(5);
        if(selectionBridge){r.Block(1);r.Block(1);r.U32();var abilities=r.Block(4);Check.True(abilities.Length is 0 or 4,"Native selection has four lane IDs");}
    }
    private sealed class ActorCursor(byte[] bytes)
    {
        public int Offset {get;private set;}
        public byte[] Raw(int count)
        {if(count<0 || count>bytes.Length-Offset)throw new InvalidDataException("Truncated actor field at "+Offset);byte[] result=bytes.AsSpan(Offset,count).ToArray();Offset+=count;return result;}
        public byte U8()=>Raw(1)[0];
        public ushort U16()=>BinaryPrimitives.ReadUInt16LittleEndian(Raw(2));
        public uint U32()=>BinaryPrimitives.ReadUInt32LittleEndian(Raw(4));
        public ulong U64()=>BinaryPrimitives.ReadUInt64LittleEndian(Raw(8));
        public byte[] Block(int maximum)
        {uint count=U32();if(count>maximum)throw new InvalidDataException("Actor block exceeds bound at "+Offset);return Raw((int)count);}
        public void Zero(int count)=>Check.True(Raw(count).All(value=>value==0),"Nonzero reserved actor bytes");
        public void Byte(byte expected)=>Check.Equal(expected,U8());
        public void Word(ushort expected)=>Check.Equal(expected,U16());
        public void Dword(uint expected)=>Check.Equal(expected,U32());
        public void End(){if(Offset!=bytes.Length)throw new InvalidDataException("Unread actor bytes at "+Offset);Check.Equal(bytes.Length,Offset);}
    }
    private static Task SyntheticIndex()
    {
        // Synthetic, asset-free NKPI bytes. This exercises the real provider;
        // it is not a replacement for the full external matching-PVF case.
        const string zero="character/synthetic-zero.chr",one="relative-one.chr";
        int Ref(string value)=>checked(IndexPool.IndexOf(value+'\0',StringComparison.Ordinal)*2);
        byte[] Pair(int id,byte type,int value)=>IndexToken(0,id).Concat(IndexToken(type,value)).ToArray();
        byte[] body=Pair(0,6,Ref(zero)).Concat(Pair(1,8,Ref(one))).Concat(Pair(0,6,Ref(one))).Concat(Pair(-1,6,Ref(one))).ToArray();
        string folder=Path.Combine(Program.Work,"synthetic native character indices");Directory.CreateDirectory(folder);
        foreach(string source in new[]{"list/character.lst","character/character.lst"})
        {
            bool full=source.StartsWith("list/",StringComparison.Ordinal);string file=Path.Combine(folder,full?"full paths.pvf":"relative paths.pvf");
            byte[] raw=SyntheticIndexArchive(source,body);File.WriteAllBytes(file,raw);
            using(var reader=new PvfResourceProvider(file))
            {
                var index=reader.ReadIndex("character",body.Length);Check.Equal(source,index.SourcePath);Check.Equal(3,index.Entries.Count);
                Check.Equal(zero,index.Entries[0]);Check.Equal(full?one:"character/"+one,index.Entries[1]);
                Check.Equal(full?one:"character/"+one,index.Entries[-1]);Check.Bytes(body,reader.Read(index.SourcePath,body.Length));
                Check.Throws<InvalidDataException>(()=>reader.ReadIndex("character",body.Length-1));
                Check.Throws<ArgumentOutOfRangeException>(()=>reader.ReadIndex("character",-1));
            }
            Check.Bytes(raw,File.ReadAllBytes(file));using var exclusive=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(exclusive.Length>0);
        }
        var malformed=new[]{body[..^1],IndexToken(0,0),Pair(0,2,0),Pair(0,6,(Encoding.ASCII.GetByteCount(IndexPool)-1)*2)};
        for(int i=0;i<malformed.Length;i++)
        {
            string file=Path.Combine(folder,"malformed "+i+".pvf");File.WriteAllBytes(file,SyntheticIndexArchive("list/character.lst",malformed[i]));
            using var reader=new PvfResourceProvider(file);Check.Throws<InvalidDataException>(()=>reader.ReadIndex("character",1024));
        }
        return Task.CompletedTask;
    }
    private const string IndexPool="character.lst\0list\0character\0character/synthetic-zero.chr\0relative-one.chr\0\0";
    private static byte[] IndexToken(byte type,int value)
    {byte[] token=new byte[5];token[0]=type;BinaryPrimitives.WriteInt32LittleEndian(token.AsSpan(1),value);return token;}
    private static byte[] SyntheticIndexArchive(string source,byte[] body)
    {
        // Independent construction following the asset-free generator's NKPI
        // envelope; no production PvfArchive/crypto helper emits expected bytes.
        byte[] Compress(byte[] bytes)
        {using var output=new MemoryStream();using(var zlib=new ZLibStream(output,CompressionLevel.SmallestSize,true))zlib.Write(bytes);return output.ToArray();}
        byte[] Pool(string key,uint mask,byte[] bytes)
        {byte[] encoded=IndexCrypt(key,Compress(bytes),0x269EC9);byte[] prefix=new byte[8];BinaryPrimitives.WriteUInt32LittleEndian(prefix,checked((uint)encoded.Length)^mask);return prefix.Concat(encoded).ToArray();}
        byte[] chunk=IndexCrypt("mAIn",Compress(body),0x269EC3);
        byte[] names=new byte[8].Concat(Pool("stAs",0xE7ADF7EA,Encoding.ASCII.GetBytes(IndexPool))).Concat(Pool("stWs",0xB8DEA7AC,[0,0])).ToArray();
        byte[] header=new byte[48];BinaryPrimitives.WriteUInt32LittleEndian(header,0x69706B6E);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24),1);BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32),chunk.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36),1);BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44),names.Length);
        byte[] table=new byte[24];string directory=source[..source.LastIndexOf('/')];
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(4),IndexPool.IndexOf(directory+'\0',StringComparison.Ordinal)*2);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(16),body.Length);BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(20),1);
        byte[] group=new byte[8];BinaryPrimitives.WriteInt32LittleEndian(group,chunk.Length);
        return IndexCrypt("iNfO",header,0x269EC3).Concat(table).Concat(names).Concat(IndexCrypt("Gidx",group,0x269EC3)).Concat(chunk).ToArray();
    }
    private static byte[] IndexCrypt(string key,byte[] raw,uint magic)
    {
        uint seed=unchecked(0x339E9711U*key[0]+0x393U*(key[3]+0x393U*(key[2]+0x393U*key[1])));byte[] result=(byte[])raw.Clone();
        for(int at=0;at<result.Length;at+=4)
        {
            uint first=unchecked(0x343FDU*seed+magic);seed=unchecked(0x343FDU*first+magic);uint mask=(first&0xFFFF0000U)+(seed>>16);
            for(int offset=0;offset<4 && at+offset<result.Length;offset++)result[at+offset]^=(byte)(mask>>(offset*8));
        }
        return result;
    }
    internal static byte[] NameBody(string name)=>new PacketWriter(40).Block(ActorText().GetBytes(name)).Bytes();
    internal static byte[] CreateBody(string name,byte job=0,byte[]? options=null)=>
        new PacketWriter(80).U8(job).Block(ActorText().GetBytes(name)).Raw(options ?? []).Bytes();
    private static byte[] Frame(ushort op,byte[] body,ushort sequence=1)=>
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,body);
    // Native producer03C3FE20..03C4007A writes seven bytes: XY, grid axis1..9,
    // speedU16. This input axis is not the stored scene direction control.
    internal static byte[] Position(ushort x,ushort y=346,byte gridDirection=5,ushort speed=100)=>new PacketWriter(7).U16(x).U16(y).U8(gridDirection).U16(speed).Bytes();

    private sealed class GunnerTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>job==2?new SyntheticTemplates().Get(0)! with {Job=2}:null;
        public LocalCharacterTemplate? Get(byte job,byte growType)=>growType==1 && Get(job) is {} template
            ?template with {Gameplay=template.Gameplay with {Progression=template.Gameplay.Progression with {GrowType=1}}}:null;
    }
    private static async Task GunnerCreate()
    {
        await using var f=await Fixture.Create(templates:new GunnerTemplates());
        using(var socket=await Open(f))
        {
            await List(socket);
            await Send(socket,692,NameBody("GUNNER"),2);Check.Bytes([1],(await ReadExpected(socket,1,692,2)).Body);
            // Independent synthetic identity with the complete observed job2 shape.
            byte[] body=Convert.FromHexString("020600000047554E4E4552000000000000FF0001000000");
            var invalid=(byte[])body.Clone();invalid[^1]=1;
            await Send(socket,5,invalid,3);Check.Bytes([0,18],(await ReadExpected(socket,1,5,3)).Body);
            Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            await Send(socket,5,body,4);Check.Equal((byte)1,(await ReadExpected(socket,1,5,4)).Body[0]);
            AssertRoster(await ReadExpected(socket,0,2,4),1,"GUNNER");
            Check.Equal(2L,Scalar(f.Database,"SELECT job FROM local_entry_characters"));
            await Send(socket,692,NameBody("GUNNER"),5);Check.Bytes([0,20],(await ReadExpected(socket,1,692,5)).Body);
            await Send(socket,5,body,6);Check.Bytes([0,18],(await ReadExpected(socket,1,5,6)).Body);
            Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
        }
        using var reconnect=await Open(f);AssertRoster(await List(reconnect),1,"GUNNER");
        await Send(reconnect,4,[0,0],7);Check.Equal((byte)1,(await ReadExpected(reconnect,1,4,7)).Body[0]);
        await ReadExpected(reconnect,0,1378,7);
        Check.Equal((byte)2,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Job);
        Check.Equal((byte)1,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.GrowType);
    }

    private static async Task DefaultChannelDirectory()
    {
        var defaults=new ServerOptions();defaults.ConfigureLocalGameChannels();
        Check.Equal(10063,defaults.AdditionalGameChannels[63]);
        var custom=new ServerOptions{AdditionalGameChannels=new(){[63]=12063}};custom.ConfigureLocalGameChannels();
        Check.Equal(12063,custom.AdditionalGameChannels[63]);
        Check.Throws<InvalidOperationException>(()=>new ServerOptions{AdditionalGameChannels=new(){[63]=10019}}.ConfigureLocalGameChannels());
        await using var f=await Fixture.Create(oculusChannels:true);
        using var channel=await Client(f.Server.ChannelPort);
        await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,11,new byte[32]));
        var login=await Read(channel,TransportKind.Channel);Expect(login,0x7C,12);
        string key=Encoding.ASCII.GetString(login.Body.AsSpan(4)).TrimEnd('\0');
        foreach(int attempt in new[]{0,1})
        {
            await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,17,new byte[24]));
            var packet=await Read(channel,TransportKind.Channel);Expect(packet,0x7C,18);
            byte[] body=ChannelProtection.Unprotect(packet.Body,key);Check.Equal(4U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8)));
            Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(body));
            ushort[] ids=[19,251,252,63];
            Check.Bytes(Convert.FromHexString("0100000000000000"),body.AsSpan(12+48*ids.Length,8).ToArray());
            for(int index=0;index<ids.Length;index++)
            {
                int port=f.Server.GameChannelPort(ids[index]);Check.True(port>0);
                Check.Equal((uint)port,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(12+48*index+44)));
            }
        }
    }

    private static async Task RoundTrip()
    {
        await using var target=await MySqlTestDatabase.CreateAsync();
        var database=target.Factory;Guid databaseId;
        await using(var f=await Fixture.Create(database:target))
        {
            databaseId=f.DatabaseId;
            using(var channel=await Client(f.Server.ChannelPort))
            {
                // Synthetic opaque requests preserve the independently confirmed 32/0/24 lengths.
                await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,11,new byte[32]));
                var keyReply=await Read(channel,TransportKind.Channel);Expect(keyReply,0x7C,12);
                Check.Equal(36,keyReply.Body.Length);Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(keyReply.Body));
                string key=Encoding.ASCII.GetString(keyReply.Body.AsSpan(4)).TrimEnd('\0');Check.Equal(14,key.Length);
                await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,9,[]));
                var script=await Read(channel,TransportKind.Channel);Expect(script,0x7C,10);
                Check.Equal(SyntheticChannelScript,Encoding.UTF8.GetString(ChannelProtection.Unprotect(script.Body,key)).TrimEnd('\0'));
                await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,17,new byte[24]));
                var directory=await Read(channel,TransportKind.Channel);Expect(directory,0x7C,18);
                byte[] plain=ChannelProtection.Unprotect(directory.Body,key);Check.Equal(80,plain.Length);
                Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(plain));Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4)));
                Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(8)));
                Check.Equal("#ch.19",Encoding.ASCII.GetString(plain.AsSpan(12,20)).TrimEnd('\0'));
                Check.Equal("127.0.0.1",Encoding.ASCII.GetString(plain.AsSpan(40,16)).TrimEnd('\0'));
                Check.Equal((uint)f.Server.GamePort,BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(56)));
                Check.Bytes(Convert.FromHexString("0100000000000000"),plain[60..68]);
            }
            using var game=await Open(f);await List(game,1);
            await Send(game,679,[32,0],2);Check.Bytes([0,0],(await ReadExpected(game,1,679,2)).Body);
            await Send(game,692,NameBody("ENTRYA"),3);Check.Bytes([1],(await ReadExpected(game,1,692,3)).Body);
            ushort id=await Create(game,"ENTRYA",4);
            Check.Equal(1L,Scalar(database,"SELECT count(*) FROM local_entry_characters"));
            await EnterTown(game,5,id);
            await Send(game,35,Position(519,247,8,123),10);
            await Check.Eventually(()=>f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()?.Selected?.X==519);
            AssertPosition(f,519,247,123);
            await Send(game,7,[],11);Check.Bytes([1],(await ReadExpected(game,1,7,11)).Body);
            AssertRoster(await ReadExpected(game,0,2,11),1,"ENTRYA");
            await Send(game,4,[0,0],12);await ReadExpected(game,1,4,12);await ReadExpected(game,0,1378,12);
            await Send(game,120,[],13);await ReadInitialization(game,13,id,519,247);
            await Send(game,120,[],14);await ReadConfirmation(game,14);
            // The independently synthetic exit vector exercises opaque reason=0 and CRC.
            await CounterTests.Write(game,SyntheticExit);Check.Bytes([1,0,0,0,0],(await ReadExpected(game,1,3,2013)).Body);
            Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters"));
            using var reconnect=await Open(f);AssertRoster(await List(reconnect,20),1,"ENTRYA");
            await Send(reconnect,4,[0,0],21);var selected=await ReadExpected(reconnect,1,4,21);
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));await ReadExpected(reconnect,0,1378,21);
            await Send(reconnect,120,[],22);await ReadInitialization(reconnect,22,id,519,247);
            await Send(reconnect,120,[],23);await ReadConfirmation(reconnect,23);
            AssertPosition(f,519,247,123);
            await Send(reconnect,3,[0],24);Check.Bytes([1,0,0,0,0],(await ReadExpected(reconnect,1,3,24)).Body);
            await Check.Eventually(()=>SceneSent(f,124)==3 && SceneSent(f,9)==3);
            foreach(var trace in f.Sink.Traces.Where(t=>t.Outcome=="Sent" && t.Class==0 && t.Opcode==9))Check.Equal(id,ReadActorRemove(trace.Raw[16..]));
        }
        // A new production store and server reload the same isolated test database.
        await using(var restarted=await Fixture.Create(database:target,restartDatabaseId:databaseId))
        {
            using var client=await Open(restarted);AssertRoster(await List(client),1,"ENTRYA");
            await EnterTown(client,2,checked((ushort)Scalar(database,"SELECT id FROM local_entry_characters")),519,247,bootstrapFirst:true);
            AssertPosition(restarted,519,247,123);
            await Check.Eventually(()=>SceneSent(restarted,124)==1 && SceneSent(restarted,9)==1);
        }
    }

    private static async Task SplitAndCoalesced()
    {
        await using var f=await Fixture.Create();using var client=await Open(f);
        byte[] list=Frame(8,[255,255,2],31);foreach(byte value in list)await CounterTests.Write(client,[value]);
        AssertRoster(await ReadExpected(client,0,2,31),0);
        byte[] batch=Frame(692,NameBody("ORDERA"),32).Concat(Frame(5,CreateBody("ORDERA"),33))
            .Concat(Frame(692,NameBody("ordera"),34)).ToArray();await CounterTests.Write(client,batch);
        Check.Bytes([1],(await ReadExpected(client,1,692,32)).Body);
        Check.Equal((byte)1,(await ReadExpected(client,1,5,33)).Body[0]);AssertRoster(await ReadExpected(client,0,2,33),1,"ORDERA");
        Check.Bytes([0,20],(await ReadExpected(client,1,692,34)).Body);
        Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
        await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode==692)==2);
        await f.DisposeAsync();
        var rows=File.ReadLines(f.TracePath).Select(line=>JsonDocument.Parse(line)).ToArray();
        try
        {
            Check.True(rows.Any(row=>row.RootElement.GetProperty("Outcome").GetString()=="LocalEntryCreated"));
            foreach(var row in rows.Where(row=>row.RootElement.GetProperty("Outcome").GetString() is "Received" or "Sent"))
            {
                var value=row.RootElement;Check.True(value.GetProperty("Connection").GetString()!.Length>0);
                Check.True(value.GetProperty("Time").GetString()!=null);Check.True(value.GetProperty("Class").ValueKind==JsonValueKind.Number);
                Check.True(value.GetProperty("Opcode").ValueKind==JsonValueKind.Number);
                byte[] raw=Convert.FromHexString(value.GetProperty("RawHex").GetString()!);
                Check.Equal(raw.Length,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));
                Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
            }
        }
        finally{foreach(var row in rows)row.Dispose();}
    }

    private static async Task Invalid()
    {
        await using var f=await Fixture.Create();
        using(var client=await Open(f))
        {
            await List(client);await Create(client,"KEEPA",2);
            var state=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
            foreach(var body in new[]{CreateBody("OTHER",0,[1]),CreateBody("OTHER",1),CreateBody("KEEPA"),CreateBody("OTHER",15,[])})
            {
                await Send(client,5,body,3);var reply=await ReadExpected(client,1,5,3);Check.Equal((byte)0,reply.Body[0]);
                Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
                Check.Equal(state.Characters,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Characters);
            }
            await Send(client,692,NameBody("BAD NAME"),4);Check.Bytes([0,23],(await ReadExpected(client,1,692,4)).Body);
            Check.Equal(state.Characters,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Characters);
            Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            await Send(client,692,NameBody("VALIDA"),5);Check.Bytes([1],(await ReadExpected(client,1,692,5)).Body);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        foreach(var request in new[]{Frame(5,CreateBody("OTHER",16,[])),Frame(35,Position(777))})
        {
            using var client=await Open(f);await List(client);await CounterTests.Write(client,request);await Eof(client);
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));Check.Equal(450L,Scalar(f.Database,"SELECT x FROM local_entry_characters"));
        }
    }

    private static async Task CreateRollback()
    {
        CommitFaultStore? fault=null;
        await using var f=await Fixture.Create(storeFactory:store=>fault=new(store));using var client=await Open(f);await List(client);
        var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        Sql(f.Database,"CREATE TRIGGER fail_create BEFORE INSERT ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test create failure'");
        await Send(client,5,CreateBody("RETRYA"),2);Check.Bytes([0,2],(await ReadExpected(client,1,5,2)).Body);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
        Sql(f.Database,"DROP TRIGGER fail_create;");
        fault!.Arm();
        await Send(client,5,CreateBody("RETRYA"),3);Check.Bytes([0,2],(await ReadExpected(client,1,5,3)).Body);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
        Check.True(f.Sink.Traces.Any(t=>t.Outcome=="LocalEntryPersistenceFailure" && t.Detail!.Contains("Commit",StringComparison.Ordinal)));
        Check.Equal(0L,Scalar(f.Database,"SELECT high_water FROM local_character_id_sequence WHERE account='local'"));
        await Create(client,"RETRYA",4);
        Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
        Check.Equal(10L,Scalar(f.Database,"SELECT coin FROM local_entry_characters"));
    }

    private static async Task EmptyRosterProbe()
    {
        // SourceDerived only: fixed fae EmptyRosterProbe, not a captured request.
        // The two independent pcaps and unchanged historical session logs have no op679.
        await using var f=await Fixture.Create();
        using(var first=await Open(f))
        {
            await List(first);var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
            await Send(first,679,[32,0],2);Check.Bytes([0,0],(await ReadExpected(first,1,679,2)).Body);
            Check.Equal(before.Characters,session.Snapshot.Get<LocalAccountSnapshot>()!.Characters);
            Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            await Send(first,692,NameBody("AVAILABLE"),3);Check.Bytes([1],(await ReadExpected(first,1,692,3)).Body);
            await Send(first,679,[32,0],4);await Eof(first);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var wrongPhase=await Open(f))
        {await Send(wrongPhase,679,[32,0]);await Eof(wrongPhase);}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        foreach(byte[] body in new byte[][]{[],[32],[32,0,0],[31,0]})
        {
            using var malformed=await Open(f);await List(malformed);await Send(malformed,679,body,2);await Eof(malformed);
            await Check.Eventually(()=>f.Server.ActiveConnections==0);Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
        }
        using(var nonempty=await Open(f))
        {
            await List(nonempty);await Create(nonempty,"PROBEA",2);var before=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Characters;
            await Send(nonempty,679,[32,0],3);await Eof(nonempty);
            Check.Equal(before,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Characters);
            Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));Check.Equal(0L,Scalar(f.Database,"SELECT revision FROM local_entry_characters"));
        }
    }

    private static async Task CapacityAndRosterOwnership()
    {
        await using var f=await Fixture.Create();
        using(var client=await Open(f))
        {
            await List(client);
            for(int index=0;index<32;index++)
            {
                string name="CAP"+index.ToString("D2",System.Globalization.CultureInfo.InvariantCulture);ushort sequence=checked((ushort)(index+2));
                await Send(client,5,CreateBody(name),sequence);var created=await ReadExpected(client,1,5,sequence);Check.Equal((byte)1,created.Body[0]);
                Check.Equal((ushort)(index+1),BinaryPrimitives.ReadUInt16LittleEndian(created.Body.AsSpan(1)));
                AssertRoster(await ReadExpected(client,0,2,sequence),checked((byte)(index+1)),"CAP00");
            }
            var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(32,before.Characters.Length);Check.Equal(32L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            await Send(client,5,CreateBody("OVERFLOW"),40);Check.Bytes([0,4],(await ReadExpected(client,1,5,40)).Body);
            Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());Check.Equal(32L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            // The first out-of-range dense index is 32, independently of durable character IDs.
            await Send(client,4,[32,0],41);await Eof(client);
            Check.Equal(before.Characters,session.Snapshot.Get<LocalAccountSnapshot>()!.Characters);
            Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters WHERE revision<>0"));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var invalid=await Open(f))
        {await List(invalid);await Send(invalid,4,[255,255],2);await Eof(invalid);}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var last=await Open(f))
        {
            await List(last);await Send(last,4,[31,0],2);var selected=await ReadExpected(last,1,4,2);
            Check.Equal((ushort)32,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));await ReadExpected(last,0,1378,2);
            Check.Equal("CAP31",f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Name);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // These are actual production-schema constraints in this independent DB,
        // not a multi-account authentication implementation or a fabricated route.
        RejectConstraint(f.Database,"INSERT INTO local_entry_accounts(account,owner,epoch,phase,cera) VALUES('other',NULL,0,5,0);",3819);
        RejectConstraint(f.Database,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
            SELECT 2000,'other',0,'OUTSIDER','outsider',job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail
            FROM local_entry_characters WHERE id=1;
            """,1452);
        Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_accounts"));
        Check.Equal(32L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters WHERE account='local'"));
        Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters WHERE account<>'local' OR revision<>0"));
    }

    private static async Task PositionRollback()
    {
        CommitFaultStore? fault=null;
        await using var f=await Fixture.Create(storeFactory:store=>fault=new(store));using var client=await Open(f);await List(client);ushort id=await Create(client,"MOVEA",2);await EnterTown(client,3,id);
        var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        string beforeRows=DatabaseRows(f.Database,charactersOnly:true);
        fault!.Arm();
        await Send(client,35,Position(777,346,8,111),9);await Eof(client);await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Check.Equal(before.Selected,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected);
        Check.Equal(beforeRows,DatabaseRows(f.Database,charactersOnly:true));
        Check.Equal(450L,Scalar(f.Database,"SELECT x FROM local_entry_characters"));
        Check.True(f.Sink.Traces.Any(t=>t.Outcome=="LocalEntryPersistenceFailure" && t.Opcode==35));
        using var reconnect=await Open(f);await List(reconnect);await EnterTown(reconnect,2,id);
        await Send(reconnect,35,Position(519,346,9,123),9);await Check.Eventually(()=>Scalar(f.Database,"SELECT x FROM local_entry_characters")==519);
        AssertPosition(f,519,346,123);
    }

    private static async Task CommittedSendFailure()
    {
        var gate=new TraceGate(t=>t.Outcome=="LocalEntryCreated");await using var f=await Fixture.Create(traceGate:gate);
        using var client=await Open(f);await List(client);await Send(client,5,CreateBody("DURABLEA"),2);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            Check.Equal(1,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Characters.Length);
            client.LingerState=new(true,0);client.Dispose();
            await Check.Eventually(()=>!f.GameSessions.Last().Snapshot.Active);
        }
        finally{gate.Release.TrySetResult();}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Check.True(f.Sink.Traces.Any(t=>t.Outcome is "SendEnqueueFailed" or "SendFailed" or "CanceledBeforeSend"));
        using var reconnect=await Open(f);AssertRoster(await List(reconnect),1,"DURABLEA");
        Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
    }

    private static async Task Replacement()
    {
        GatedStore? gate=null;await using var f=await Fixture.Create(storeFactory:s=>gate=new GatedStore(s,true));
        using var old=await Open(f);await List(old);ushort id=await Create(old,"OWNERA",2);await EnterTown(old,3,id);
        var oldSession=f.GameSessions.Last();long epoch=oldSession.Snapshot.Get<LocalAccountSnapshot>()!.Epoch;
        await Send(old,35,Position(777,346,8,111),9);await gate!.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var replacement=await Client(f.Server.GamePort);
        try{await Check.Eventually(()=>!oldSession.Snapshot.Active);Check.True(!oldSession.Completion.IsCompleted,"Replacement must join the canceled late owner");}
        finally{gate.Release.TrySetResult();}
        await ReadLogin(replacement,f.Server.GamePort);await List(replacement);await EnterTown(replacement,2,id);
        Check.True(f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Epoch>epoch);
        Check.Equal(450L,Scalar(f.Database,"SELECT x FROM local_entry_characters"));
        await Send(replacement,35,Position(519,346,9,123),9);await Check.Eventually(()=>Scalar(f.Database,"SELECT x FROM local_entry_characters")==519);
        AssertPosition(f,519,346,123);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await oldSession.SubmitAsync(new LocalPositionCommand(999,999,5)));
        Check.Equal(519L,Scalar(f.Database,"SELECT x FROM local_entry_characters"));
    }

    private static async Task Lifecycle()
    {
        foreach(bool stopServer in new[]{false,true})
        {
            GatedStore? gate=null;await using var f=await Fixture.Create(storeFactory:s=>gate=new GatedStore(s,false));
            using var client=await Open(f);await List(client);ushort id=await Create(client,"CLOSEA",2);await EnterTown(client,3,id);
            await Send(client,35,Position(777,346,8),9);await gate!.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            byte[] merged=Enumerable.Range(10,8).SelectMany(i=>Frame(35,Position((ushort)(600+i),346,9),(ushort)i)).ToArray();
            await CounterTests.Write(client,merged);
            // With one executing request, queue1 and the next enqueue blocked,
            // three Received frames establish backpressure. All eight inputs
            // remain sent; TCP may split them across reads and need not record
            // all nine before cancellation can release the bounded pipeline.
            await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Outcome=="Received" && t.Opcode==35)>=3);
            int channel=f.Server.ChannelPort,game=f.Server.GamePort;
            try
            {
                if(stopServer)await f.Server.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
                else{client.Shutdown(SocketShutdown.Both);client.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);}
                Check.Equal(450L,Scalar(f.Database,"SELECT x FROM local_entry_characters"));
                Check.True(f.Sessions.All(s=>s.Completion.IsCompleted && !s.Snapshot.Active));
                Check.Equal(0,f.Sink.Traces.Count(t=>t.Outcome=="ConnectionFailure"));
                if(stopServer){Bind(channel);Bind(game);Check.Equal(0,f.Server.WaitingForConnectionSlot);}
            }
            finally{gate.Release.TrySetResult();}
        }
    }

    private static void AssertPosition(Fixture fixture,ushort x,ushort y,ushort speed)
    {
        var character=fixture.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(x,character.X);Check.Equal(y,character.Y);Check.Equal(speed,character.WireTail);
        // The local initial scene direction control remains5. The incoming35
        // grid axis8/9 must not overwrite it; no facing0..7 claim is inferred.
        Check.Equal((byte)5,character.Direction);
        foreach(var (field,value) in new (string,long)[]{("x",x),("y",y),("wire_tail",speed),("direction",5)})
            Check.Equal(value,Scalar(fixture.Database,"SELECT "+field+" FROM local_entry_characters"));
    }

    private static async Task<Socket> Client(int port)
    {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}
    private static async Task<Socket> Open(Fixture f)
    {var socket=await Client(f.Server.GamePort);try{await ReadLogin(socket,f.Server.GamePort);return socket;}catch{socket.Dispose();throw;}}
    internal static async Task ReadLogin(Socket socket,int gamePort)
    {
        var login=await ReadExpected(socket,1,1,0);Check.Equal(54,login.Body.Length);
        Check.Bytes([1,1,1,1,1],login.Body[..5]);Check.Equal(0xDE509F65U,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(5)));
        Check.Equal(9U,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(9)));
        Check.Equal("127.0.0.1",Encoding.ASCII.GetString(login.Body.AsSpan(13,9)));Check.Equal((uint)gamePort,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(22)));
    }
    internal static Task Send(Socket socket,ushort op,byte[] body,ushort sequence=1)=>CounterTests.Write(socket,Frame(op,body,sequence));
    internal static async Task<WirePacket> List(Socket socket,ushort sequence=1)
    {await Send(socket,8,[255,255,2],sequence);return await ReadExpected(socket,0,2,sequence);}
    internal static async Task<ushort> Create(Socket socket,string name,ushort sequence,byte expectedCount=1,string? firstName=null)
    {
        await Send(socket,5,CreateBody(name),sequence);var created=await ReadExpected(socket,1,5,sequence);
        Check.Equal((byte)1,created.Body[0]);ushort id=BinaryPrimitives.ReadUInt16LittleEndian(created.Body.AsSpan(1));
        Check.True(id>0);Check.Equal((uint)ActorText().GetByteCount(name),BinaryPrimitives.ReadUInt32LittleEndian(created.Body.AsSpan(3)));
        Check.Equal(name,ActorText().GetString(created.Body.AsSpan(7)));AssertRoster(await ReadExpected(socket,0,2,sequence),expectedCount,firstName??name);return id;
    }
    internal static void AssertRoster(WirePacket roster,byte count,string? firstName=null)
    {
        Expect(roster,0,2);Check.Equal((byte)2,roster.Body[0]);Check.Equal(count,roster.Body[1]);
        Check.Equal((ushort)32,BinaryPrimitives.ReadUInt16LittleEndian(roster.Body.AsSpan(3)));
        if(firstName!=null){Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(roster.Body.AsSpan(15)));
            int n=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(roster.Body.AsSpan(17)));Check.Equal(firstName,ActorText().GetString(roster.Body.AsSpan(21,n)));
            int equipmentCount=roster.Body[28+n];
            Check.Equal((byte)1,roster.Body[29+n+19*equipmentCount+65]);}
    }
    private static async Task EnterTown(Socket socket,ushort sequence,ushort id,ushort x=450,ushort y=234,bool bootstrapFirst=false)
    {
        await Send(socket,4,[0,0],sequence);var selected=await ReadExpected(socket,1,4,sequence);Check.Equal((byte)1,selected.Body[0]);
        Check.Equal(234,selected.Body.Length);Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));await ReadExpected(socket,0,1378,sequence);
        ushort initialOpcode=bootstrapFirst?(ushort)143:(ushort)120;
        await Send(socket,initialOpcode,bootstrapFirst?Bootstrap:[],++sequence);await ReadInitialization(socket,sequence,id,x,y,initialOpcode);
        // 143 is observed only on one selection. It is optional and repeated 143 must not advance the second-120 phase.
        for(int i=0;i<2;i++){await Send(socket,143,Bootstrap,++sequence);Check.Bytes([1,0],(await ReadExpected(socket,1,143,sequence)).Body);}
        await Send(socket,120,[],++sequence);await ReadConfirmation(socket,sequence);
    }
    private static async Task ReadInitialization(Socket socket,ushort sequence,ushort id,ushort x=450,ushort y=234,ushort ackOpcode=120)
    {
        Check.Bytes(ackOpcode==143?[1,0]:[0,0],(await ReadExpected(socket,1,ackOpcode,sequence)).Body);
        var flags=await ReadExpected(socket,0,LocalEntryPackets.SceneIndexInitializeOpcode,sequence);
        Check.Equal(19,flags.Raw.Length);Check.Bytes([0,0,0],flags.Body);
        var mode0=await ReadExpected(socket,0,2,sequence);Check.Equal((byte)100,mode0.Body[^15]);AssertEmptyActorBody(mode0.Body,0,id);
        var mode1=await ReadExpected(socket,0,2,sequence);AssertEmptyActorBody(mode1.Body,1,id,hp:100,mp:80);
        Check.Equal(92U,BinaryPrimitives.ReadUInt32LittleEndian(mode1.Body.AsSpan(31)));Check.Equal(100U,BinaryPrimitives.ReadUInt32LittleEndian(mode1.Body.AsSpan(35)));
        var complete=await ReadExpected(socket,0,LocalEntryPackets.SceneCompleteOpcode,sequence);Check.Equal(16,complete.Raw.Length);Check.Bytes([],complete.Body);
        var display=await ReadExpected(socket,0,LocalEntryPackets.ActorDisplayOpcode,sequence);Check.Equal(26,display.Raw.Length);Check.Equal(id,ReadActorRemove(display.Body));
        var scene=await ReadExpected(socket,0,120,sequence);Check.Equal(18,scene.Raw.Length);Check.Bytes([0,0],scene.Body);
        await ReadExpected(socket,0,22,sequence);await ReadExpected(socket,0,23,sequence);
        var wallet=await ReadExpected(socket,0,53,sequence);Check.Equal(13,wallet.Body.Length);Check.Bytes([1,0,0,0,0,0,0,0,0,0,0,0,0],wallet.Body);
        var town=await ReadExpected(socket,0,24,sequence);Check.Equal(12,town.Body.Length);
        Check.Equal((byte)38,town.Body[0]);Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(4)));
        Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6)));Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8)));
    }
    private static async Task ReadConfirmation(Socket socket,ushort sequence)
    {Check.Bytes([0,0],(await ReadExpected(socket,1,120,sequence)).Body);var update=await ReadExpected(socket,0,2,sequence);var actor=WalkActor(update.Body,1);Check.Equal((ushort)0,actor.BuffSkill);Check.Equal(0,actor.Wear.Count);Check.Equal(100U,BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats));Check.Equal(80U,BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats.AsSpan(4)));}
    private static void Expect(WirePacket p,byte @class,ushort op){Check.Equal(@class,p.Class);Check.Equal(op,p.Opcode);}
    internal static async Task<WirePacket> ReadExpected(Socket socket,byte @class,ushort op,ushort sequence)
    {
        var p=await Read(socket);
        // Synthetic fixtures with no saved cinematic choices now receive the
        // complete empty replacement at initialization. Its independent shape
        // is checked here; preference TCP tests consume nonempty flags directly.
        if(op!=1352&&p.Class==0&&p.Opcode==1352)
        {
            var empty=new byte[3754];empty[0]=0xA6;empty[1]=0x0E;Check.Bytes(empty,p.Body);
            Check.Equal(sequence,p.Sequence);p=await Read(socket);
        }
        Expect(p,@class,op);Check.Equal(sequence,p.Sequence);return p;
    }
    internal static async Task<WirePacket> Read(Socket socket,TransportKind transport=TransportKind.Game,TimeSpan? timeout=null)
    {
        int header=transport==TransportKind.Game?16:11;byte[] prefix=new byte[header];await ReadExact(socket,prefix,timeout);
        int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(transport==TransportKind.Game?3:2));
        Check.True(length>=header && length<=WireRules.MaximumFrameBytes,"Reply declared length outside bound");
        byte[] raw=new byte[length];prefix.CopyTo(raw,0);await ReadExact(socket,raw.AsMemory(header),timeout);
        if(transport==TransportKind.Game)
        {
            if(raw[15]==1)
            {
                Check.Equal((byte)0,raw[0]);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)));
                Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(11)));Check.Equal((byte)1,raw[15]);
            }
            else
            {
                Check.Equal((byte)0,raw[15]);Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
            }
        }
        return PacketCodec.Decode(raw,transport,PacketDirection.ServerToClient);
    }
    private static async Task ReadExact(Socket socket,Memory<byte> target,TimeSpan? wait=null)
    {using var timeout=new CancellationTokenSource(wait??TimeSpan.FromSeconds(10));int count=0;while(count<target.Length){int n=await socket.ReceiveAsync(target[count..],SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException("Local entry reply EOF");count+=n;}}
    private static async Task Eof(Socket socket)
    {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}}
    private static uint IndependentCrc(ReadOnlySpan<byte> bytes)
    {uint crc=uint.MaxValue;foreach(byte value in bytes){crc^=value;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?(crc>>1)^0x4DB89129:crc>>1;}return ~crc;}
    private static void Bind(int port){using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
    private static long Scalar(MySqlConnectionFactory factory,string sql)
    {
        using var db=factory.OpenAsync(default,dedicated:true).GetAwaiter().GetResult();
        using var command=new MySqlCommand(sql,db);
        return Convert.ToInt64(command.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture);
    }
    private static void Sql(MySqlConnectionFactory factory,string sql)
    {
        using var db=factory.OpenAsync(default,dedicated:true).GetAwaiter().GetResult();
        using var command=new MySqlCommand(sql,db);
        command.ExecuteNonQuery();
    }
    private static string DatabaseRows(MySqlConnectionFactory factory,bool charactersOnly=false)
    {
        using var db=factory.OpenAsync(default,dedicated:true).GetAwaiter().GetResult();
        using var transaction=db.BeginTransaction(IsolationLevel.RepeatableRead,isReadOnly:true);
        var tables=new List<string>();
        using(var names=db.CreateCommand())
        {
            names.Transaction=transaction;
            names.CommandText="""
                SELECT TABLE_NAME FROM information_schema.TABLES
                WHERE TABLE_SCHEMA=DATABASE() AND TABLE_TYPE='BASE TABLE' ORDER BY TABLE_NAME
                """;
            using var reader=names.ExecuteReader();
            while(reader.Read())
                if(!charactersOnly || reader.GetString(0)=="local_entry_characters")tables.Add(reader.GetString(0));
        }
        var image=new List<object>();
        foreach(var table in tables)
        {
            string quoted="`"+table.Replace("`","``",StringComparison.Ordinal)+"`";
            using var command=new MySqlCommand("SHOW CREATE TABLE "+quoted,db,transaction);
            string schema;
            using(var structure=command.ExecuteReader())
            {Check.True(structure.Read());schema=structure.GetString(1);}
            command.CommandText="SELECT * FROM "+quoted;
            using var reader=command.ExecuteReader();var rows=new List<string>();string[] columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            while(reader.Read())
            {object?[] values=Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray();rows.Add(JsonSerializer.Serialize(values));}
            rows.Sort(StringComparer.Ordinal);image.Add(new{Name=table,Sql=schema,Columns=columns,Rows=rows});
        }
        transaction.Commit();
        return JsonSerializer.Serialize(image);
    }
    private static void RejectConstraint(MySqlConnectionFactory factory,string sql,int number)
    {
        try{Sql(factory,sql);}
        catch(MySqlException error){Check.Equal(number,error.Number);return;}
        throw new InvalidOperationException("Expected production MySQL constraint rejection");
    }

    internal sealed class SyntheticTemplates : ILocalCharacterTemplates
    {
        private static readonly string[] Keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
        public LocalCharacterTemplate? Get(byte job)
        {
            if(job!=0)return null;
            var values=Keys.ToImmutableDictionary(key=>key,key=>key=="hp_max"?100L:key=="mp_max"?80L:1L);
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("SyntheticTemplates job0 100/80/all-other-1")));
            return new(job,new(values),hash);
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Module {get;init;}
        public required DiagnosticTap Sink {get;init;}
        public required MySqlConnectionFactory Database {get;init;}
        public required Guid DatabaseId {get;init;}
        public required MySqlWriteLease Lease {get;init;}
        public MySqlTestDatabase? OwnedDatabase {get;init;}
        public required string TracePath {get;init;}
        public ConcurrentQueue<GameSession> Sessions {get;}=new();
        public IEnumerable<GameSession> GameSessions=>Sessions.Where(s=>s.Snapshot.Get<LocalAccountSnapshot>()!=null);
        private int _disposed;
        public static async Task<Fixture> Create(MySqlTestDatabase? database=null,Func<ILocalEntryStore,ILocalEntryStore>? storeFactory=null,TraceGate? traceGate=null,bool duelChannels=false,ILocalTownRoutes? towns=null,
            ILocalArcadeCatalog? arcadeCatalog=null,bool delegatedCombat=true,ILocalCharacterTemplates? templates=null,bool oculusChannels=false,bool nativeChannelInformation=false,
            Guid? restartDatabaseId=null,LocalAdventureDirectory? adventure=null,ILocalAradRosterProvider? aradPresets=null,IEnumerable<KeyValuePair<RouteKey,IFrameHandler>>? aradRoutes=null)
        {
            string folder=Path.Combine(Program.Work,"entry-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var target=database??await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;TcpServer? server=null;LocalEntryModule? module=null;DiagnosticTap? sink=null;
            try
            {
                lease=restartDatabaseId is Guid existing
                    ?await MySqlWriteLease.AcquireAsync(target.Factory,existing,default)
                    :await MySqlLocalEntryTests.Activate(target);
                var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
                Guid databaseId;
                await using(var db=await target.Factory.OpenAsync(default))
                    databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!.DatabaseId;
                string trace=Path.Combine(folder,"frames.jsonl");sink=new DiagnosticTap(trace,traceGate);
                ILocalEntryStore executorStore=storeFactory?.Invoke(store) ?? store;Fixture? result=null;
                string channelSource=oculusChannels?SyntheticChannelScript.Replace("`synthetic-only`","`[town]` 0 0 0 0 0 0 100 0 0 0 0 ``",StringComparison.Ordinal):SyntheticChannelScript;
                var catalog=duelChannels||oculusChannels?LocalChannelCatalog.Parse(channelSource.Replace("[/server]","501 `free` 13 `[pvp]`\n252 `ranked` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n[/server]",StringComparison.Ordinal),includeOculus:oculusChannels):null;
                module=new LocalEntryModule(executorStore,catalog?.ChannelScript ?? Encoding.UTF8.GetBytes(SyntheticChannelScript),()=>server!.GamePort,catalog,id=>server!.GameChannelPort(id),adventureDirectory:adventure);
                var options=new ServerOptions{ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1,
                    AdditionalGameChannels=duelChannels?new(){[251]=0,[252]=0}:[]};
                if(oculusChannels)options.ConfigureLocalGameChannels();
                var routes=arcadeCatalog is null?module.Routes():LocalArcadeModule.Routes(module.Routes());
                if(aradPresets!=null)routes=routes.Concat(LocalAradPresetModule.Routes(aradPresets));
                server=new(options,
                    RouteRegistry.Foundation(routes.Concat(aradRoutes??[]),preserveEntryEvidence:false),sink,NullLogger.Instance,
                    ()=>{ICommandExecutor executor=new LocalEntryExecutor(executorStore,templates??new SyntheticTemplates(),towns);
                        if(arcadeCatalog is not null)executor=new LocalArcadeExecutor(executorStore,arcadeCatalog,executor,delegatedCombat);
                        if(aradPresets!=null)executor=new LocalAradPresetExecutor(store,executor);
                        var session=new GameSession(1,new ChannelEntryExecutor(executor));result!.Sessions.Enqueue(session);return session;},module,nativePartyNotices:nativeChannelInformation,nativeChannelInformation:nativeChannelInformation);
                result=new(){Store=store,Server=server,Module=module,Sink=sink,Database=target.Factory,DatabaseId=databaseId,Lease=lease,
                    OwnedDatabase=database is null?target:null,TracePath=trace};
                await server.StartAsync();return result;
            }
            catch
            {
                await DisposeResources(server,module,sink,lease,database is null?target:null);
                throw;
            }
        }
        public MySqlStateStore ColdStore()=>new(Lease);
        public ValueTask DisposeAsync()=>Interlocked.Exchange(ref _disposed,1)==0
            ?DisposeResources(Server,Module,Sink,Lease,OwnedDatabase):ValueTask.CompletedTask;
        private static async ValueTask DisposeResources(TcpServer? server,LocalEntryModule? module,DiagnosticTap? sink,
            MySqlWriteLease? lease,MySqlTestDatabase? database)
        {
            try {if(server is not null)await server.DisposeAsync();}
            finally
            {
                try {module?.Dispose();if(sink is not null)await sink.DisposeAsync();}
                finally
                {
                    try {if(lease is not null)await lease.DisposeAsync();}
                    finally {if(database is not null)await database.DisposeAsync();}
                }
            }
        }
    }
    private sealed class TraceGate(Func<FrameTrace,bool> predicate)
    {
        private int _once;
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask Wait(FrameTrace trace){if(predicate(trace) && Interlocked.Exchange(ref _once,1)==0){Entered.TrySetResult();await Release.Task;}}
    }
    private sealed class DiagnosticTap(string path,TraceGate? gate) : IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,1);
        public ConcurrentQueue<FrameTrace> Traces {get;}=new();
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {Traces.Enqueue(trace);await _file.RecordAsync(trace,token);if(gate!=null)await gate.Wait(trace);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
    private sealed class CommitFaultStore(ILocalEntryStore inner) : ILocalEntryStore
    {
        private int _armed;
        public void Arm()=>Interlocked.Exchange(ref _armed,1);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>inner.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>inner.ReadLocalEntryAsync(owner,epoch,token);
        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)=>inner.IsLocalNameAvailableAsync(expected,name,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>inner.PrepareLoginAsync(owner,token);
        public async ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>
            Wrap(await inner.PrepareCreateAsync(expected,name,template,created,token));
        public async ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>
            Wrap(await inner.PrepareSaveAsync(expected,next,releaseOwner,token));
        public async ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
            ImmutableArray<LocalQuestDefinition> definitions,CancellationToken token)=>
            Wrap(await inner.PrepareTownArrivalAsync(expected,next,definitions,token));
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>inner.ReleaseOwnerAsync(owner,token);
        private IPreparedLocalEntryWrite Wrap(IPreparedLocalEntryWrite prepared)=>Interlocked.Exchange(ref _armed,0)==1?new CommitFault(prepared):prepared;
        private sealed class CommitFault(IPreparedLocalEntryWrite prepared) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed=>prepared.Proposed;
            public void Commit()=>throw new LocalEntryPersistenceException("Commit",new IOException("Synthetic definite failure before MySQL COMMIT"));
            public void Dispose()=>prepared.Dispose();
        }
    }

    private sealed class GatedStore(ILocalEntryStore inner,bool ignoreCancellation) : ILocalEntryStore
    {
        private int _once;
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>inner.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>inner.ReadLocalEntryAsync(owner,epoch,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>inner.PrepareLoginAsync(owner,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>inner.PrepareCreateAsync(expected,name,template,created,token);
        public async ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {
            if(next.Selected?.X==777 && Interlocked.Exchange(ref _once,1)==0)
            {Entered.TrySetResult();if(ignoreCancellation)await Release.Task;else await Release.Task.WaitAsync(token);}
            return await inner.PrepareSaveAsync(expected,next,releaseOwner,ignoreCancellation?CancellationToken.None:token);
        }
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>inner.ReleaseOwnerAsync(owner,token);
    }
    private sealed class LeaseReadGateStore(ILocalEntryStore inner) : ILocalEntryStore
    {
        private int _armed,_prepared;
        public int PreparedWrites=>Volatile.Read(ref _prepared);
        public Func<string>? ReadRowsBeforeRelease {get;set;}
        public string? RowsBeforeRelease {get;private set;}
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Arm()=>Interlocked.Exchange(ref _armed,1);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>inner.InitializeLocalEntryAsync(token);
        public async Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {
            var result=await inner.ReadLocalEntryAsync(owner,epoch,token);
            if(Interlocked.Exchange(ref _armed,0)==1)
            {
                Entered.TrySetResult();
                // Deliberately return late despite cancellation, after reading
                // a once-valid durable lease. Production must fence this result.
                await Release.Task;
            }
            return result;
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)
        {Interlocked.Increment(ref _prepared);return inner.PrepareLoginAsync(owner,token);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)
        {Interlocked.Increment(ref _prepared);return inner.PrepareCreateAsync(expected,name,template,created,token);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {Interlocked.Increment(ref _prepared);return inner.PrepareSaveAsync(expected,next,releaseOwner,token);}
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)
        {if(ReadRowsBeforeRelease!=null)RowsBeforeRelease=ReadRowsBeforeRelease();return inner.ReleaseOwnerAsync(owner,token);}
    }
}
