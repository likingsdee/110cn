using System.Net.Sockets;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task DuelChannelsRoundTrip()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),storeFactory:s=>observed=new(s));ushort id;
        using(var seed=await Open(f))
        {
            await List(seed);id=await Create(seed,"DUELCHANNEL",2);
            await Send(seed,3,[1],3);Check.Bytes([1,0,0,0,0],(await ReadExpected(seed,1,3,3)).Body);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Test-owned MySQL only: reproduce the level100 character that was
        // blocked by the source ranked channel's obsolete level90 ceiling.
        Sql(f.Database,"UPDATE local_entry_characters SET level=100 WHERE id="+id);
        string characters=DatabaseRows(f.Database,charactersOnly:true);
        foreach(var (channel,type,area,kind) in new[]{(251,(byte)13,(byte)0,LocalChannelKind.FreeDuel),(252,(byte)8,(byte)0,LocalChannelKind.RankedDuel)})
        {
            using var client=await Client(f.Server.GameChannelPort(channel));
            var login=await ReadExpected(client,1,1,0);
            Check.Equal(type,login.Body[3]);Check.Bytes(LocalEntryPackets.Login((uint)f.Server.GameChannelPort(channel),type),login.Body);
            // Native ACK1 resume path sends C4 directly, without a roster request.
            await Send(client,4,[0,0],2);var selected=await ReadExpected(client,1,4,2);
            // This field is the first of four saved quest reminders, not town.
            Check.Bytes(new byte[16],selected.Body[206..222]);
            Check.Bytes([100,0,0,0],(await ReadExpected(client,0,1378,2)).Body);
            var owner=f.GameSessions.Last();Check.Equal(kind,owner.Snapshot.Get<LocalChannelState>()!.Kind);
            var premature=await owner.SubmitAsync(new LocalPositionCommand(450,234,5),default);
            Check.Equal(LocalEntryStatus.InvalidPhase,((LocalEntryOutcome)premature.Outcome!).Status);
            await Send(client,120,[],3);await ReadDuelInitialization(client,3,id,area);
            Check.Equal(LocalEntryPhase.Selected,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
            Check.True(owner.Snapshot.Get<LocalChannelState>()!.Ready);
            string initialized=DatabaseRows(f.Database);
            int writes=observed!.PreparedWrites;
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            // Independent seven-byte failure body from the reported position;
            // 623 uses the same axes but its complete thirteen-byte grammar.
            await Send(client,35,[0xC2,1,0xEA,0,5,0x68,0],20);
            await Send(client,623,[0xCC,1,0xEB,0,9,0x68,0,0,0,0,0,0,0],21);
            await Send(client,35,[0xC2,1,0xEA,0,5,0x68,0],20);
            foreach(ushort sequence in new ushort[]{4,4})
            {
                await Send(client,120,[],sequence);Check.Bytes([0,0],(await ReadExpected(client,1,120,sequence)).Body);
                var update=WalkActor((await ReadExpected(client,0,2,sequence)).Body,1);
                Check.Equal(id,update.Id);Check.Equal((ushort)0,update.BuffSkill);
            }
            // Sync is a dispatch/send barrier: movement must not invent ACKs.
            Check.Equal(new LocalTownPoint(10,area,450,234,5),owner.Snapshot.Get<LocalChannelState>()!.Position!);
            Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal(writes,observed.PreparedWrites);
            await Send(client,195,[],5);Check.Bytes([1,0,0,0,0,0],(await ReadExpected(client,1,195,5)).Body);
            foreach(var invalid in new SessionCommand[]{new LocalPositionCommand(999,999,5),new LocalPositionCommand(450,234,0),
                new LocalMotionCommand(450,234,5,100,0,1)})
            {
                var move=await owner.SubmitAsync(invalid,default);
                Check.Equal(LocalEntryStatus.Invalid,((LocalEntryOutcome)move.Outcome!).Status);
            }
            var transfer=await owner.SubmitAsync(new LocalTownChangeCommand(38,1,450,234,5,10,area),default);
            Check.Equal(kind==LocalChannelKind.RankedDuel?LocalEntryStatus.Invalid:LocalEntryStatus.InvalidPhase,((LocalEntryOutcome)transfer.Outcome!).Status);
            Check.Equal(new LocalTownPoint(10,area,450,234,5),owner.Snapshot.Get<LocalChannelState>()!.Position!);
            Check.Equal(initialized,DatabaseRows(f.Database));Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
            await Send(client,3,[1],6);Check.Bytes([1,0,0,0,0],(await ReadExpected(client,1,3,6)).Body);
        }
        using var town=await Open(f);
        await Send(town,4,[0,0],2);var townSelected=await ReadExpected(town,1,4,2);
        Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(townSelected.Body.AsSpan(206)));
        await ReadExpected(town,0,1378,2);await Send(town,120,[],3);await ReadInitialization(town,3,id);
        await Send(town,120,[],4);await ReadConfirmation(town,4);
        Check.Equal(LocalChannelKind.Town,f.GameSessions.Last().Snapshot.Get<LocalChannelState>()!.Kind);
        Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
    }

    private sealed class SyntheticDuelRoutes:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>
            town==10 && area is 0 or 4 && level>=50 && x<=1000 && y is >=200 and <=300;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }

    private static async Task DuelChannelLevelGate()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(storeFactory:s=>observed=new(s),duelChannels:true);
        using(var seed=await Open(f)){await List(seed);await Create(seed,"DUELTOOLOW",2);}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        string characters=DatabaseRows(f.Database,charactersOnly:true);
        foreach(int channel in new[]{251,252})
        {
            using var client=await Client(f.Server.GameChannelPort(channel));await ReadExpected(client,1,1,0);
            int writes=observed!.PreparedWrites;var owner=f.GameSessions.Last();
            // Native UI normally refuses this before connecting. A bypassed
            // under-level C4 is closed; no unproven error code is fabricated.
            await Send(client,4,[0,0],1);await Eof(client);
            Check.Equal(LocalEntryPhase.Authenticated,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
            Check.Equal(writes,observed.PreparedWrites);Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
        }
    }

    private static async Task ReadDuelInitialization(Socket client,ushort sequence,ushort id,byte area)
    {
        Check.Bytes([0,0],(await ReadExpected(client,1,120,sequence)).Body);
        await ReadExpected(client,0,376,sequence);await ReadExpected(client,0,2,sequence);await ReadExpected(client,0,2,sequence);
        Check.Bytes([0,0,0,0],(await ReadExpected(client,0,124,sequence)).Body);
        await ReadExpected(client,0,9,sequence);await ReadExpected(client,0,22,sequence);await ReadExpected(client,0,23,sequence);
        await ReadExpected(client,0,53,sequence);
        var town=await ReadExpected(client,0,24,sequence);
        Check.Equal((byte)10,town.Body[0]);Check.Equal(area,town.Body[1]);Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(4)));
        Check.Equal((ushort)474,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6)));
        Check.Equal((ushort)234,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8)));
        Check.Bytes([0,0],(await ReadExpected(client,0,41,sequence)).Body);
    }

    private static async Task DuelChannelInfo()
    {
        // Independent native-layout vectors: result + I32 + U8 count, or result + U16 error.
        Check.Bytes([1,0,0,0,0,0],LocalDuelEntryPackets.ChannelInfo());
        Check.Bytes([0,21,0],LocalDuelEntryPackets.Unavailable());
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));
        using var client=await Open(f);
        await Send(client,195,[],10);Check.Bytes([0,21,0],(await ReadExpected(client,1,195,10)).Body);
        await List(client);ushort id=await Create(client,"DUELENTRY",2);
        await Send(client,4,[0,0],3);await ReadExpected(client,1,4,3);await ReadExpected(client,0,1378,3);
        await Send(client,195,[],11);Check.Bytes([0,21,0],(await ReadExpected(client,1,195,11)).Body);
        await Send(client,120,[],4);await ReadInitialization(client,4,id);
        await Send(client,195,[],12);Check.Bytes([0,21,0],(await ReadExpected(client,1,195,12)).Body);
        await Send(client,120,[],5);await ReadConfirmation(client,5);
        var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(f.Database);string characters=DatabaseRows(f.Database,charactersOnly:true);
        int writes=observed!.PreparedWrites;
        // Repeated clicks, including the same sequence, must always release the native wait.
        foreach(ushort sequence in new ushort[]{13,13,14})
        {
            await Send(client,195,[],sequence);
            var reply=await ReadExpected(client,1,195,sequence);
            Check.Bytes([1,0,0,0,0,0],reply.Body);Check.Equal(22,reply.Raw.Length);
            Check.Bytes(reply.Body,LauncherCompatibility.ReceiveView(reply).Body);
        }
        Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
        await Send(client,195,[0],15);await Eof(client);
        Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));Check.Equal(writes,observed.PreparedWrites);
        Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==195 && t.Payload?.Sequence==15 && t.Outcome=="Sent"));
    }

    private static async Task DuelChannelInfoStale()
    {
        LeaseReadGateStore? gate=null;await using var f=await Fixture.Create(storeFactory:s=>gate=new(s));
        using var old=await Open(f);await List(old);ushort id=await Create(old,"DUELSTALE",2);await EnterTown(old,3,id);
        var retired=f.GameSessions.Last();var before=retired.Snapshot.Get<LocalAccountSnapshot>()!;
        string characters=DatabaseRows(f.Database,charactersOnly:true);int writes=gate!.PreparedWrites;
        gate.Arm();Socket? replacement=null;
        try
        {
            await Send(old,195,[],77);await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            replacement=await Client(f.Server.GamePort);
            await Check.Eventually(()=>!retired.Snapshot.Active);
            Check.Equal(writes,gate.PreparedWrites);
        }
        finally{gate.Release.TrySetResult();}
        using var next=replacement ?? throw new InvalidOperationException("Missing replacement connection");
        await retired.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Eof(old);
        await ReadLogin(next,f.Server.GamePort);
        Check.True(ReferenceEquals(before,retired.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
        Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==195 && t.Outcome=="Sent"));
        await List(next);await EnterTown(next,2,id);
        await Send(next,195,[],78);Check.Bytes([1,0,0,0,0,0],(await ReadExpected(next,1,195,78)).Body);
    }
}
