using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static byte[] HotkeyRequest(string text)
    {
        var bytes=Encoding.ASCII.GetBytes(text);var body=new byte[4+bytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)bytes.Length);bytes.CopyTo(body,4);return body;
    }
    private static Task HotkeyVectors()
    {
        // Opaque synthetic bytes, not a claim about the native key-name grammar.
        byte[] request=[3,0,0,0,88,9,10];
        Check.Equal((ushort)198,LocalHotkeyPackets.SaveOpcode);Check.Equal((ushort)440,LocalHotkeyPackets.NotificationOpcode);
        Check.Bytes([88,9,10],LocalHotkeyPackets.ReadSave(request).ToArray());
        Check.Bytes([0,3,0,0,0,88,9,10],LocalHotkeyPackets.Restore(request.AsSpan(4)));
        foreach(var body in new[]{Array.Empty<byte>(),new byte[4],request[..^1],request.Concat(new byte[]{0}).ToArray(),new byte[]{255,255,255,255,1},HotkeyRequest(new string('x',1400))})
            Check.Throws<ProtocolException>(()=>LocalHotkeyPackets.ReadSave(body));
        Check.Equal(1399,LocalHotkeyPackets.ReadSave(HotkeyRequest(new string('x',1399))).Length);
        Check.Throws<ArgumentException>(()=>LocalHotkeyPackets.Restore([]));
        Check.Throws<ArgumentException>(()=>LocalHotkeyPackets.Restore(new byte[1400]));
        return Task.CompletedTask;
    }
    private static async Task HotkeyRoundTrip()
    {
        LeaseReadGateStore? observed=null;await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));
        var first=HotkeyRequest("x");var second=HotkeyRequest(new string('x',1399));
        ushort id;
        using(var client=await Open(f))
        {
            await List(client);id=await Create(client,"KEYSAVE",2);await EnterTown(client,3,id);
            var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(!f.Sink.Traces.Any(t=>t.Opcode==440&&t.Outcome=="Sent"));
            await Send(client,198,first,40);await Barrier(client,41);
            var saved=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Bytes(first[4..],saved.Hotkeys.ToArray());
            Check.Equal(System.Text.Json.JsonSerializer.Serialize(before.Selected),System.Text.Json.JsonSerializer.Serialize(saved.Selected));
            Check.Equal(before.Phase,saved.Phase);Check.Equal(before.AssetRevision,saved.AssetRevision);
            var cold=await f.ColdStore().ReadLocalEntryAsync(saved.OwnerGuid,saved.Epoch,default);
            Check.True(LocalAssetsRules.SameAccountFacts(saved,cold));
            Check.True(!LocalAssetsRules.SameAccountFacts(saved,cold with {Hotkeys=[]}));
            int writes=observed!.PreparedWrites;
            await Send(client,198,first,42);await Barrier(client,43);Check.Equal(writes,observed.PreparedWrites);
            await Send(client,197,GameOptionRequest(true),44);await Barrier(client,45);
            Check.Bytes(first[4..],session.Snapshot.Get<LocalAccountSnapshot>()!.Hotkeys.ToArray());
            Check.True(!f.Sink.Traces.Any(t=>t.Opcode==198&&t.Outcome=="Sent"));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var next=await Open(f))
        {
            await ReadExpected(next,0,173,0);var restored=await ReadExpected(next,0,440,0);
            Check.Equal((byte)0,restored.Body[0]);Check.Bytes(first,restored.Body[1..]);
            // Character/scene initialization follows the login-time restoration.
            // Reapply the committed settings after the final full actor update.
            await List(next,49);await EnterTown(next,50,id);
            Check.Bytes(GameOptionRequest(true),(await ReadExpected(next,0,173,54)).Body[..376]);
            Check.Bytes(first,(await ReadExpected(next,0,440,54)).Body[1..]);
            // Repeated ready synchronization must not keep resetting the UI.
            await Send(next,120,[],55);await ReadExpected(next,1,120,55);await Barrier(next,56);
            await Send(next,198,second,60);await Barrier(next,61);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var final=await Open(f);await ReadExpected(final,0,173,0);
        Check.Bytes(second,(await ReadExpected(final,0,440,0)).Body[1..]);
        // Bad framing closes the connection without overwriting the last snapshot.
        await Send(final,198,second[..^1],48);await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await Open(f);await ReadExpected(reconnect,0,173,0);
        Check.Bytes(second,(await ReadExpected(reconnect,0,440,0)).Body[1..]);
        static async Task Barrier(Socket socket,ushort sequence)
        {await Send(socket,1715,new byte[17],sequence);await ReadExpected(socket,1,1715,sequence);}
    }
    private static async Task HotkeyRollback()
    {
        CommitFaultStore? fault=null;
        await using var f=await Fixture.Create(storeFactory:store=>fault=new(store));using var client=await Open(f);
        var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var data=ImmutableArray.CreateRange(HotkeyRequest("0,88;1,67;")[4..]);
        using(var canceled=await f.Store.PrepareSaveAsync(before,before with {Hotkeys=data},false,default)){}
        Check.Equal(0,(await f.Store.ReadLocalEntryAsync(session.Id,before.Epoch,default)).Hotkeys.Length);
        Sql(f.Database,"""
            CREATE TRIGGER fail_options BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NOT (NEW.hotkeys <=> OLD.hotkeys) THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='options prepare failure';
                END IF;
            END
            """);
        var failed=await session.SubmitAsync(new LocalSaveHotkeysCommand(data));
        Check.Equal(LocalEntryStatus.PersistenceFailure,((LocalEntryOutcome)failed.Outcome!).Status);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Sql(f.Database,"DROP TRIGGER fail_options");
        fault!.Arm();
        failed=await session.SubmitAsync(new LocalSaveHotkeysCommand(data));
        Check.Equal("Commit",((LocalEntryOutcome)failed.Outcome!).FailurePhase);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Check.Equal(0L,Scalar(f.Database,"SELECT length(hotkeys) FROM local_entry_accounts"));
        using var replacement=await Open(f);
        try{using var stale=await f.Store.PrepareSaveAsync(before,before with {Hotkeys=data},false,default);throw new Exception("Retired owner saved options");}
        catch(LocalEntryLeaseException){}
        Check.Equal(0L,Scalar(f.Database,"SELECT length(hotkeys) FROM local_entry_accounts"));
    }
}
