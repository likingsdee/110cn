using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Actual frame registry, C42/C35 parsers and handlers over the real queued
// memory owner. Synthetic stats/layout do not claim a native client observation.
internal static class RaidStageReturnHostTests
{
    private static WirePacket Packet(ushort opcode,ushort sequence,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task Dispatch(RouteRegistry registry,WirePacket packet,RouteContext context)
    {Check.True(registry.TryGet(packet.Key,out var handler));await handler.HandleAsync(packet,context,default);}
    private static Task<SessionResult> Stats(RaidStageBattleClearFixture f)=>f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>
    {
        var account=s.Get<LocalAccountSnapshot>()!;var actor=account.Selected!;var values=actor.Stats.Values;
        foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})values=values.SetItem(key,key=="inventory_limit"?100000:0);
        actor=actor with {Stats=new(values)};account=account with {Selected=actor,Characters=[actor]};f.Store.Account=account;return[account];
    }));
    private static Task<SessionResult> Rebind(RaidStageBattleClearFixture f)=>f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>
        [s.Get<LocalChannelState>()! with {Kind=LocalChannelKind.Town,Position=new(8,2,345,456,3)}]));
    private static async Task Normal(byte type,bool cleared)
    {
        await using var f=await RaidStageBattleClearFixture.Ready(type);await Stats(f);
        if(cleared)Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
        var sent=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,t)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
            {NativeTownProfile140=true,NativePartyNotices=true,NativeChannelInformation=true};
        using var entry=new LocalEntryModule(f.Store,[],()=>1);
        var registry=new RouteRegistry(LocalRevivalModule.Routes(entry.Routes()));int writes=f.Store.Prepares;
        await Dispatch(registry,Packet(42,77,[]),context);Check.Equal(writes+1,f.Store.Prepares);
        Check.True(sent.Count>=2);Check.Equal((ushort)23,sent[^2].Opcode);Check.Equal((ushort)24,sent[^1].Opcode);
        ushort town=f.Catalog.Lobby.WaitingPoint.Town;
        Check.Equal((uint)town,BinaryPrimitives.ReadUInt32LittleEndian(sent[^2].Body.AsSpan(2)));Check.Equal((byte)town,sent[^1].Body[0]);
        Check.True(sent.All(p=>p.Opcode is 570 or 573 or 23 or 24),"Actor/assets restoration must await the real C35");
        sent.Clear();writes=f.Store.Prepares;
        await Dispatch(registry,Packet(35,78,new PacketWriter(7).U16(901).U16(261).U8(1).U16(100).Bytes()),context);
        Check.True(sent.Count>2);Check.Equal((ushort)2,sent[0].Opcode);Check.Equal((ushort)120,sent[^1].Opcode);Check.Equal(writes,f.Store.Prepares);
        Check.True(f.Session.Snapshot.Get<LocalRaidPreyReturnRecovery>() is {PositionObserved:true});
        Check.True(!f.Session.Snapshot.Get<LocalTownRecovery>()!.Current(f.Store.Account));
        Check.Equal(town,f.Session.Snapshot.Get<LocalChannelState>()!.Position!.Town);
        Check.Equal((ushort)901,f.Session.Snapshot.Get<LocalChannelState>()!.Position!.X);
    }
    private static async Task Rebound(byte type,bool recovery)
    {
        await using var f=await RaidStageBattleClearFixture.Ready(type);await Stats(f);
        Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
        if(recovery)Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
        var sent=new List<WirePacket>();bool rebound=false;
        var context=new RouteContext(f.Session,(raw,t)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},async(tag,_)=>
        {
            if(tag!=(recovery?"LocalEntryRaidMovementObserved":"LocalRevivalReturned"))return;
            Check.True(!rebound);rebound=true;Check.Equal(0,sent.Count);await Rebind(f);
        });
        using var entry=new LocalEntryModule(f.Store,[],()=>1);
        var registry=new RouteRegistry(LocalRevivalModule.Routes(entry.Routes()));
        var packet=recovery?Packet(35,79,new PacketWriter(7).U16(901).U16(261).U8(1).U16(100).Bytes()):Packet(42,80,[]);
        await Check.ThrowsAsync<ProtocolException>(async()=>{await Dispatch(registry,packet,context);});
        Check.True(rebound);Check.Equal(0,sent.Count);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(byte type in new byte[]{6,7})
        {
            yield return($"raid {type} actual C42 giveup emits own town and only real C35 restores actor assets",()=>Normal(type,false));
            yield return($"raid {type} actual C42 clear empty plan emits own town and C35 restores actor assets",()=>Normal(type,true));
            yield return($"raid {type} typed clear C42 cannot fall back after town channel rebound",()=>Rebound(type,false));
            yield return($"raid {type} typed C35 cannot restore ordinary town after raid channel rebound",()=>Rebound(type,true));
        }
    }
}
