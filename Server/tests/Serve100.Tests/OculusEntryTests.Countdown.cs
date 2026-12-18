using System.Net.Sockets;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusEntryTests
{
    private sealed class CountdownClock:TimeProvider
    {
        public long Timestamp=1000;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Interlocked.Read(ref Timestamp);
    }
    private static IEnumerable<(string,Func<Task>)> CountdownCases()
    {
        yield return("Oculus countdown admits guide and single without C15 C16 exactly once after the boundary and cold-recovers its joint debit",CountdownAdmission);
        yield return("Oculus countdown canceled or replaced party cannot admit from an old timer",CountdownCancellation);
        yield return("Oculus countdown rejects corrupt preparation without publishing actor space or charging assets",CountdownRejectedPreparation);
        yield return("Oculus countdown discarded prepare SQL rejection and known commit-stage rollback preserve every asset and stop automatic retries",CountdownKnownRollback);
        yield return("Oculus countdown unknown COMMIT before or after storage preserves the error retires owner and cold-recovers actual debit",CountdownUnknownCommit);
        yield return("Oculus real TCP countdown activates the native loader before entry notices without a forged ACK16 or ordinary N9 party replacement",CountdownTcp);
        yield return("Oculus real TCP known countdown commit-stage rollback cancels the same party without entry notices debit or connection retirement",CountdownTcpRollback);
        yield return("Oculus exhausted guide and single entry refuses start over real TCP without countdown failure refund notice or another debit",CountdownExhaustedTcp);
    }
    private static async Task ArmOnly(OculusPartyTests.Fixture f,GameSession owner,ushort mode)
    {
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        Check.Equal(LocalEntryStatus.OculusAreaChanged,((LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token)).Outcome!).Status);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
    }
    private static async Task CountdownAdmission()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(admission:true,monotonicClock:clock,mySql:true);
            OculusLayoutTests.Enable(f.Catalog);
            var owner=await f.EnterOwner();await ArmOnly(f,owner,mode);var before=await Capture(f,owner);var id=f.Party.PartyId;
            foreach(long timestamp in new[]{1000L,5999L})
            {
                clock.Timestamp=timestamp;
                Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(id),f.Token)).Outcome!).Result);
                await Unchanged(f,owner,before);
            }
            Check.True(!LocalOculusStartRules.Due(f.Party with {Mode=0},6000,1000));
            clock.Timestamp=6000;
            var started=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(id),f.Token)).Outcome!;
            Check.Equal(LocalDungeonStatus.EntryStarted,started.Result);Check.Equal(LocalDungeonPhase.Loading,started.Run.Phase);
            Check.Equal(id,started.Run.RunId);Check.Equal(Dungeon(mode),started.Run.Definition!.Id);
            Check.Equal(LocalOculusPhase.Running,f.Party.Phase);Check.Equal(before.Account.Selected!.Revision+1,f.Account.Selected!.Revision);
            Check.Equal((ushort)30,f.Account.Selected.Gameplay.Progression.Fatigue);
            var after=await Capture(f,owner);var saved=await Cold(f,f.Account);
            Check.Equal((ushort)30,saved.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(before.Assets.Receipts.Count+3,saved.Assets.Receipts.Count);
            Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(id),f.Token)).Outcome!).Result);
            Check.Equal(LocalDungeonStatus.EntryReplay,(await Enter(owner,Request(mode),f.Token)).Result);
            Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(
                new LocalOculusFailCommand {ExpectedStartingPartyId=id},f.Token)).Outcome!).Result);
            await Unchanged(f,owner,after);
        }
    }
    private static async Task CountdownCancellation()
    {
        var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(admission:true,monotonicClock:clock,mySql:true);
        var owner=await f.EnterOwner();await ArmOnly(f,owner,2);var id=f.Party.PartyId;var before=await Capture(f,owner);
        clock.Timestamp=6000;
        Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(Guid.NewGuid()),f.Token)).Outcome!).Result);
        await Unchanged(f,owner,before);
        Check.Equal(LocalOculusStatus.Failed,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusFailCommand(),f.Token)).Outcome!).Result);
        string canceled=await f.ReadMySqlImageAsync();
        Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(id),f.Token)).Outcome!).Result);
        Check.Equal(canceled,await f.ReadMySqlImageAsync());
        Check.Equal(LocalEntryStatus.OculusAreaChanged,((LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,1,990,328,5,81,2),f.Token)).Outcome!).Status);
        await ArmOnly(f,owner,6);clock.Timestamp=11000;
        Check.True(f.Party.PartyId!=id);
        Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(
            new LocalOculusFailCommand {ExpectedStartingPartyId=id},f.Token)).Outcome!).Result);
        Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(id),f.Token)).Outcome!).Result);
        Check.Equal(canceled,await f.ReadMySqlImageAsync());Check.Equal((ushort)60,f.Account.Selected!.Gameplay.Progression.Fatigue);
    }
    private static async Task CountdownRejectedPreparation()
    {
        var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(admission:true,monotonicClock:clock,mySql:true);
        var faults=new FaultStore(f.AssetsStore);f.AdmissionStore=faults;var owner=await f.EnterOwner();await ArmOnly(f,owner,2);
        var before=await Capture(f,owner);faults.Next=Fault.Corrupt;clock.Timestamp=6000;
        var failed=(LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(f.Party.PartyId),f.Token)).Outcome!;
        Check.Equal(LocalOculusStatus.Failed,failed.Result);Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);
        Check.Equal(before.Database,await f.ReadMySqlImageAsync());Check.Equal(0,faults.Calls);Check.Equal(1,faults.Disposals);
        Check.Equal(before.Space,owner.Snapshot.Get<LocalDungeonActorSpace>());
        Check.Equal(before.Account,f.Account);Check.Equal(before.Selector,owner.Snapshot.Get<LocalDungeonState>());
        clock.Timestamp=12000;
        Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(f.Party.PartyId),f.Token)).Outcome!).Result);
        Check.Equal(before.Database,await f.ReadMySqlImageAsync());
    }
    private static async Task CountdownUnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(admission:true,monotonicClock:clock,mySql:true);
            var faults=new FaultStore(f.AssetsStore);f.AdmissionStore=faults;var owner=await f.EnterOwner();await ArmOnly(f,owner,2);
            var before=await Capture(f,owner);faults.Next=fault;clock.Timestamp=6000;Exception? observed=null;
            try{await owner.SubmitAsync(new LocalOculusClockCommand(f.Party.PartyId),f.Token);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(faults.Cause,observed));await owner.Completion.WaitAsync(f.Token);
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(before.Party,owner.Snapshot.Get<LocalOculusState>());Check.Equal(before.Space,owner.Snapshot.Get<LocalDungeonActorSpace>());
            Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);
            var saved=await Cold(f,before.Account);bool committed=fault==Fault.After;
            Check.Equal((ushort)(committed?30:60),saved.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(before.Assets.Receipts.Count+(committed?3:0),saved.Assets.Receipts.Count);
        }
    }
    private static async Task CountdownKnownRollback()
    {
        foreach(string fault in new[]{"discard","prepare","commit"})
        {
            var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(admission:true,monotonicClock:clock,mySql:true);
            OculusLayoutTests.Enable(f.Catalog);
            var faults=fault=="commit"?new FaultStore(f.AssetsStore):null;
            if(faults is not null)f.AdmissionStore=faults;
            var owner=await f.EnterOwner();await ArmOnly(f,owner,2);
            if(fault=="prepare")await InstallPrepareFault(f,"synthetic Oculus countdown rollback");
            var before=await Capture(f,owner);var tick=new LocalOculusClockCommand(f.Party.PartyId);
            if(faults is not null)faults.Next=Fault.KnownRollback;
            clock.Timestamp=6000;
            if(fault=="discard")
            {
                var effect=await Direct(f).ExecuteAsync(tick,new(owner.Id,owner.Snapshot),f.Token);
                Check.True(effect.Prepared is not null);var pending=effect.Prepared!;
                try{Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)pending.Success.Outcome!).Result);}
                finally{pending.Dispose();pending.Dispose();}
                await Unchanged(f,owner,before);
            }
            else
            {
                var result=(LocalOculusOutcome)(await owner.SubmitAsync(tick,f.Token)).Outcome!;
                Check.Equal(LocalOculusStatus.Failed,result.Result);
                if(!result.Apply)
                {
                    Check.Equal(LocalOculusPhase.Starting,f.Party.Phase);
                    Check.Equal(LocalOculusStatus.Failed,((LocalOculusOutcome)(await owner.SubmitAsync(
                        new LocalOculusFailCommand {ExpectedStartingPartyId=tick.RunId},f.Token)).Outcome!).Result);
                }
                Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);
                Check.Equal(before.Account,f.Account);Check.Equal(before.Database,await f.ReadMySqlImageAsync());
                Check.Equal(before.Space,owner.Snapshot.Get<LocalDungeonActorSpace>());
                Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await owner.SubmitAsync(tick,f.Token)).Outcome!).Result);
                Check.Equal(before.Database,await f.ReadMySqlImageAsync());
            }
            Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);
            if(faults is not null)AssertKnownRollback(faults);
        }
    }
    private static async Task CountdownTcp()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,monotonicClock:clock,ritualClock:true,mySql:true);
            OculusLayoutTests.Enable(f.Catalog);
            var socket=await ArmTcp(f,mode);
            string before=await f.ReadMySqlImageAsync();clock.Timestamp=5999;
            await LocalEntryTests.Send(socket,63,[],13);await LocalEntryTests.ReadExpected(socket,1,63,13);await LocalEntryTests.ReadExpected(socket,0,53,13);
            Check.Equal(before,await f.ReadMySqlImageAsync());clock.Timestamp=6000;
            // No C15/C16 was sent. A forged ACK16 or ordinary N9 would violate
            // this exact native notification sequence, beginning with N27.
            foreach(ushort opcode in new ushort[]{27,5,2,2,1770,28,29,36,2,120,1771,1769})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,opcode,0);
                if(opcode==27)Check.Bytes(new byte[47],packet.Body);
                if(opcode==1770)
                {
                    Check.Equal(360,packet.Body.Length);
                    var roles=Enumerable.Range(0,60).Select(index=>packet.Body[index*6]).ToArray();
                    Check.Equal(2,roles.Count(role=>role==1));Check.Equal(2,roles.Count(role=>role==2));
                    Check.Equal(2,roles.Count(role=>role==3));Check.Equal(1,roles.Count(role=>role==4));Check.Equal(3,roles.Count(role=>role==5));
                    Check.True(Enumerable.Range(0,60).All(index=>packet.Body[index*6+5]==0));
                }
                if(opcode==1771)Check.Bytes(Convert.FromHexString(mode==2?"020000000000000000060000000000":"020000000000000000020000000000"),packet.Body);
                if(opcode==1769)Check.Bytes([1,0,1,0,0,0,1,1,0,1,0,0,0,1,0,0,0,0,0,0,0,0],packet.Body);
            }
            Check.Equal(LocalOculusPhase.Running,f.Party.Phase);Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
            string after=await f.ReadMySqlImageAsync();
            await LocalEntryTests.Send(socket,63,[],14);await LocalEntryTests.ReadExpected(socket,1,63,14);await LocalEntryTests.ReadExpected(socket,0,53,14);
            Check.Equal(after,await f.ReadMySqlImageAsync());Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
    }
    private static async Task<Socket> ArmTcp(OculusPartyTests.Fixture f,ushort mode)
    {
        var socket=await f.Open();await f.EnterTcp(socket);
        var create=Convert.FromHexString("08000300000041424301000000000500000006020007");create[19]=(byte)mode;
        await LocalEntryTests.Send(socket,12,create,10);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
        var party=await LocalEntryTests.ReadExpected(socket,0,9,10);Check.Equal(47,party.Body.Length);
        await LocalEntryTests.Send(socket,36,Convert.FromHexString("5100000002BC020401055100000001000000000000"),11);
        await LocalEntryTests.ReadExpected(socket,0,23,11);await LocalEntryTests.ReadExpected(socket,0,24,11);
        await LocalEntryTests.Send(socket,1736,[],12);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,12)).Body);
        await LocalEntryTests.ReadExpected(socket,0,1771,12);return socket;
    }
    private static async Task CountdownTcpRollback()
    {
        var clock=new CountdownClock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,monotonicClock:clock,ritualClock:true,mySql:true);
        var faults=new FaultStore(f.AssetsStore);f.AdmissionStore=faults;
        var socket=await ArmTcp(f,2);
        string before=await f.ReadMySqlImageAsync();
        faults.Next=Fault.KnownRollback;clock.Timestamp=6000;
        var failed=await LocalEntryTests.ReadExpected(socket,0,1771,0);
        Check.Bytes(Convert.FromHexString("050000000200000000060000000000"),failed.Body);
        Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);Check.Equal((ushort)60,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.True(f.Owner.Snapshot.Active);Check.True(f.Owner.UncertainCommit is null);Check.Equal(before,await f.ReadMySqlImageAsync());
        clock.Timestamp=12000;
        await LocalEntryTests.Send(socket,63,[],20);await LocalEntryTests.ReadExpected(socket,1,63,20);await LocalEntryTests.ReadExpected(socket,0,53,20);
        Check.Equal(before,await f.ReadMySqlImageAsync());Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        AssertKnownRollback(faults);
    }

    private static async Task CountdownExhaustedTcp()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            var clock=new CountdownClock();
            await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,monotonicClock:clock,ritualClock:true,mySql:true);
            var owner=await f.EnterOwner();await Ready(f,owner);
            Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(owner,token:f.Token)).Result);
            await owner.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(owner.Id,f.Token);
            var socket=await f.Open();await f.EnterTcp(socket);
            var create=Convert.FromHexString("08000300000041424301000000000500000006020007");create[19]=(byte)mode;
            await LocalEntryTests.Send(socket,12,create,10);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
            await LocalEntryTests.ReadExpected(socket,0,9,10);
            await LocalEntryTests.Send(socket,36,Convert.FromHexString("5100000002BC020401055100000001000000000000"),11);
            await LocalEntryTests.ReadExpected(socket,0,23,11);await LocalEntryTests.ReadExpected(socket,0,24,11);
            var before=await Capture(f,f.Owner);
            foreach(ushort sequence in new ushort[]{12,13})
            {
                await LocalEntryTests.Send(socket,1736,[],sequence);
                Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,sequence)).Body);
                var notice=await LocalEntryTests.ReadExpected(socket,0,488,sequence);
                Check.Equal((byte)0,notice.Body[0]);
                Check.Equal(checked((uint)(notice.Body.Length-5)),System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(1,4)));
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                Check.Equal("洞察之眼的每日或每周入场次数已用尽。",System.Text.Encoding.GetEncoding(936).GetString(notice.Body,5,notice.Body.Length-5));
                // After the reason notice the next packet must be the barrier ACK, never N1771 start
                // or failure (whose subtype2 falsely announces a refund).
                ushort barrier=checked((ushort)(sequence+10));
                await LocalEntryTests.Send(socket,63,[],barrier);
                await LocalEntryTests.ReadExpected(socket,1,63,barrier);
                await LocalEntryTests.ReadExpected(socket,0,53,barrier);
                await Unchanged(f,f.Owner,before);
            }
            clock.Timestamp=12000;
            Check.Equal(LocalOculusStatus.ClockIgnored,((LocalOculusOutcome)(await f.Owner.SubmitAsync(
                new LocalOculusClockCommand(f.Party.PartyId),f.Token)).Outcome!).Result);
            await Unchanged(f,f.Owner,before);
            Check.Equal(LocalOculusPhase.Recruiting,f.Party.Phase);Check.Equal(0L,f.Party.ArmedAtTimestamp);
            Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
    }
}
