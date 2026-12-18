using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static byte[] QuickChatRequest(byte block,byte marker)
    {
        var body=new byte[305];body[0]=block;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),300);
        for(int slot=0;slot<5;slot++)
        {
            body[5+slot*60]=marker;body[6+slot*60]=(byte)(slot+1);
            // Native saves complete slots, including opaque bytes after NUL.
            body[64+slot*60]=0xA7;
        }
        return body;
    }
    private static Task QuickChatVectors()
    {
        var request=QuickChatRequest(1,0xC4);var dto=LocalQuickChatPackets.ReadSave(request);
        Check.Equal((byte)1,dto.Block);Check.Bytes(request[5..],dto.Data.ToArray());
        var options=GameOptionRequest(true)[4..];var first=QuickChatRequest(0,0xA1)[5..];
        var restored=LocalGameOptionPackets.Restore(options,first,dto.Data.AsSpan());
        Check.Equal(984,restored.Length);Check.Bytes(GameOptionRequest(true),restored[..376]);
        Check.Equal(300u,BinaryPrimitives.ReadUInt32LittleEndian(restored.AsSpan(376)));
        Check.Bytes(first,restored[380..680]);Check.Equal(300u,BinaryPrimitives.ReadUInt32LittleEndian(restored.AsSpan(680)));
        Check.Bytes(dto.Data.ToArray(),restored[684..]);
        var absent=LocalGameOptionPackets.Restore(options,[],dto.Data.AsSpan());
        Check.Equal(984,absent.Length);Check.Equal(300u,BinaryPrimitives.ReadUInt32LittleEndian(absent.AsSpan(376)));
        Check.Bytes(new byte[300],absent[380..680]);Check.Equal(300u,BinaryPrimitives.ReadUInt32LittleEndian(absent.AsSpan(680)));
        Check.Bytes(dto.Data.ToArray(),absent[684..]);
        var missingSecond=LocalGameOptionPackets.Restore(options,first,[]);
        Check.Bytes(first,missingSecond[380..680]);Check.Bytes(new byte[300],missingSecond[684..]);
        Check.Equal(300u,BinaryPrimitives.ReadUInt32LittleEndian(missingSecond.AsSpan(680)));
        Check.Equal(384,LocalGameOptionPackets.Restore(options).Length);
        foreach(var malformed in new[]{Array.Empty<byte>(),request[..^1],request.Concat(new byte[]{0}).ToArray(),
            new byte[305],request.Select((b,i)=>i==0?(byte)2:b).ToArray(),
            request.Select((b,i)=>i>=5&&i<65?(byte)1:b).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalQuickChatPackets.ReadSave(malformed));
        Check.Throws<ArgumentException>(()=>LocalGameOptionPackets.Restore(options,new byte[299],[]));
        Check.Throws<ArgumentException>(()=>LocalGameOptionPackets.Restore([],first,[]));
        return Task.CompletedTask;
    }
    private static async Task QuickChatRoundTrip()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));
        var first=QuickChatRequest(0,0xC4);var second=QuickChatRequest(1,0xD6);
        using(var client=await Open(f))
        {
            var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            await Send(client,368,first,40);await QuickChatBarrier(client,41);
            await Send(client,368,second,42);await QuickChatBarrier(client,43);
            var saved=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Bytes(first[5..],saved.QuickChat.First.ToArray());Check.Bytes(second[5..],saved.QuickChat.Second.ToArray());
            Check.Equal(before.Phase,saved.Phase);Check.Equal(before.AssetRevision,saved.AssetRevision);
            Check.True(saved.GameOptions.IsDefaultOrEmpty);
            Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Opcode is 173 or 368));
            int writes=observed!.PreparedWrites;
            await Send(client,368,second,44);await QuickChatBarrier(client,45);Check.Equal(writes,observed.PreparedWrites);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var next=await Open(f))
        {
            // Stored chat alone cannot synthesize or reset the missing option block.
            await QuickChatBarrier(next,46);
            await Send(next,197,GameOptionRequest(true),47);
            var restored=await ReadExpected(next,0,173,47);
            Check.Bytes(LocalGameOptionPackets.Restore(GameOptionRequest(true)[4..],first[5..],second[5..]),restored.Body);
            var replacement=QuickChatRequest(0,0xE1);await Send(next,368,replacement,48);await QuickChatBarrier(next,49);
            first=replacement;
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var final=await Open(f);
        Check.Bytes(LocalGameOptionPackets.Restore(GameOptionRequest(true)[4..],first[5..],second[5..]),
            (await ReadExpected(final,0,173,0)).Body);
        Check.True(!f.Sink.Traces.Any(t=>t.Opcode==368&&t.Outcome=="Sent"));
    }
    private static async Task QuickChatRollback()
    {
        CommitFaultStore? fault=null;
        await using var f=await Fixture.Create(storeFactory:s=>fault=new(s));using var client=await Open(f);
        var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var data=ImmutableArray.CreateRange(QuickChatRequest(0,0xC4)[5..]);
        var state=before.QuickChat with {First=data};
        using(var canceled=await f.Store.PrepareSaveAsync(before,before with {QuickChat=state},false,default)){}
        Check.True((await f.Store.ReadLocalEntryAsync(session.Id,before.Epoch,default)).QuickChat.First.IsEmpty);
        Sql(f.Database,"CREATE TRIGGER fail_quick_chat BEFORE INSERT ON local_account_quick_chat FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quick chat prepare failure'");
        var failed=await session.SubmitAsync(new LocalSaveQuickChatCommand(0,data));
        Check.Equal(LocalEntryStatus.PersistenceFailure,((LocalEntryOutcome)failed.Outcome!).Status);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Sql(f.Database,"DROP TRIGGER fail_quick_chat");fault!.Arm();
        failed=await session.SubmitAsync(new LocalSaveQuickChatCommand(0,data));
        Check.Equal("Commit",((LocalEntryOutcome)failed.Outcome!).FailurePhase);
        Check.Equal(0L,Scalar(f.Database,"SELECT COUNT(*) FROM local_account_quick_chat"));
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        using var replacement=await Open(f);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var stale=await f.Store.PrepareSaveAsync(before,before with {QuickChat=state},false,default);});
        Check.Equal(0L,Scalar(f.Database,"SELECT COUNT(*) FROM local_account_quick_chat"));
    }
    private static async Task QuickChatIsolation()
    {
        await using var f=await Fixture.Create();using var client=await Open(f);
        var before=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
        var first=ImmutableArray.CreateRange(QuickChatRequest(0,0xC4)[5..]);
        var second=ImmutableArray.CreateRange(QuickChatRequest(1,0xD6)[5..]);
        using(var saved=await f.Store.PrepareSaveAsync(before,before with {QuickChat=new(first,[])},false,default))saved.Commit();
        var current=await f.ColdStore().ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        Check.Bytes(first.ToArray(),current.QuickChat.First.ToArray());Check.True(current.QuickChat.Second.IsEmpty);
        // An older same-owner snapshot cannot overwrite the other half.
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var stale=await f.Store.PrepareSaveAsync(before,before with {QuickChat=new([],second)},false,default);});
        using(var saved=await f.Store.PrepareSaveAsync(current,current with {QuickChat=new(first,second)},false,default))saved.Commit();
        current=await f.ColdStore().ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        Check.Bytes(second.ToArray(),current.QuickChat.Second.ToArray());
        var otherOwner=Guid.NewGuid();LocalAccountSnapshot other;
        using(var login=await f.Store.PrepareLoginAsync(otherOwner,"cloud:17",default)){login.Commit();other=login.Proposed;}
        Check.True(!other.QuickChat.HasSavedBlock);
        using(var saved=await f.Store.PrepareSaveAsync(other,other with {QuickChat=new([],second)},false,default))saved.Commit();
        var otherCold=await f.ColdStore().ReadLocalEntryAsync(otherOwner,other.Epoch,default);
        Check.True(otherCold.QuickChat.First.IsEmpty);Check.Bytes(second.ToArray(),otherCold.QuickChat.Second.ToArray());
        Check.True(LocalQuickChatRules.Same(current.QuickChat,(await f.ColdStore().ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default)).QuickChat));
        Sql(f.Database,"CREATE TRIGGER fail_quick_chat_update BEFORE UPDATE ON local_account_quick_chat FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quick chat atomic failure'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try
                {using var denied=await f.Store.PrepareSaveAsync(current,current with {GameOptions=ImmutableArray.CreateRange(GameOptionRequest(true)[4..]),QuickChat=new(second,first)},false,default);}
                catch(LocalEntryPersistenceException failure)
                {
                    Check.Equal("Prepare",failure.Phase);
                    Check.True(failure.InnerException is MySqlConnector.MySqlException {Message:"quick chat atomic failure"});
                    throw;
                }
            });
        }
        finally{Sql(f.Database,"DROP TRIGGER fail_quick_chat_update");}
        var untouched=await f.ColdStore().ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        Check.True(untouched.GameOptions.IsEmpty);Check.True(LocalQuickChatRules.Same(current.QuickChat,untouched.QuickChat));
    }
    private static async Task QuickChatBarrier(System.Net.Sockets.Socket socket,ushort sequence)
    {await Send(socket,1715,new byte[17],sequence);await ReadExpected(socket,1,1715,sequence);}
}
