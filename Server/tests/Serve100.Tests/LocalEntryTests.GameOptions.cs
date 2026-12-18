using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static byte[] GameOptionRequest(bool repeat)
    {
        // Independent synthetic native block: 186 U16 values; rapid attack is index52.
        var body=new byte[376];body[0]=0x74;body[1]=1;body[4]=1;
        body[4+52*2]=(byte)(repeat?1:0);body[^2]=0x34;body[^1]=0x12;
        return body;
    }
    private static Task GameOptionVectors()
    {
        var request=GameOptionRequest(true);var data=LocalGameOptionPackets.ReadSave(request);
        Check.Equal((ushort)197,LocalGameOptionPackets.SaveOpcode);Check.Equal((ushort)173,LocalGameOptionPackets.NotificationOpcode);
        Check.Bytes(request[4..],data.ToArray());
        var restored=LocalGameOptionPackets.Restore(data.AsSpan());
        Check.Equal(384,restored.Length);Check.Bytes(request,restored[..376]);Check.Bytes(new byte[8],restored[376..]);
        foreach(var body in new[]{Array.Empty<byte>(),request[..^1],request.Concat(new byte[]{0}).ToArray(),new byte[376]})
            Check.Throws<ProtocolException>(()=>LocalGameOptionPackets.ReadSave(body));
        Check.Throws<ArgumentException>(()=>LocalGameOptionPackets.Restore(new byte[371]));
        return Task.CompletedTask;
    }
    private static async Task GameOptionRoundTrip()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));
        using(var client=await Open(f))
        {
            await List(client);var id=await Create(client,"OPTIONA",2);await EnterTown(client,3,id);
            var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var request=GameOptionRequest(true);
            await Send(client,197,request,40);await SaveBarrier(client,41);
            var saved=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Bytes(request[4..],saved.GameOptions.ToArray());Check.Equal(System.Text.Json.JsonSerializer.Serialize(before.Selected),System.Text.Json.JsonSerializer.Serialize(saved.Selected));
            Check.Equal(before.Phase,saved.Phase);Check.Equal(before.AssetRevision,saved.AssetRevision);
            int writes=observed!.PreparedWrites;
            await Send(client,197,request,42);await SaveBarrier(client,43);Check.Equal(writes,observed.PreparedWrites);
            Check.True(!f.Sink.Traces.Any(t=>t.Opcode==197 && t.Outcome=="Sent"));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var next=await Open(f))
        {
            var packet=await ReadExpected(next,0,173,0);Check.Bytes(GameOptionRequest(true),packet.Body[..376]);
            Check.Bytes(new byte[8],packet.Body[376..]);
            await Send(next,197,GameOptionRequest(false),44);await SaveBarrier(next,45);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var final=await Open(f);Check.Bytes(GameOptionRequest(false),(await ReadExpected(final,0,173,0)).Body[..376]);
        // A heartbeat is ordered after the save and has no character/phase mutation.
        static async Task SaveBarrier(System.Net.Sockets.Socket socket,ushort sequence)
        {
            await Send(socket,1715,new byte[17],sequence);await ReadExpected(socket,1,1715,sequence);
        }
    }
    private static async Task GameOptionRollback()
    {
        CommitFaultStore? fault=null;
        await using var f=await Fixture.Create(storeFactory:store=>fault=new(store));using var client=await Open(f);
        var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var data=ImmutableArray.CreateRange(GameOptionRequest(true)[4..]);
        using(var canceled=await f.Store.PrepareSaveAsync(before,before with {GameOptions=data},false,default)){}
        Check.Equal(0,(await f.Store.ReadLocalEntryAsync(session.Id,before.Epoch,default)).GameOptions.Length);
        Sql(f.Database,"""
            CREATE TRIGGER fail_options BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NOT (NEW.game_options <=> OLD.game_options) THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='options prepare failure';
                END IF;
            END
            """);
        var failed=await session.SubmitAsync(new LocalSaveGameOptionsCommand(data));
        Check.Equal(LocalEntryStatus.PersistenceFailure,((LocalEntryOutcome)failed.Outcome!).Status);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Sql(f.Database,"DROP TRIGGER fail_options");
        fault!.Arm();
        failed=await session.SubmitAsync(new LocalSaveGameOptionsCommand(data));
        Check.Equal("Commit",((LocalEntryOutcome)failed.Outcome!).FailurePhase);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Check.Equal(0L,Scalar(f.Database,"SELECT length(game_options) FROM local_entry_accounts"));
        using var replacement=await Open(f);
        try{using var stale=await f.Store.PrepareSaveAsync(before,before with {GameOptions=data},false,default);throw new Exception("Retired owner saved options");}
        catch(LocalEntryLeaseException){}
        Check.Equal(0L,Scalar(f.Database,"SELECT length(game_options) FROM local_entry_accounts"));
    }
}
