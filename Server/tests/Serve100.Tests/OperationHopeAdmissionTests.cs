using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using System.Collections.Immutable;

namespace Serve100.Tests;

internal static class OperationHopeAdmissionTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Operation Hope daily and weekly entry limits, replay and Thursday reset",Limits);
        yield return ("Operation Hope reads its exclusive PVF count group and reset day",Resources);
        yield return ("Operation Hope TCP selector rejects the wrong gate and resumes C15 without charging a visit",GranForestTests.OperationHopeSelectorTcp);
    }

    private static Task Limits()
    {
        var quota=new LocalOperationHopeQuota(6,30,DayOfWeek.Thursday);
        var thursday=new DateTimeOffset(2026,11,5,6,0,0,TimeSpan.FromHours(8));
        var profile=LocalGameplayProfile.Empty;
        var run=Guid.NewGuid();
        profile=LocalOperationHopeAdmission.Enter(profile,quota,run,thursday);
        Check.Throws<InvalidDataException>(()=>LocalOperationHopeAdmission.Enter(profile,quota,run,thursday));
        for(int day=0;day<5;day++)
        {
            var at=thursday.AddDays(day);
            for(int played=day==0?1:0;played<6;played++)
                profile=LocalOperationHopeAdmission.Enter(profile,quota,Guid.NewGuid(),at);
            Check.Throws<InvalidDataException>(()=>LocalOperationHopeAdmission.Enter(profile,quota,Guid.NewGuid(),at));
            Check.Equal((byte)0,LocalOperationHopeAdmission.Remaining(profile,quota,at).Daily);
        }
        profile=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(profile))!;
        var nextWeek=thursday.AddDays(7);
        Check.Equal(new LocalOperationHopeRemaining(6,0),LocalOperationHopeAdmission.Remaining(profile,quota,nextWeek.AddSeconds(-1)));
        Check.Throws<InvalidDataException>(()=>LocalOperationHopeAdmission.Enter(profile,quota,Guid.NewGuid(),nextWeek.AddSeconds(-1)));
        Check.Equal(new LocalOperationHopeRemaining(6,30),LocalOperationHopeAdmission.Remaining(profile,quota,nextWeek));
        profile=LocalOperationHopeAdmission.Enter(profile,quota,Guid.NewGuid(),nextWeek);
        Check.Equal(new LocalOperationHopeRemaining(5,29),LocalOperationHopeAdmission.Remaining(profile,quota,thursday));
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        const string input="[special weekly reset day]\n8523 4\n[/special weekly reset day]\n[dungeon incount info]\n0 2 32 33 2 0 4 0 1 8523 6 0 30\n[/dungeon incount info]";
        Check.Equal(new LocalOperationHopeQuota(6,30,DayOfWeek.Thursday),LocalOperationHopeQuotaReader.Parse(input));
        Check.Throws<InvalidDataException>(()=>LocalOperationHopeQuotaReader.Parse(input.Replace("1 8523","2 777 8523")));
        Check.Throws<InvalidDataException>(()=>LocalOperationHopeQuotaReader.Parse(input.Replace("8523 4","8523 8")));
        Check.Throws<InvalidDataException>(()=>LocalOperationHopeQuotaReader.Parse(input.Replace("0 30","0")));
        return Task.CompletedTask;
    }
}

internal static partial class GranForestTests
{
    internal static async Task OperationHopeSelectorTcp()
    {
        await using var f=await Fixture.Create(new HopeSelectorTowns(Routes()),new HopeSelectorCatalog());
        using var socket=await f.Open();
        await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"HOPEGATE",2);
        await Ready(socket,3);
        await LocalEntryTests.Send(socket,1590,[],9);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1590,9)).Body);
        await EntranceReady(socket,id);
        await LocalEntryTests.Send(socket,15,new byte[4],20);
        Check.Bytes([0x4b,0x21,0,0,6,30],(await LocalEntryTests.ReadExpected(socket,0,537,20)).Body);
        await Until(socket,0,27);
        var state=f.Owner.Snapshot.Get<LocalDungeonState>();long revision=f.Account.Selected!.Revision;
        foreach(ushort seq in new ushort[]{21,22})
        {
            await LocalEntryTests.Send(socket,1590,[],seq);
            Check.Bytes([1,255,255,255,255],(await LocalEntryTests.ReadExpected(socket,1,1590,seq)).Body);
        }
        await LocalEntryTests.Send(socket,15,[0x4b,0x21,0,0],23);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,23)).Body);
        Check.Equal(revision,f.Account.Selected!.Revision);
        Check.True(f.Account.Selected.Gameplay.OperationHopeEntries is null&&ReferenceEquals(state,f.Owner.Snapshot.Get<LocalDungeonState>()));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadEmptyRequest([1]));
    }

    private sealed class HopeSelectorCatalog : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==77?[8523]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==77&&id==8523
            ?new(8523,1,0,0,0,new(0,0,1,[])){OperationHopeQuota=new(6,30,DayOfWeek.Thursday)}:null;
    }

    private sealed class HopeSelectorTowns(ILocalTownRoutes town) : ILocalTownRoutes
    {
        public bool IsRoom(ushort id,ushort area)=>town.IsRoom(id,area);
        public bool AllowsPosition(ushort id,ushort area,byte level,ushort x,ushort y)=>town.AllowsPosition(id,area,level,x,y);
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>town.AllowsTransition(from,to,level);
        public LocalTownPoint? RoomExit(ushort id,ushort area,byte level)=>town.RoomExit(id,area,level);
        public LocalTownPoint? RoomEntry(ushort id,byte level)=>town.RoomEntry(id,level);
        public int? DungeonGate(ushort id,ushort area)=>town.DungeonGate(id,area)==2?77:null;
    }
}
