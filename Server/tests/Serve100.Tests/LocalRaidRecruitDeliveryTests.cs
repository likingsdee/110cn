using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
namespace Serve100.Tests;
// Real GameSession, LocalRaidExecutor, LocalPlayerConnections and shared owner.
// Sender is controlled complete-write simulation; these cases do not claim actual TCP or SQL.
internal static partial class LocalRaidRecruitDeliveryTests
{
 public static IEnumerable<(string,Func<Task>)> Cases()
 {
  foreach(var item in RosterChannelCases())yield return item;
  yield return("delivery scene changes require fresh Info/List successful baseline",SceneBaseline);
  yield return("raid waiting room refresh keeps the current raid registered",WaitingKeepsRaid);
  yield return("delivery selection changes require fresh Info/List successful baseline",SelectionBaseline);
  yield return("delivery same leader display change sends complete metadata and roster",MetadataRefresh);
  yield return("delivery observer publish refreshes stale display through leased player command",HiddenDisplay);
  yield return("delivery required request guards recipient scene before first byte",RecipientSceneGuard);
  yield return("delivery required request guards subject scene before first byte",SubjectSceneGuard);
  yield return("delivery queued request cancellation sends nothing and failed request does not dedupe",QueuedCancellation);
  yield return("delivery applicant cancel before first byte drops request without closing leader",ActiveCancellation);
  yield return("delivery slow recipient does not block shared owner or healthy recipient",SlowIsolation);
  yield return("delivery required queue overflow reports failure and keeps healthy leader usable",QueueBound);
  yield return("delivery scene change resends required Info and N7 despite old successful RequestId",RequestedSceneBaseline);
  yield return("delivery stale first-byte request guard does not advance successful Info receipt",FailedInfoBaseline);
  yield return("delivery request waits for completed N7 and only then suppresses replay",CompleteReceipt);
  yield return("delivery pending retirement before first N7 byte rejects obsolete notification",PendingGuard);
  yield return("delivery public roster guard rejects subject scene change after Info",PublicSubjectSceneGuard);
  yield return("delivery concurrent Close and Dispose retain and join active recipient cleanup",JoinedLifecycle);
  yield return("delivery send timeout closes connection and joins delivery",SendTimeout);
  yield return("raid admission holding the projection gate does not time out a queued roster refresh",AdmissionProjectionWait);
  yield return("delivery observer display refresh fails closed on rejected durable lease",DisplayLeaseFailure);
  yield return("delivery applicant cancellation after first byte allows leader frame to finish",StartedApplicantCancellation);
  yield return("delivery scene roundtrip still invalidates the original first-byte guard",SceneRoundtripGuard);
  yield return("delivery coalesced scene roundtrip resets old successful request baseline",CoalescedSceneBaseline);
  yield return("delivery ordinary XY updates preserve the actual scene stamp",WithinSceneMovement);
  yield return("delivery dissolved waiting member returns with complete N23 N24 and old raid removal",WaitingReturn);
  yield return("delivery guarded waiting return keeps its finite intent until complete write",WaitingReturnRetry);
  yield return("delivery deadline closes a started sender which ignores the frame token and joins it",DeadlineClosesStartedTransport);
  yield return("delivery canceled request after selection change still joins old binding retirement",CanceledSelectionRetirement);
  yield return("delivery canceled request after leaving ready still joins old binding retirement",CanceledReadyRetirement);
  yield return("delivery Prey deck area transition and bounded history catchup preserve active shared receipt",SharedDeckTransitionAndHistoryCatchup);
  yield return("delivery shared dungeon entry and boss room transition append NativeSymbols and target debuff notices",SharedRoomNativeSymbolsAndDebuffDelivery);
  yield return("delivery Ozma normal entry projects event-time hardmode symbol 201 to N28 difficulty across concurrent parties",OzmaNormalDifficultyDeliveryTracksHardmodeSymbol);
  yield return("delivery C662 broadcasts action 2 MetadataChanged and C657 kick returns waiting party member",ModifyMetadataAndKickWaitingMember);
  yield return("delivery Prey start emits N581 without fake N583(1,150) and C1634 broadcasts N1583 subtype 4",PreyCountdownAndTargetProtocol);
  yield return("delivery C883 target query leader invite N7 and cross-room teammate Mode0/Mode1 stay consistent",InviteTargetQueryAndCrossRoomDetails);
 }
 static void True(bool x,string message){if(!x)throw new InvalidOperationException(message);}
 static async Task Until(Func<bool> predicate,string message,int ms=600){var end=Environment.TickCount64+ms;while(!predicate()){if(Environment.TickCount64>end)throw new InvalidOperationException(message);await Task.Delay(5);}}
 static LocalRaidCreateCommand Create()=>new(3,[82,65,73,68],0,0,0,7);
 static async Task SceneBaseline(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Raids.CreateAsync(a.Identity,Create());f.Delivery.Publish();await Until(()=>b.Sender.Has(577)&&b.Sender.Has(2),"initial listing absent");b.Sender.Clear();await f.Route(b,()=>f.Change(b,area:2));await Until(()=>b.Sender.Has(577)&&b.Sender.Has(2),"scene reused prior successful Info/List");}
 static async Task SelectionBaseline(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Raids.CreateAsync(a.Identity,Create());f.Delivery.Publish();await Until(()=>b.Sender.Has(577)&&b.Sender.Has(2),"initial listing absent");b.Sender.Clear();await f.Route(b,()=>f.Change(b,selection:2));await Until(()=>b.Sender.Has(577)&&b.Sender.Has(2),"selection reused prior successful Info/List");}
 static async Task MetadataRefresh(){await using var f=new Fixture();var a=await f.Add(1);await f.Create(a);await Until(()=>a.Sender.Has(578),"initial own raid absent");a.Sender.Clear();await f.Change(a,name:"RENAMED",revision:1);await a.Session.SubmitAsync(new LocalRaidRefreshCommand());f.Delivery.Publish();await Until(()=>a.Sender.Has(578),"updated own raid absent");var p=a.Sender.Last(578);var action=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4));True(action==0||action==2,"same leader changed metadata only sent action "+action);}
 static async Task HiddenDisplay(){await using var f=new Fixture();var a=await f.Add(1,false);var b=await f.Add(2);await f.Raids.CreateAsync(a.Identity,Create());f.Delivery.Publish();await Until(()=>b.Sender.Has(2),"initial peer absent");int reads=f.Store.ReadCount;await f.Change(a,name:"RENAMED",revision:1);True(f.Raids.Directory(b.Identity).Length==0,"stale display fixture did not hide raid");a.Sender.Clear();b.Sender.Clear();await f.Route(b);f.Delivery.Publish();await Until(()=>f.Raids.Directory(b.Identity).Length==1,"public observer refresh left stale raid permanently hidden");True(f.Store.ReadCount>reads,"display refresh bypassed durable lease reader");await Until(()=>b.Sender.Has(2),"refreshed peer info missing");}
 static async Task RecipientSceneGuard(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();var barrier=a.Sender.BlockNext();var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Change(a,area:2);barrier.Release.TrySetResult();True(!await send,"required request sent against obsolete recipient scene");True(!a.Sender.Has(7),"obsolete scene reached N7");}
 static async Task SubjectSceneGuard(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();var barrier=a.Sender.BlockNext();var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Change(b,area:2);barrier.Release.TrySetResult();True(!await send,"required request sent against obsolete subject scene");True(!a.Sender.Has(7),"obsolete subject scene reached N7");}
 static async Task QueuedCancellation(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);using var cancel=new CancellationTokenSource();cancel.Cancel();try{await f.Delivery.RequestedAsync(pending,11,cancel.Token);}catch(OperationCanceledException){}a.Sender.Clear();True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"valid request after queued cancel failed");True(a.Sender.Has(7),"canceled request incorrectly advanced successful receipt");}
 static async Task ActiveCancellation(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();using var cancel=new CancellationTokenSource();var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,cancel.Token).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));cancel.Cancel();try{await send;}catch(OperationCanceledException){}barrier.Release.TrySetResult();await Until(()=>a.Sender.Active==0,"canceled pre-byte request not drained");True(!a.Sender.Has(7)&&a.Closed==0,"applicant cancellation wrote N7 or closed healthy leader");True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"leader unusable after applicant cancellation");True(a.Sender.Has(7),"canceled N7 advanced receipt");}
 static async Task SlowIsolation(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var barrier=a.Sender.BlockNext();await f.Change(a,name:"RENAMED",revision:1);await a.Session.SubmitAsync(new LocalRaidRefreshCommand());f.Delivery.Publish();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));b.Sender.Clear();var owner=await f.Raids.CreateAsync(b.Identity,Create()).WaitAsync(TimeSpan.FromMilliseconds(300));True(owner.Status==LocalRaidRecruitStatus.Created,"slow projection blocked shared create");f.Delivery.Publish();await Until(()=>b.Sender.Has(578),"healthy recipient blocked by slow peer");barrier.Release.TrySetResult();}
 static async Task QueueBound(){await using var f=new Fixture(queue:1);var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);var barrier=a.Sender.BlockNext();var first=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));var second=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();True(!await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"queue exceeded one waiting request");True(a.Closed==0,"queue overflow closed healthy leader");barrier.Release.TrySetResult();True(await first&&await second,"accepted bounded requests did not drain");True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None)&&a.Closed==0,"leader unusable after overflow");}

 static async Task RequestedSceneBaseline(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"initial request failed");await f.Change(a,area:2);a.Sender.Clear();True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"new scene request failed");True(a.Sender.Has(2)&&a.Sender.Has(7),"scene reused successful request receipt");}
 static async Task FailedInfoBaseline(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();var barrier=a.Sender.BlockNext(2);var first=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Change(b,area:2);barrier.Release.TrySetResult();True(!await first,"stale info attempt succeeded");True(!a.Sender.Has(2),"failed guard counted as completed info");await f.Change(b,area:1);True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"fresh retry rejected");True(a.Sender.Has(2)&&a.Sender.Has(7),"failed info advanced receipt");}
 static async Task CompleteReceipt(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));True(await Task.WhenAny(send,Task.Delay(50))!=send,"request completed at enqueue boundary");True(a.Sender.Has(2)&&!a.Sender.Has(7),"N2 must complete before N7");barrier.Release.TrySetResult();True(await send,"complete N7 failed");a.Sender.Clear();True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"same request replay failed");True(!a.Sender.Has(7),"successful request replay duplicated N7");}
 static async Task PendingGuard(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Raids.RetireAsync(b.Identity);barrier.Release.TrySetResult();True(!await send&&!a.Sender.Has(7),"obsolete pending reached first N7 byte");True(a.Closed==0,"stale projection closed healthy recipient");}
 static async Task PublicSubjectSceneGuard(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);var barrier=b.Sender.BlockNext(577);await f.Raids.CreateAsync(a.Identity,Create());f.Delivery.Publish();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Change(a,area:2);barrier.Release.TrySetResult();await Until(()=>b.Sender.Active==0,"guarded public send did not finish");True(!b.Sender.Has(577),"public List accepted stale subject scene after Info");True(b.Closed==0,"public stale closed healthy recipient");f.Delivery.Publish();await Until(()=>b.Sender.Has(577),"failed public send advanced successful list receipt");}
 static async Task JoinedLifecycle(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Cleanup=new();var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));var close=f.Delivery.ClosedAsync(TransportKind.Game,a.Session).AsTask();await a.Sender.Cleanup.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));var stop=f.Delivery.DisposeAsync().AsTask();var early=await Task.WhenAny(close,stop,Task.Delay(50));bool joined=early!=close&&early!=stop;bool retained=f.Delivery.ActiveRecipients>0;a.Sender.Cleanup.Release.TrySetResult();await Task.WhenAll(close,stop);True(joined,"lifecycle did not join sender cleanup");True(retained,"retiring recipient released quota before join");True(!await send&&a.Sender.Active==0&&f.Delivery.ActiveRecipients==0,"joined lifecycle left active recipient/send");}
 static async Task SendTimeout(){await using var f=new Fixture(timeout:TimeSpan.FromMilliseconds(100));var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));True(!await send,"timed out N7 succeeded");await Until(()=>a.Closed>0,"timeout did not close connection");await f.Delivery.DisposeAsync();True(a.Sender.Active==0,"timeout did not join sender");}
 static async Task DisplayLeaseFailure(){await using var f=new Fixture();var a=await f.Add(1,false);var b=await f.Add(2);await f.Raids.CreateAsync(a.Identity,Create());f.Delivery.Publish();await Until(()=>b.Sender.Has(2),"initial peer missing");await f.Change(a,name:"RENAMED",revision:1);f.Store.Fail=true;f.Delivery.Publish();await Until(()=>b.Closed>0,"lease failure did not close stale projection");True(f.Raids.Directory(b.Identity).Length==0,"failed lease published refreshed raid");}
 static async Task StartedApplicantCancellation(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();using var cancel=new CancellationTokenSource();var started=a.Sender.BlockStarted(7);var send=f.Delivery.RequestedAsync(pending,11,cancel.Token).AsTask();await started.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));cancel.Cancel();try{await send;}catch(OperationCanceledException){}True(a.Sender.Active==1&&a.Closed==0,"applicant cancellation truncated started leader frame");started.Release.TrySetResult();await Until(()=>a.Sender.Has(7)&&a.Sender.Active==0,"started leader frame failed to complete");True(a.Closed==0,"applicant cancellation closed leader");a.Sender.Clear();True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"completed replay failed");True(!a.Sender.Has(7),"completely sent N7 did not advance successful receipt");}
 static async Task SceneRoundtripGuard(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Clear();var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Change(a,area:2);await f.Change(a,area:1);barrier.Release.TrySetResult();True(!await send&&!a.Sender.Has(7),"A-to-B-to-A scene roundtrip accepted old send plan");}
 static async Task CoalescedSceneBaseline(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);var c=await f.Add(3);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"initial request failed");var another=await f.Raids.ApplyAsync(c.Identity,a.Identity.Uid,3,4);var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(another,12,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Route(a,()=>f.Change(a,area:2));await f.Route(a,()=>f.Change(a,area:1));barrier.Release.TrySetResult();await send;a.Sender.Clear();True(await f.Delivery.RequestedAsync(pending,11,CancellationToken.None),"request after scene roundtrip failed");True(a.Sender.Has(2)&&a.Sender.Has(7),"coalesced scene roundtrip reused old successful receipt");}
 static async Task WithinSceneMovement(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await f.Create(a);var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);var barrier=a.Sender.BlockNext(7);var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Change(a,x:821);await f.Change(b,x:822);barrier.Release.TrySetResult();True(await send&&a.Sender.Has(7)&&a.Closed==0,"XY update was mistaken for a new scene");}
 static async Task Waiting(Fixture f,Player a,Player b){await f.Create(a);await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);await f.Raids.ApproveAsync(a.Identity,b.Identity.Uid);await b.Session.SubmitAsync(new LocalRaidRefreshCommand());f.Delivery.Publish();await Until(()=>b.Sender.Has(578),"shared member own projection missing");b.Sender.Clear();await f.Route(b,()=>f.Change(b,area:2));await Until(()=>b.Sender.Has(578),"waiting scope own roster missing");b.Sender.Clear();}
 static async Task WaitingReturn(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);await Waiting(f,a,b);var actor=b.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected;await f.Raids.LeaveAsync(a.Identity);f.Delivery.Publish();await Until(()=>b.Sender.Has(23)&&b.Sender.Has(24)&&b.Sender.Has(578),"waiting member did not receive complete lobby return and raid removal");True(b.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area==1,"dissolved member stranded in waiting area");True(ReferenceEquals(actor,b.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected),"transient lobby return rewrote selected character");True(b.Sender.Last(23).Body[6]==1&&b.Sender.Last(24).Body[1]==1,"lobby return packets used an obsolete own scene");True(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.Sender.Last(578).Body.AsSpan(4))==1,"scope reset lost old successful raid deletion ID");}
 static async Task WaitingReturnRetry(){await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);var c=await f.Add(3);await Waiting(f,a,b);var barrier=b.Sender.BlockNext(23);await f.Raids.LeaveAsync(a.Identity);f.Delivery.Publish();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));await f.Raids.CreateAsync(c.Identity,Create());barrier.Release.TrySetResult();await Until(()=>b.Sender.Active==0,"stale return sender did not drain");True(!b.Sender.Has(23)&&b.Closed==0,"stale return wrote bytes or closed healthy member");f.Delivery.Publish();await Until(()=>b.Sender.Has(23)&&b.Sender.Has(24)&&b.Sender.Has(578),"stale guard discarded required lobby return intent");}
 static async Task WaitingKeepsRaid()
 {
  await using var fixture=new Fixture();
  var leader=await fixture.Add(1);
  await fixture.Create(leader);
  leader.Sender.Clear();
  await fixture.Route(leader,()=>fixture.Change(leader,area:2));
  await Until(()=>leader.Sender.HasRaidAction(0),"waiting room did not receive its full roster");
  True(!leader.Sender.HasRaidAction(1),"moving into the waiting room removed the raid the leader still belongs to");
 }
 static async Task InviteTargetQueryAndCrossRoomDetails()
 {
  await using var f=new Fixture();
  var leader=await f.Add(1);var invitee=await f.Add(2);
  await f.Create(leader);
  var raid=f.Raids.FindRaid(leader.Identity)!;

  // 1. C883 target query: unjoined player returns raidId=0, joined player returns wireRaidId/leader/count, missing returns rejected.
  var targetRoute=LocalRaidModule.Routes([],f.Delivery).Single(p=>p.Key.Opcode==LocalRaidRecruitPackets.TargetInfoOpcode).Value;
  async Task<WirePacket> Query(Player viewer,ushort targetUid,ushort seq)
  {
   WirePacket? reply=null;
   var ctx=new RouteContext(viewer.Session,(raw,_)=>{reply=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);return ValueTask.CompletedTask;},
    (_,_)=>ValueTask.CompletedTask){ChannelId=viewer.Context.ChannelId,Players=f.Players,NativeChannelInformation=true};
   var req=new PacketWriter(4).U8(0).U16(targetUid).U8((byte)viewer.Context.ChannelId).Bytes();
   var pkt=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,LocalRaidRecruitPackets.TargetInfoOpcode,seq,req),
    TransportKind.Game,PacketDirection.ClientToServer);
   await targetRoute.HandleAsync(pkt,ctx,default);
   True(reply is not null,"C883 omitted its ACK883");
   return reply!;
  }
  var unjoinedAck=await Query(leader,invitee.Identity.Uid,10);
  Check.Bytes(LocalRaidRecruitPackets.TargetInfoAccepted(0,0,0),unjoinedAck.Body);
  var joinedAck=await Query(invitee,leader.Identity.Uid,11);
  Check.Bytes(LocalRaidRecruitPackets.TargetInfoAccepted(LocalRaidSharedProjection.Id(raid),leader.Identity.Uid,1),joinedAck.Body);
  var missingAck=await Query(leader,9999,12);
  Check.Bytes(LocalRaidRecruitPackets.TargetInfoRejected(0),missingAck.Body);

  // 2. Leader invites invitee via C10 kind10 -> invitee receives leader Mode0 (already cached or fresh) + TownMode1 + N7 kind10(leaderUid).
  await Until(()=>invitee.Sender.Snapshot().Any(p=>p.Opcode==2&&p.Body.Length>0&&p.Body[0]==0),"invitee missing initial leader Mode0");
  leader.Sender.Clear();invitee.Sender.Clear();
  var invited=await f.Raids.ApplyAsync(leader.Identity,invitee.Identity.Uid,0x11223344,0x5566);
  True(invited.Status==LocalRaidRecruitStatus.Applied&&invited.Pending!.IsInvite,"leader invite pending missing");
  True(await f.Delivery.RequestedAsync(invited,20,CancellationToken.None),"leader invite delivery failed");
  True(!leader.Sender.Has(7),"leader must not receive their own outgoing invite N7");
  var n7=invitee.Sender.Last(7);
  Check.Equal(leader.Identity.Uid,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(n7.Body));
  Check.Equal((byte)10,n7.Body[2]);
  var inviteeN2=invitee.Sender.Snapshot().Where(p=>p.Opcode==2).ToArray();
  True(inviteeN2.Any(p=>p.Body.Length>0&&p.Body[0]==1),"invitee missing leader TownMode1 before N7");

  // 3. Invitee approves invitation -> joins raid, C883 now reports count 2, and moving leader to waiting room still sends teammate Mode0 + TownMode1 without N23.
  var approved=await f.Raids.ApproveAsync(invitee.Identity,leader.Identity.Uid);
  True(approved.Status==LocalRaidRecruitStatus.Approved,"invitee approval failed");
  f.Delivery.Publish();
  await Until(()=>invitee.Sender.Has(578),"invitee did not receive own raid after accepting invitation");
  var updatedAck=await Query(leader,invitee.Identity.Uid,13);
  Check.Bytes(LocalRaidRecruitPackets.TargetInfoAccepted(LocalRaidSharedProjection.Id(approved.Raid!),leader.Identity.Uid,2),updatedAck.Body);

  leader.Sender.Clear();
  await f.Route(leader,()=>f.Change(leader,area:2));
  await Until(()=>leader.Sender.HasRaidAction(0),"leader waiting room refresh missing");
  var crossRoomN2=leader.Sender.Snapshot().Where(p=>p.Opcode==2).ToArray();
  True(crossRoomN2.Any(p=>p.Body.Length>0&&p.Body[0]==0),"cross-room teammate Mode0 missing after area change");
  True(crossRoomN2.Any(p=>p.Body.Length>0&&p.Body[0]==1),"cross-room teammate TownMode1 missing after area change");
  True(!leader.Sender.Has(23),"cross-room teammate info must not spawn world actor N23");
 }
 static async Task AdmissionProjectionWait()
 {
  var timeout=TimeSpan.FromMilliseconds(150);
  await using var fixture=new Fixture(timeout:timeout);
  var leader=await fixture.Add(1);
  var gate=LocalRevivalModule.ProjectionGate(leader.Session);
  await gate.WaitAsync();
  try
  {
   var created=await fixture.Raids.CreateAsync(leader.Identity,Create());
   True(created.Status==LocalRaidRecruitStatus.Created,"the leader needs a newly created raid");
   fixture.Delivery.Publish();
   await Task.Delay(timeout*3);
   True(Volatile.Read(ref leader.Closed)==0,"queued refresh disconnected the leader before any send could start");
  }
  finally {gate.Release();}
  await Until(()=>leader.Sender.Has(578),"queued roster refresh was lost after admission released the gate");
 }
 static async Task DeadlineClosesStartedTransport()
 {
  await using var f=new Fixture(timeout:TimeSpan.FromMilliseconds(150));var a=await f.Add(1);var b=await f.Add(2);var c=await f.Add(3);await f.Create(a);
  var pending=await f.Raids.ApplyAsync(b.Identity,a.Identity.Uid,1,2);a.Sender.Cleanup=new();var started=a.Sender.BlockUntilClose(7);
  var send=f.Delivery.RequestedAsync(pending,11,CancellationToken.None).AsTask();
  try
  {
   await started.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));
   True((await f.Raids.CreateAsync(c.Identity,Create()).WaitAsync(TimeSpan.FromMilliseconds(300))).Status==LocalRaidRecruitStatus.Created,"stalled recipient blocked shared owner");
   f.Delivery.Publish();await Until(()=>c.Sender.Has(578),"stalled recipient blocked healthy delivery");
   await Until(()=>a.Closed>0,"deadline did not close a started sender that ignores frame cancellation",1000);
   await a.Sender.Cleanup.Entered.Task.WaitAsync(TimeSpan.FromSeconds(1));var stop=f.Delivery.DisposeAsync().AsTask();
   bool joined=await Task.WhenAny(stop,Task.Delay(50))!=stop;a.Sender.Cleanup.Release.TrySetResult();await stop;
   True(joined&&!await send&&a.Sender.Active==0&&f.Delivery.ActiveRecipients==0,"deadline closing did not fully join active transport");
  }
  finally {a.Sender.SignalClose();a.Sender.Cleanup.Release.TrySetResult();}
 }
 static Task CanceledSelectionRetirement()=>CanceledRetirement(false);
 static Task CanceledReadyRetirement()=>CanceledRetirement(true);
 static async Task CanceledRetirement(bool leaveReady)
 {
  await using var f=new Fixture();var a=await f.Add(1);await f.Create(a);var old=a.Identity;using var cancel=new CancellationTokenSource();
  try {await f.Route(a,async()=>{await f.Change(a,selection:leaveReady?null:2,ready:leaveReady?false:null);cancel.Cancel();},cancel.Token);}
  catch(OperationCanceledException){}
  True(!f.Raids.Snapshot.Memberships.ContainsKey(old.Account)&&f.Raids.Snapshot.Raids.Count==0,"canceled AfterAsync left old binding membership behind");
  if(leaveReady)await f.Route(a,()=>f.Change(a,selection:2,ready:true));
  var created=(LocalRaidOutcome)(await a.Session.SubmitAsync(Create())).Outcome!;
  True(created.Result==LocalRaidStatus.Created&&created.Recruiting!.Raid!.Leader==a.Identity,"new binding cannot create after canceled old binding retirement");
 }
 static async Task ModifyMetadataAndKickWaitingMember()
 {
  await using var f=new Fixture();
  var leader=await f.Add(1);var kicked=await f.Add(2);var survivor=await f.Add(3);
  await f.Create(leader);
  foreach(var peer in new[]{kicked,survivor})
  {
   await f.Raids.ApplyAsync(peer.Identity,leader.Identity.Uid,1,2);
   await f.Raids.ApproveAsync(leader.Identity,peer.Identity.Uid);
   await peer.Session.SubmitAsync(new LocalRaidRefreshCommand());
  }
  f.Delivery.Publish();
  foreach(var member in new[]{leader,kicked,survivor})
   await Until(()=>member.Sender.HasRaidAction(0),"initial raid baseline missing");
  leader.Sender.Clear();kicked.Sender.Clear();survivor.Sender.Clear();
  await f.Raids.ManageAsync(leader.Identity,new(2,kicked.Identity.Uid,11,true));
  await f.Raids.ManageAsync(leader.Identity,new(2,survivor.Identity.Uid,12,true));
  f.Delivery.Publish();
  await Until(()=>leader.Sender.HasRaidAction(3),"formation marks missing from raid roster");
  await Until(()=>survivor.Sender.HasRaidAction(3),"formation marks missing from survivor");
  await f.Route(kicked,()=>f.Change(kicked,area:2));
  await Until(()=>kicked.Sender.HasRaidAction(0),"waiting baseline missing");
  leader.Sender.Clear();kicked.Sender.Clear();survivor.Sender.Clear();

  var modOutcome=(LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidModifyCommand(3,[85,80,68],5))).Outcome!;
  True(modOutcome.Result==LocalRaidStatus.Modified,"leader modify failed");
  f.Delivery.Publish();
  foreach(var member in new[]{leader,kicked,survivor})
   await Until(()=>member.Sender.HasRaidAction(2),"recipient did not receive N578 action 2 MetadataChanged");
  leader.Sender.Clear();kicked.Sender.Clear();survivor.Sender.Clear();

  var kickReplies=new List<WirePacket>();
  var raidRoutes=LocalRaidModule.Routes([],f.Delivery).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
  var leaderRouteCtx=new RouteContext(leader.Session,(raw,_)=>{kickReplies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
   (_,_)=>ValueTask.CompletedTask){ChannelId=50,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
  byte[] leaveBody=new byte[2];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(leaveBody,kicked.Identity.Uid);
  var leavePacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,657,77,leaveBody),TransportKind.Game,PacketDirection.ClientToServer);
  await raidRoutes[657].HandleAsync(leavePacket,leaderRouteCtx,default);
  Check.Bytes(LocalRaidPackets.LeaveAccepted(0),kickReplies.Single(p=>p.Class==1&&p.Opcode==657).Body);

  await Until(()=>kicked.Sender.Has(23)&&kicked.Sender.Has(24)&&kicked.Sender.HasRaidAction(1),
   "kicked waiting member did not receive lobby return and N578 Removed");
  True(kicked.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area==1,"kicked member remained in waiting area");
  await Until(()=>leader.Sender.HasRaidAction(3)&&survivor.Sender.HasRaidAction(3),
   "surviving members did not receive N578 MembersChanged");
  True(!kicked.Sender.Has(9)&&!survivor.Sender.Has(9),"a formation-only change advertised a combat party");
 }
 static async Task PreyCountdownAndTargetProtocol()
 {
  Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadPreyTarget([1,2,3]));
  byte[] rawTarget=new PacketWriter(12).U32(1).U32(0).U32(305).Bytes();
  var decodedTarget=LocalRaidPackets.ReadPreyTarget(rawTarget);
  Check.Equal(1U,decodedTarget.ActionRaw);Check.Equal(0U,decodedTarget.PartySlotRaw);Check.Equal(305U,decodedTarget.AreaKeyRaw);
  byte[] notice=LocalRaidPackets.PreyTargetNotice(1,0,305);
  Check.Equal(16,notice.Length);
  Check.Equal(4U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice));
  Check.Equal(1U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(4)));
  Check.Equal(0U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(8)));
  Check.Equal(305U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(12)));

  var source=new PreyDeliverySource{AutoClock=false,UseStartCountdown=true};
  await using var f=new Fixture(runtimeServices:source);
  f.Catalog.Rules=f.Catalog.Rules with {MaximumParties=3,PreyDeck=new(59,3,900,260,5),NormalEntryCosts=[new(501,1)]};
  var leader=await f.Add(1);var peer=await f.Add(2);
  await f.Create(leader);
  await f.Raids.ApplyAsync(peer.Identity,leader.Identity.Uid,1,2);
  await f.Raids.ApproveAsync(leader.Identity,peer.Identity.Uid);
  await f.Raids.ManageAsync(leader.Identity,new(2,leader.Identity.Uid,11,true));
  await f.Raids.ManageAsync(leader.Identity,new(2,peer.Identity.Uid,21,true));
  await f.Route(leader,()=>f.Change(leader,area:2));await f.Route(peer,()=>f.Change(peer,area:2));
  leader.Sender.Clear();peer.Sender.Clear();

  var reserved=await f.Raids.ReserveRuntimeAsync(leader.Identity,Guid.NewGuid());
  var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
  var reqMembers=reserved.Reservation!.Raid.Members.Select(m=>{var i=m.Identity;var acc=i.Session.Snapshot.Get<LocalAccountSnapshot>()!;var stk=new LocalAssetsSnapshot(i.OwnerGuid,i.Epoch,i.Uid,acc.Selected!.Revision,[]){Items=[new(Guid.NewGuid(),ticket,3,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};return new LocalRaidSharedAdmissionMember(i,acc,stk,i.Session.Snapshot.Get<LocalChannelState>()!);}).ToImmutableArray();
  var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,reserved.Reservation.Program,reserved.Reservation.InitializationImage,reqMembers);
  using var write=new PreyDeliveryWrite(req);
  source.Tick+=30_000; // A slow ticket COMMIT must not consume a 15-second preparation window.
  var firstReload=new System.Collections.Concurrent.ConcurrentDictionary<Guid,bool>();
  f.Store.BeforeRead=owner=>{
   if(f.Raids.Snapshot.Runtimes.GetValueOrDefault(reserved.Runtime!.RaidId)?.Phase==LocalRaidSharedRuntimePhase.Running)
    firstReload.TryAdd(owner,(owner==leader.Session.Id?leader:peer).Sender.Has(581));
  };
  var activated=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,write));
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(581)&&peer.Sender.Has(581)&&leader.Sender.Has(584),"Prey start did not emit N581 countdown prepare and N584 countdown remaining");
  await Until(()=>firstReload.Count==2,"both players must refresh after confirmed admission");
  True(firstReload.Values.All(sent=>sent),"native opening animation waited for the post-admission player reload");
  Check.Equal(source.Tick+15_000,activated.Runtime!.Mechanics.SharedSource!.StartAtTick!.Value);
  Check.Equal(15U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(leader.Sender.Last(584).Body.AsSpan(1)));
  f.Store.BeforeRead=null;
  True(leader.Sender.Last(581).Body.Length==0,"N581 Prepare must have an empty body");
  True(!leader.Sender.Has(583)||leader.Sender.Last(583).Body[0]==7,"Prey start fabricated a fake N583(1,150) merchant timer");

  var sharedModule=new LocalRaidSharedModule(f.Raids,f.Delivery,null!,null!);
  var routes=sharedModule.Routes([]).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
  var leaderCtx=new RouteContext(leader.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){ChannelId=50,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
  var peerCtx=new RouteContext(peer.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){ChannelId=50,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
  leader.Sender.Clear();peer.Sender.Clear();

  var badPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1634,20,rawTarget),TransportKind.Game,PacketDirection.ClientToServer);
  var rejectedRoute=await routes[1634].HandleAsync(badPacket,peerCtx,default);
  Check.Equal("SharedRaidRejected",rejectedRoute.Outcome);
  await Task.Delay(30);
  True(!leader.Sender.Has(1583)&&!peer.Sender.Has(1583),"non-leader C1634 broadcast N1583");

  var setPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1634,21,rawTarget),TransportKind.Game,PacketDirection.ClientToServer);
  var setRoute=await routes[1634].HandleAsync(setPacket,leaderCtx,default);
  Check.Equal("SharedRaidPreyTargetUpdated",setRoute.Outcome);
  await Until(()=>leader.Sender.Has(1583)&&peer.Sender.Has(1583),"leader C1634 did not broadcast N1583 to all raid members");
  Check.Bytes(LocalRaidPackets.PreyTargetNotice(1,0,305),leader.Sender.Last(1583).Body);
  Check.Bytes(LocalRaidPackets.PreyTargetNotice(1,0,305),peer.Sender.Last(1583).Body);

  leader.Sender.Clear();peer.Sender.Clear();
  byte[] clearRaw=new PacketWriter(12).U32(2).U32(0).U32(0).Bytes();
  var clearPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1634,22,clearRaw),TransportKind.Game,PacketDirection.ClientToServer);
  await routes[1634].HandleAsync(clearPacket,leaderCtx,default);
  await Until(()=>leader.Sender.Has(1583)&&peer.Sender.Has(1583),"leader C1634 clear did not broadcast N1583 action 2");
  Check.Bytes(LocalRaidPackets.PreyTargetNotice(2,0,0),leader.Sender.Last(1583).Body);
 }
 static async Task SharedDeckTransitionAndHistoryCatchup()
 {
  var source=new PreyDeliverySource();
  await using var f=new Fixture(runtimeServices:source);
  f.Catalog.Rules=f.Catalog.Rules with {MaximumParties=3,PreyDeck=new(59,3,900,260,5),NormalEntryCosts=[new(501,1)]};
  var leader=await f.Add(1);var peer=await f.Add(2,activate:false);
  await f.Create(leader);
  await f.Raids.ApplyAsync(peer.Identity,leader.Identity.Uid,1,2);
  await f.Raids.ApproveAsync(leader.Identity,peer.Identity.Uid);
  await f.Raids.ManageAsync(leader.Identity,new(2,leader.Identity.Uid,11,true));
  await f.Raids.ManageAsync(leader.Identity,new(2,peer.Identity.Uid,21,true));
  await f.Route(leader,()=>f.Change(leader,area:2));await f.Change(peer,area:2);
  var reserved=await f.Raids.ReserveRuntimeAsync(leader.Identity,Guid.NewGuid());
  True(reserved.Result==LocalRaidSharedRuntimeStatus.Reserved,"Prey runtime reservation failed: "+reserved.Reason);
  var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
  var reqMembers=reserved.Reservation!.Raid.Members.Select(m=>{var i=m.Identity;var acc=i.Session.Snapshot.Get<LocalAccountSnapshot>()!;var stk=new LocalAssetsSnapshot(i.OwnerGuid,i.Epoch,i.Uid,acc.Selected!.Revision,[]){Items=[new(Guid.NewGuid(),ticket,3,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};return new LocalRaidSharedAdmissionMember(i,acc,stk,i.Session.Snapshot.Get<LocalChannelState>()!);}).ToImmutableArray();
  var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,reserved.Reservation.Program,reserved.Reservation.InitializationImage,reqMembers);
  using var write=new PreyDeliveryWrite(req);
  var activated=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,write));
  True(activated.Result==LocalRaidSharedRuntimeStatus.Activated,"Prey runtime activation failed");
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(574)&&leader.Sender.Last(574).Body[0]==2&&leader.Sender.Active==0,"leader did not receive Prey deck boarding State(2,0)");
  leader.Sender.Clear();
  for(int i=0;i<265;i++)
  {
   source.Tick+=1000;
   var tick=await f.Raids.AdvanceRuntimeClockAsync(activated.Runtime!.RaidId);
   True(tick.Result==LocalRaidSharedRuntimeStatus.ClockAdvanced,"clock did not advance");
  }
  True(f.Raids.Snapshot.Runtimes[activated.Runtime!.RaidId].History[0].Cursor>1,"bounded history window did not roll past cursor 1");
  leader.Sender.Clear();
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(570)&&leader.Sender.Has(572)&&leader.Sender.Active==0&&leader.Closed==0,"leader failed bounded history catchup");
  leader.Sender.Clear();
  await f.Route(leader,()=>f.Change(leader,area:4));
  await Task.Delay(50);
  True(leader.Closed==0,"Prey deck 59/3 -> 59/4 transition disconnected leader after 256+ history events");
  True(!leader.Sender.Has(574)&&!leader.Sender.HasRaidAction(0),"Prey deck transition reset SharedReceipt and replayed initial State/Created");
  await f.Route(peer);
  await Until(()=>peer.Sender.Has(574)&&peer.Sender.Last(574).Body[0]==2&&peer.Sender.Has(570)&&peer.Closed==0,"late peer baseline failed after history window rolled");
 }
 static async Task SharedRoomNativeSymbolsAndDebuffDelivery()
 {
  var source=new PreyDeliverySource{AutoClock=false};
  await using var f=new Fixture(runtimeServices:source);
  f.Catalog.Rules=f.Catalog.Rules with {MaximumParties=3,PreyDeck=new(59,3,900,260,5),NormalEntryCosts=[new(501,1)]};
  var leader=await f.Add(1);var peer=await f.Add(2);
  await f.Create(leader);
  await f.Raids.ApplyAsync(peer.Identity,leader.Identity.Uid,1,2);
  await f.Raids.ApproveAsync(leader.Identity,peer.Identity.Uid);
  await f.Raids.ManageAsync(leader.Identity,new(2,leader.Identity.Uid,11,true));
  await f.Raids.ManageAsync(leader.Identity,new(2,peer.Identity.Uid,21,true));
  await f.Route(leader,()=>f.Change(leader,area:2));await f.Route(peer,()=>f.Change(peer,area:2));
  var reserved=await f.Raids.ReserveRuntimeAsync(leader.Identity,Guid.NewGuid());
  var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
  var reqMembers=reserved.Reservation!.Raid.Members.Select(m=>{var i=m.Identity;var acc=i.Session.Snapshot.Get<LocalAccountSnapshot>()!;var stk=new LocalAssetsSnapshot(i.OwnerGuid,i.Epoch,i.Uid,acc.Selected!.Revision,[]){Items=[new(Guid.NewGuid(),ticket,3,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};return new LocalRaidSharedAdmissionMember(i,acc,stk,i.Session.Snapshot.Get<LocalChannelState>()!);}).ToImmutableArray();
  var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,reserved.Reservation.Program,reserved.Reservation.InitializationImage,reqMembers);
  using var write=new PreyDeliveryWrite(req);
  var activated=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,write));
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(574)&&peer.Sender.Has(574),"initial boarding missing");

  // Leader enters 4988: N29/N120 scene setup is followed by N570 carrying run.Source.NativeSymbols (225->1, 217->0).
  leader.Sender.Clear();peer.Sender.Clear();
  await f.Route(leader,()=>f.Change(leader,area:4));
  await f.Raids.RefreshPreyBoardingAsync(leader.Identity);
  var selected=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedSelectInput(activated.Runtime!.RaidId,activated.Runtime.Generation,4988,10));
  var run=selected.Run!;
  LocalRaidSharedRunFence Fence(LocalRaidSharedRuntime rt,LocalRaidSharedRun r)=>new(rt.RaidId,rt.Generation,rt.Stage.Scope.PhaseGeneration,r.PartyId,r.RunId,r.RoomGeneration,rt.Stage.Scope.SourceIdentity,r.Prepared.Layout.ResourceHash);
  var entered=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedEnterInput(Fence(selected.Runtime!,run),11));
  True(entered.Result==LocalRaidSharedRuntimeStatus.Entered,"shared enter failed: "+entered.Reason);
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(29)&&leader.Sender.Last(570).Body.Length==17,"entry scene did not append sorted two-pair NativeSymbols");
  var entryFrames=leader.Sender.Snapshot();
  int idx29=entryFrames.FindLastIndex(p=>p.Opcode==29),idx120=entryFrames.FindLastIndex(p=>p.Opcode==120),idx570=entryFrames.FindLastIndex(p=>p.Opcode==570);
  True(idx29>=0&&idx120>idx29&&idx570>idx120,"entry NativeSymbols N570 must follow complete N29..N120 scene setup");
  True(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(entryFrames[idx570].Body.AsSpan(1))==217U
   &&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(entryFrames[idx570].Body.AsSpan(9))==225U,"entry NativeSymbols were not ordered by ascending key");

  // Finish loading room 0, clear monster, and move to boss room (1,0): N29->N36 is followed by N570 (217->1, 225->1).
  var loaded=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedLoadedInput(Fence(entered.Runtime!,entered.Run!),12));
  var clearedRoom=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedMonsterDeathInput(Fence(loaded.Runtime!,loaded.Run!),loaded.Run!.ActorFirst,13));
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(37)&&leader.Sender.Has(38),"room0 load/death missing");
  leader.Sender.Clear();peer.Sender.Clear();
  var moved=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedMoveInput(Fence(clearedRoom.Runtime!,clearedRoom.Run!),1,0,14));
  True(moved.Result==LocalRaidSharedRuntimeStatus.Moved,"move to boss room failed: "+moved.Reason);
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(29)&&leader.Sender.Has(570),"boss room transition missing N29 or N570");
  var moveFrames=leader.Sender.Snapshot();
  int move29=moveFrames.FindLastIndex(p=>p.Opcode==29),move570=moveFrames.FindLastIndex(p=>p.Opcode==570);
  True(move29>=0&&move570>move29,"room transition NativeSymbols N570 must follow N29 StartShared");
  True(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(moveFrames[move570].Body.AsSpan(5))==1U,"updated NativeSymbols value was not projected to new room");

  // Standalone PreyDebuffEffect on next clock targets only leader's boss room, not town peer.
  var bossLoaded=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedLoadedInput(Fence(moved.Runtime!,moved.Run!),15));
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(37),"boss room load missing");
  leader.Sender.Clear();peer.Sender.Clear();
  source.EmitDebuffPulse=true;source.Tick+=1000;
  var pulsed=await f.Raids.AdvanceRuntimeClockAsync(bossLoaded.Runtime!.RaidId);
  True(pulsed.Result==LocalRaidSharedRuntimeStatus.ClockAdvanced,"debuff clock did not advance");
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(570),"boss room recipient did not receive targeted PreyDebuff N570");
  await Task.Delay(40);
  True(!peer.Sender.Has(570),"non-targeted town peer received boss-room-only PreyDebuff reassert");
  True(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(leader.Sender.Last(570).Body.AsSpan(1))==215U
   &&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(leader.Sender.Last(570).Body.AsSpan(5))==1U,"boss room PreyDebuff N570 payload mismatch");
 }
 static async Task OzmaNormalDifficultyDeliveryTracksHardmodeSymbol()
 {
  var source=new OzmaDifficultyDeliverySource();
  var rules=RosterLobby(LocalChannelKind.Ozma,7) with {MaximumParties=3,NormalEntryCosts=[new(501,1)]};
  await using var f=new Fixture(runtimeServices:source,channelKind:LocalChannelKind.Ozma,rules:rules);
  var leader=await f.Add(1);var peer=await f.Add(2);
  var created=(LocalRaidOutcome)(await leader.Session.SubmitAsync(new LocalRaidCreateCommand(7,[82,65,73,68],0,0,0,7))).Outcome!;
  True(created.Result==LocalRaidStatus.Created,"ozma create failed");
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(578),"ozma create projection absent");
  await f.Raids.ApplyAsync(peer.Identity,leader.Identity.Uid,1,2);
  await f.Raids.ApproveAsync(leader.Identity,peer.Identity.Uid);
  await f.Raids.ManageAsync(leader.Identity,new(0,leader.Identity.Uid,1,true));
  await f.Raids.ManageAsync(leader.Identity,new(0,peer.Identity.Uid,2,true));
  await f.Route(leader,()=>f.Change(leader,area:2));await f.Route(peer,()=>f.Change(peer,area:2));
  var reserved=await f.Raids.ReserveRuntimeAsync(leader.Identity,Guid.NewGuid());
  True(reserved.Reservation is not null,"ozma reserve failed: "+reserved.Reason);
  var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
  var reqMembers=reserved.Reservation!.Raid.Members.Select(m=>{var i=m.Identity;var acc=i.Session.Snapshot.Get<LocalAccountSnapshot>()!;var stk=new LocalAssetsSnapshot(i.OwnerGuid,i.Epoch,i.Uid,acc.Selected!.Revision,[]){Items=[new(Guid.NewGuid(),ticket,3,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};return new LocalRaidSharedAdmissionMember(i,acc,stk,i.Session.Snapshot.Get<LocalChannelState>()!);}).ToImmutableArray();
  var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,reserved.Reservation.Program,reserved.Reservation.InitializationImage,reqMembers);
  using var write=new PreyDeliveryWrite(req);
  var activated=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,write));
  True(activated.Result==LocalRaidSharedRuntimeStatus.Activated,"ozma activation failed: "+activated.Reason);
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(574)&&peer.Sender.Has(574),"ozma initial state missing");
  leader.Sender.Clear();peer.Sender.Clear();

  LocalRaidSharedRunFence Fence(LocalRaidSharedRuntime rt,LocalRaidSharedRun r)=>new(rt.RaidId,rt.Generation,rt.Stage.Scope.PhaseGeneration,r.PartyId,r.RunId,r.RoomGeneration,rt.Stage.Scope.SourceIdentity,r.Prepared.Layout.ResourceHash);
  // Party 1 enters ordinary Ozma dungeon 100000592 (hardmode count 201 remains 0).
  var sel1=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedSelectInput(activated.Runtime!.RaidId,activated.Runtime.Generation,100000592,10));
  var ent1=await f.Raids.SubmitRuntimeAsync(leader.Identity,new LocalRaidSharedEnterInput(Fence(sel1.Runtime!,sel1.Run!),11));
  True(ent1.Result==LocalRaidSharedRuntimeStatus.Entered,"ozma ordinary enter failed: "+ent1.Reason);
  Check.Equal(0,ent1.Runtime!.Stage.Symbols.GetValueOrDefault(201));

  // Before publishing, Party 2 enters hardmode dungeon 100000595 whose ON ENTER DUNGEON increments symbol 201 to 1.
  var sel2=await f.Raids.SubmitRuntimeAsync(peer.Identity,new LocalRaidSharedSelectInput(ent1.Runtime.RaidId,ent1.Runtime.Generation,100000595,12));
  var ent2=await f.Raids.SubmitRuntimeAsync(peer.Identity,new LocalRaidSharedEnterInput(Fence(sel2.Runtime!,sel2.Run!),13));
  True(ent2.Result==LocalRaidSharedRuntimeStatus.Entered,"ozma hardmode enter failed: "+ent2.Reason);
  Check.Equal(1,ent2.Runtime!.Stage.Symbols.GetValueOrDefault(201));

  // Single publish delivers both queued Enter events: Party 1 keeps its event-time difficulty 0, Party 2 gets 1.
  f.Delivery.Publish();
  await Until(()=>leader.Sender.Has(28)&&peer.Sender.Has(28),"ozma N28 frames missing");
  var info1=leader.Sender.Last(28).Body;
  var info2=peer.Sender.Last(28).Body;
  Check.Equal(100000592U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(info1));
  Check.Equal((byte)0,info1[4]);
  Check.Equal(100000595U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(info2));
  Check.Equal((byte)1,info2[4]);
 }
 sealed class OzmaDifficultyDeliverySource:TimeProvider,ILocalRaidSharedRuntimeServices
 {
  public long Tick=1000;private readonly StageProgram program=MakeProgram();
  private readonly LocalRaidDungeonDefinition d592=MakeDungeon(100000592),d595=MakeDungeon(100000595);
  public TimeProvider Time=>this;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>Tick;
  public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,22,0,0,0,TimeSpan.Zero).AddMilliseconds(Tick);
  public StageProgram GetProgram(byte type)=>program;
  public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint id)=>id switch {100000592=>d592,100000595=>d595,_=>throw new NotSupportedException()};
  public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram s,LocalRaidDungeonDefinition? d)=>true;
  public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)=>new(c.Program,c.Stage,c.Mechanics,c.EvidenceId,c.TimestampFrequency,c.Utc.ToUnixTimeSeconds());
  public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
  {
   LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
   _=>[]
  };
  public bool Consumes(StageRuntimeRequest r)=>true;
  public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
  {
   if(c.Kind==LocalRaidSharedRuntimeEventKind.Activation)
    m=m with {SharedSource=new(p.Scope,0,c.Tick,c.Tick+3600_000,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=true}};
   return new(p.After,m,LocalRaidSharedSourceServices.Runs(c),LocalRaidSharedRuntimePhase.Running,[]);
  }
  public long? NextDue(LocalRaidSharedRuntime r)=>null;
  static LocalRaidDungeonDefinition MakeDungeon(uint id)
  {
   var r0=new LocalDungeonRoom(0,0,100002801,[new(109010898,135,3){BlocksRoom=true}]);
   return new(7,0,id,new('7',64),new(id,100,0,0,0,r0){Difficulty=4,Rooms=[r0],ResourceHash=new('8',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0},null){Mode=LocalRaidMode.Normal};
  }
  static StageProgram MakeProgram()
  {
   var at=new StageSourceSpan("ozma-difficulty-delivery.etc",1,100,new('E',64));
   var hp592=new StageSymbol(50,"100000592 DGN HP");
   var hp595=new StageSymbol(51,"100000595 DGN HP");
   var hardmode=new StageSymbol(201,"HARDMODE CLEAR COUNT");
   var rule=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,new(100000595),at),[],
    [new StageSetSymbol(hardmode,StageSetOperation.Add,new StageConstantOperand(1),at)],at);
   var stage=new StageDefinition(0,"ozma",new("ozma.img",0),null,
    [new(new(100000592),null,new(hp592,100),StageDungeonState.Open,1,null,null,null,null,at),
     new(new(100000595),null,new(hp595,100),StageDungeonState.Open,1,null,null,null,null,at)],
    [],[],[rule],[],[],[],at);
   var src=new StageResourceIdentity(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),123)};
   var symbols=ImmutableDictionary<string,StageSymbol>.Empty.Add(hp592.Name,hp592).Add(hp595.Name,hp595).Add(hardmode.Name,hardmode);
   return new(7,src,symbols,
    new(2,[1800,1800],null,300,0,[0,0,0,0],null,12,4,1,[98,2],300,[]),new(null,[],[],[],[],[]),[stage,stage with {WireIndex=1}],[]);
  }
 }
 sealed class PreyDeliveryWrite(LocalRaidSharedAdmissionRequest req):IPreparedLocalRaidSharedAdmissionWrite
 {
  public LocalRaidSharedAdmissionReceipt Receipt {get;}=LocalRaidSharedAdmissionRules.Plan(req).Receipt;
  public bool Replay=>false;public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>[];
  public void Commit(){}public void Dispose(){}
 }
 sealed class PreyDeliverySource:TimeProvider,ILocalRaidSharedRuntimeServices
 {
  public long Tick=1000;public bool AutoClock=true,EmitDebuffPulse,UseStartCountdown;private readonly StageProgram program=MakeProgram();private readonly LocalRaidDungeonDefinition dungeon=MakeDungeon();
  public TimeProvider Time=>this;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>Tick;
  public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,17,0,0,0,TimeSpan.Zero).AddMilliseconds(Tick);
  public StageProgram GetProgram(byte type)=>program;
  public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint id)=>id==4988?dungeon:throw new NotSupportedException();
  public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram s,LocalRaidDungeonDefinition? d)=>true;
  public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)=>new(c.Program,c.Stage,c.Mechanics,c.EvidenceId,c.TimestampFrequency,c.Utc.ToUnixTimeSeconds());
  public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
  {
   LocalRaidSharedRuntimeEventKind.Clock=>[new StageClockFact()],
   LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(4988))],
   LocalRaidSharedRuntimeEventKind.MapEntered=>[new StageOwnerMapEntered(new(checked((int)c.ProposedRun!.Room.MapId)))],
   _=>[]
  };
  public bool Consumes(StageRuntimeRequest r)=>true;
  public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
  {
   var stage=p.After;var runs=LocalRaidSharedSourceServices.Runs(c);var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();
   if(c.Kind==LocalRaidSharedRuntimeEventKind.Activation)
    m=m with {SharedSource=new(p.Scope,0,c.Tick,c.Tick+3600_000,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=!UseStartCountdown,StartAtTick=UseStartCountdown?c.Tick+15_000:null}};
   else if(c.Kind==LocalRaidSharedRuntimeEventKind.Enter&&c.ProposedRun is {} entered)
    runs=runs.SetItem(entered.PartyId,entered with {Source=new(1,ImmutableDictionary<int,int>.Empty.Add(225,1).Add(217,0),[])});
   else if(c.Kind==LocalRaidSharedRuntimeEventKind.MapEntered&&c.ProposedRun is {} moved)
    runs=runs.SetItem(moved.PartyId,moved with {Source=new(2,(moved.Source?.NativeSymbols??ImmutableDictionary<int,int>.Empty).SetItem(217,1),[])});
   else if(c.Kind==LocalRaidSharedRuntimeEventKind.Clock)
   {
    if(EmitDebuffPulse)
    {
     EmitDebuffPulse=false;
     var targets=runs.Values.Where(r=>r.Occupies&&r.Room.MapId==306001666).Select(r=>LocalRaidSharedSourceServices.Fence(c,r)).ToImmutableArray();
     effects.Add(new LocalRaidSharedPreyDebuffEffect(p.Scope,c.EvidenceId,new(215,"ISYS PATTERN"),30,180,30000,targets));
    }
    else stage=stage with {Version=stage.Version+1,Symbols=stage.Symbols.SetItem(50,Math.Max(1,stage.Symbols[50]-1))};
   }
   return new(stage,m,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
  }
  public long? NextDue(LocalRaidSharedRuntime r)=>AutoClock||EmitDebuffPulse?Tick:null;
  static LocalRaidDungeonDefinition MakeDungeon()
  {
   var r0=new LocalDungeonRoom(0,0,306001665,[new(2001,100,0){BlocksRoom=true}]){Gates=1};
   var r1=new LocalDungeonRoom(1,0,306001666,[new(2002,100,3){BlocksRoom=true}]){Gates=4};
   return new(3,0,4988,new('7',64),new(4988,95,0,1,0,r0){Rooms=[r0,r1],ResourceHash=new('8',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0},null);
  }
  static StageProgram MakeProgram()
  {
   var at=new StageSourceSpan("prey-delivery.etc",1,100,new('E',64));var ship=new StageSymbol(50,"SLENIKON HP");
   var rule=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,new(4988),at),[],[new StageSetTimer(new(StageTimerFamily.Ordinary,1,1),1,at)],at);
   var stage=new StageDefinition(0,"prey",new("prey.img",0),null,[new(new(4988),null,new(ship,1000),StageDungeonState.Open,1,null,null,null,null,at)],[],[],[rule],[],[],[],at);
   var src=new StageResourceIdentity(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),123)};
   return new(3,src,ImmutableDictionary<string,StageSymbol>.Empty.Add(ship.Name,ship),new(2,[1800,1800],null,300,0,[0,0,0,0],null,12,4,1,[59,2],300,[]),new(null,[],[],[],[],[]),[stage,stage with {WireIndex=1}],[]);
  }
 }
 sealed record Seed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
 sealed record Seeded(Seed Seed):IModuleOutcome {public string Status=>"Seed";public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];}
 sealed class SeedExecutor:ICommandExecutor {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Seed",new Seeded((Seed)command)));}
 sealed class Catalog:ILocalRaidLobbyCatalog {public LocalRaidLobbyDefinition Rules=new(3,50,95,8935,new(59,1,820,200,5),new(59,2,900,260,5),767,768,1,4,false,false,new('A',64));public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Rules];public LocalRaidLobbyDefinition? Get(byte t)=>t==Rules.RaidType?Rules:null;}
 sealed class Lifecycle:IConnectionLifecycle {public ValueTask OpenedAsync(TransportKind t,RouteContext c,CancellationToken token)=>ValueTask.CompletedTask;public ValueTask ClosedAsync(TransportKind t,GameSession s)=>ValueTask.CompletedTask;}
 sealed class Handler(Func<Task>? action):IFrameHandler {public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t){if(action!=null)await action();return new("OK");}}
 sealed class Barrier {public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);}
 sealed class Sender {
  readonly object gate=new();readonly List<WirePacket> frames=[];Barrier? block;ushort? blockOpcode;Barrier? started;ushort startedOpcode;Barrier? untilClosed;ushort untilClosedOpcode;public Barrier? Cleanup;public int Active;
  public bool HasRaidAction(uint action){lock(gate)return frames.Any(p=>p.Opcode==578&&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4))==action);}
  public Barrier BlockUntilClose(ushort opcode){lock(gate){untilClosedOpcode=opcode;return untilClosed=new();}}
  public void SignalClose(){lock(gate)untilClosed?.Release.TrySetResult();}
  public Barrier BlockStarted(ushort opcode){lock(gate){startedOpcode=opcode;return started=new();}}
  public Barrier BlockNext(ushort? opcode=null){lock(gate){True(block is null,"existing sender barrier");blockOpcode=opcode;return block=new();}}
  public async ValueTask Send(byte[] raw,Func<bool>? guard,CancellationToken token){Interlocked.Increment(ref Active);try{Barrier? b;var decoded=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);lock(gate){b=blockOpcode is null||blockOpcode==decoded.Opcode?block:null;if(b!=null){block=null;blockOpcode=null;}}if(b!=null){b.Entered.TrySetResult();await b.Release.Task.WaitAsync(token);}token.ThrowIfCancellationRequested();if(guard?.Invoke()==false)throw new LocalPlayerProjectionStaleException();Barrier? after;lock(gate){after=startedOpcode==decoded.Opcode?started:null;if(after!=null)started=null;}if(after!=null){after.Entered.TrySetResult();await after.Release.Task.WaitAsync(token);}Barrier? closedOnly;lock(gate)closedOnly=untilClosedOpcode==decoded.Opcode?untilClosed:null;if(closedOnly!=null){closedOnly.Entered.TrySetResult();await closedOnly.Release.Task;if(Cleanup is {} drain){drain.Entered.TrySetResult();await drain.Release.Task;}throw new IOException("Original connection closed after a started frame");}var p=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);lock(gate)frames.Add(p);}catch(OperationCanceledException){if(Cleanup is {} cleanup){cleanup.Entered.TrySetResult();await cleanup.Release.Task;}throw;}finally{Interlocked.Decrement(ref Active);}}
  public bool Has(ushort op){lock(gate)return frames.Any(x=>x.Opcode==op);}public WirePacket Last(ushort op){lock(gate)return frames.Last(x=>x.Opcode==op);}public List<WirePacket> Snapshot(){lock(gate)return [..frames];}public void Clear(){lock(gate)frames.Clear();}
 }
 sealed class Player(GameSession session,Sender sender,RouteContext context,RaidPreyBattleClearFixture.Memory assets){public GameSession Session=session;public Sender Sender=sender;public RouteContext Context=context;public RaidPreyBattleClearFixture.Memory Assets=assets;public LocalPlayerIdentity Identity=null!;public int Closed;}
 sealed class Fixture:IAsyncDisposable {
  public readonly LocalPlayerConnections Players=new(8);public readonly Catalog Catalog=new();public readonly LeaseReader Store=new();public readonly LocalRaidRecruiting Raids;public readonly LocalRaidRecruitDelivery Delivery;readonly List<Player> owners=[];readonly bool sharedRuntime;
  readonly LocalChannelKind channelKind;
  public Fixture(int queue=32,TimeSpan? timeout=null,ILocalRaidSharedRuntimeServices? runtimeServices=null,
   LocalChannelKind channelKind=LocalChannelKind.Prey,LocalRaidLobbyDefinition? rules=null)
  {this.channelKind=channelKind;if(rules is not null)Catalog.Rules=rules;sharedRuntime=runtimeServices is not null;Raids=new(Catalog,Players,8,8,runtimeServices);Delivery=new(Players,Raids,new Lifecycle(),queue,timeout??TimeSpan.FromSeconds(2));}
  static LocalCharacterStats Stats()
  {
   string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
   return new(keys.ToImmutableDictionary(key=>key,key=>key is "hp_max" or "mp_max"?100L:0L));
  }
  public async Task<Player> Add(int number,bool activate=true){var assets=new RaidPreyBattleClearFixture.Memory();ICommandExecutor exec=new LocalRaidExecutor(Store,Catalog,new SeedExecutor(),null,Raids);if(sharedRuntime)exec=new LocalRaidSharedPlayerExecutor(Store,assets,Raids,exec,null,Catalog);var session=new GameSession(8,exec);var sender=new Sender();var context=new RouteContext(session,(_,_)=>throw new InvalidOperationException("enqueue send used"),(_,_)=>ValueTask.CompletedTask){ChannelId=Catalog.Rules.ChannelType,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};var p=new Player(session,sender,context,assets);owners.Add(p);var c=new LocalCharacter(checked((ushort)(100+number)),0,"PLAYER"+number,2,100,0,0,Stats(),Catalog.Rules.RecruitingPoint.Town,Catalog.Rules.RecruitingPoint.Area,820,200,5,0,new('A',64)){Gameplay=new([],new(0,0,0,1,156,156,0,100,100),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(Catalog.Rules.RequiredQuest,1)},true)};True(LocalEntryModule.View(c).Stats[84]==100,"fixture must bind production stats with real nineteen-key seed");var a=new LocalAccountSnapshot("cloud:"+number,session.Id,1,LocalEntryPhase.TownReady,[c],c);Store.Accounts[session.Id]=a;assets.Account=a;assets.Assets=new(session.Id,1,c.Id,0,[]);await session.SubmitAsync(new Seed(a,new(channelKind,true,Catalog.Rules.RecruitingPoint){SelectionGeneration=1}));Players.Register(session);var binding=Players.BindAuthenticated(session,TransportKind.Game,a.Account,Catalog.Rules.ChannelType,sender.Send,()=>{Interlocked.Increment(ref p.Closed);sender.SignalClose();});Players.Admit(binding);Players.TryGetIdentity(session,out p.Identity);if(activate){await Route(p);await Until(()=>p.Sender.Has(577),"initial ready baseline absent");p.Sender.Clear();}return p;}
  public Task Route(Player p,Func<Task>? action=null,CancellationToken token=default)=>Delivery.Routes([new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1),new Handler(action))]).Single().Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1,0,false,[],[]),p.Context,token).AsTask();
  public async Task Create(Player p){var r=(LocalRaidOutcome)(await p.Session.SubmitAsync(LocalRaidRecruitDeliveryTests.Create())).Outcome!;True(r.Result==LocalRaidStatus.Created,"fixture create failed");Delivery.Publish();await Until(()=>p.Sender.Has(578),"own create projection absent");}
  public async Task Change(Player p,string? name=null,long? revision=null,long? selection=null,int? area=null,int? x=null,bool? ready=null){var a=p.Session.Snapshot.Get<LocalAccountSnapshot>()!;var scene=p.Session.Snapshot.Get<LocalChannelState>()!;var c=a.Selected! with {Name=name??a.Selected!.Name,Revision=revision??a.Selected!.Revision};a=a with {Characters=[c],Selected=c};var point=scene.Position! with {Area=checked((ushort)(area??scene.Position!.Area)),X=checked((ushort)(x??scene.Position!.X))};scene=scene with {Ready=ready??scene.Ready,SelectionGeneration=selection??scene.SelectionGeneration,Position=point,LastTransition=area is not null&&point.Area!=scene.Position!.Area?new(c.Id,scene.Position!,point,false):scene.LastTransition};Store.Accounts[p.Session.Id]=a;p.Assets.Account=a;await p.Session.SubmitAsync(new Seed(a,scene));Players.TryGetIdentity(p.Session,out p.Identity);}
  public async ValueTask DisposeAsync(){await Delivery.DisposeAsync();await Players.DisposeAsync();await Raids.DisposeAsync();foreach(var p in owners)await p.Session.DisposeAsync();}
 }
 sealed class LeaseReader:ILocalEntryStore {
 public Action<Guid>? BeforeRead;
 public System.Collections.Concurrent.ConcurrentDictionary<Guid,LocalAccountSnapshot> Accounts=[];public int ReadCount;public bool Fail;public Task InitializeLocalEntryAsync(CancellationToken t)=>Task.CompletedTask;public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken t){t.ThrowIfCancellationRequested();BeforeRead?.Invoke(owner);Interlocked.Increment(ref ReadCount);if(Fail)throw new LocalEntryLeaseException();var a=Accounts[owner];if(a.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(a);}public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid o,CancellationToken t)=>throw new NotSupportedException();public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot e,string n,LocalCharacterTemplate c,uint v,CancellationToken t)=>throw new NotSupportedException();public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot e,LocalAccountSnapshot n,bool r,CancellationToken t)=>throw new NotSupportedException();public Task ReleaseOwnerAsync(Guid o,CancellationToken t)=>Task.CompletedTask;
 }
}
