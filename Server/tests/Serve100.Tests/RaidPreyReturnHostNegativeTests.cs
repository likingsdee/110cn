using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic resource/memory fixture, actual Host registry/handlers and original
// GameSession commands. The diagnostic callback deliberately rebinds the same
// session channel to exercise stale projection; this is not a natural race,
// native-client observation or SQL proof.
internal static class RaidPreyReturnHostNegativeTests
{
 public static IEnumerable<(string,Func<Task>)> Cases()
 {
  yield return("Prey clear empty-plan C42 rejects Town rebound before ordinary teardown",async()=>
  {
   await using var f=await RaidPreyReturnOwnerFixture.Ready(LocalDungeonPhase.Ready);f.Store.CommitFailure=null;f.Store.OnPrepared=null;await CompleteProjectionStats(f);
   f.Time.Tick=1002;var death=await f.Session.SubmitAsync(f.Death());Check.True(death.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,Run.DungeonCleared:true});
   var before=f.Session.Snapshot.Get<LocalRaidExecutionState>()!;int prepares=f.Store.Prepares;bool rebound=false;var sent=new List<WirePacket>();
   var context=new RouteContext(f.Session,(raw,t)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},async(tag,detail)=>
   {
    if(tag!="LocalRevivalReturned")return;
    Check.True(!rebound);rebound=true;Check.Equal(0,sent.Count);
    // Successful qualified-clear release has no new VM source fact/plan and
    // has already committed its actual empty run/private recovery.
    Check.True(ReferenceEquals(before.Stage,f.Session.Snapshot.Get<LocalRaidExecutionState>()!.Stage));
    Check.True(ReferenceEquals(LocalDungeonState.Empty,f.Session.Snapshot.Get<LocalDungeonState>()));
    Check.True(LocalRaidPreyReturnRecovery.TryReturnedPoint(f.Session.Id,f.Session.Snapshot,out _));
    await RebindTown(f);
   });
   var registry=new RouteRegistry(LocalRevivalModule.Routes([]));var packet=Packet(42,77,[]);Check.True(registry.TryGet(packet.Key,out var handler));
   ProtocolException? rejected=null;try{await handler.HandleAsync(packet,context,default);}catch(ProtocolException error){rejected=error;}
   Console.WriteLine("C42 rebound: "+Describe(sent)+"; rejection="+rejected?.Message);
   Check.True(rebound);Check.Equal(prepares+1,f.Store.Prepares);
   Check.True(rejected is not null&&rejected.Message.Contains("Prey",StringComparison.Ordinal),"Typed Prey C42 must reject a lost private point before ordinary N23/N24");
   Check.Equal(0,sent.Count);
  });
  yield return("Prey C35 RaidMovementObserved retains qualification after Town rebound",async()=>
  {
   await using var f=await RaidPreyReturnOwnerFixture.Ready(LocalDungeonPhase.Ready);f.Store.CommitFailure=null;f.Store.OnPrepared=null;await CompleteProjectionStats(f);
   var result=await f.Session.SubmitAsync(new LocalDungeonReturnCommand());Check.True(result.Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
   int prepares=f.Store.Prepares;bool rebound=false;var sent=new List<WirePacket>();
   var context=new RouteContext(f.Session,(raw,t)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},async(tag,detail)=>
   {
    if(tag!="LocalEntryRaidMovementObserved")return;
    Check.True(!rebound);rebound=true;Check.Equal(0,sent.Count);
    Check.True(f.Session.Snapshot.Get<LocalRaidPreyReturnRecovery>() is {PositionObserved:true});await RebindTown(f);
   });
   // Use the actual C35 parser/Entry handler and actual outer RecoveryHandler.
   // No lifecycle Opened or extra account/provider is invoked here.
   using var entry=new LocalEntryModule(f.Store,[],()=>1);
   var registry=new RouteRegistry(LocalRevivalModule.Routes(entry.Routes()));
   var packet=Packet(35,78,new PacketWriter(7).U16(901).U16(261).U8(1).U16(100).Bytes());Check.True(registry.TryGet(packet.Key,out var handler));
   ProtocolException? rejected=null;try{await handler.HandleAsync(packet,context,default);}catch(ProtocolException error){rejected=error;}
   Console.WriteLine("C35 rebound: "+Describe(sent)+"; rejection="+rejected?.Message);
   Check.True(rebound);Check.Equal(prepares,f.Store.Prepares);
   Check.True(rejected is not null&&rejected.Message.Contains("Prey",StringComparison.Ordinal),"Original RaidMovementObserved must retain private recovery qualification after channel rebound");
   Check.Equal(0,sent.Count);
  });
 }
 private static WirePacket Packet(ushort opcode,ushort sequence,byte[] body)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,sequence,false,body,[]);
 private static Task<SessionResult> RebindTown(RaidPreyReturnOwnerFixture f)=>f.Session.SubmitAsync(new RaidPreyReturnOwnerFixture.Edit(s=>[s.Get<LocalChannelState>()! with {Kind=LocalChannelKind.Town,Position=new(98,2,900,260,5)}]));
 // The original Game-only fixture deliberately has just hp/mp. Add explicit
 // synthetic stat values needed by the real Host view, preserving its hp/mp,
 // owner, revision and assets. This is fixture setup, not a production write.
 private static Task<SessionResult> CompleteProjectionStats(RaidPreyReturnOwnerFixture f)=>f.Session.SubmitAsync(new RaidPreyReturnOwnerFixture.Edit(s=>
 {
  var account=s.Get<LocalAccountSnapshot>()!;var actor=account.Selected!;var values=actor.Stats.Values;
  foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})values=values.SetItem(key,key=="inventory_limit"?100000:0);
  actor=actor with {Stats=new(values)};account=account with {Selected=actor,Characters=[actor]};f.Store.Account=account;return[account];
 }));
 private static string Describe(List<WirePacket> sent)=>string.Join(",",sent.Select(p=>p.Opcode switch
 {23=>$"N23(town={BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(2))})",24=>$"N24(town={p.Body[0]})",_=>$"N{p.Opcode}"}));
}
