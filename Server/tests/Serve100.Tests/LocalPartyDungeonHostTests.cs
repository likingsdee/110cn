using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party dungeon Host preserves a delayed follower selector N27 before committed N28 N29",DelayedSelector);
        yield return("Party dungeon Host serializes concurrent entry after every member selector batch is queued",ConcurrentProjection);
        yield return("Party dungeon Host disposal cancels and joins replaced and current loading deadline work",DeadlineDisposal);
        yield return("Party dungeon Host requester queue failure cannot suppress healthy follower committed entry",FailedRequester);
        yield return("Party dungeon Host reports the actual member level fatigue and selector cancellation audience",MemberAdmissionFeedback);
        yield return("Party module unrelated consecutive ordinary requests bypass blocked shared admission preparation",()=>OrdinaryDuringPreparation(false));
        yield return("Party module unchanged failed ordinary request preserves its error during blocked shared preparation",()=>OrdinaryDuringPreparation(true));
        yield return("Party module ordinary identity and scene failures still retire the original membership",OrdinaryScopeCleanup);
        yield return("Party module ordinary readiness loss consumes pending invitation before readiness returns",OrdinaryInvitationCleanup);
    }

    private static async Task DelayedSelector()
    {
        await using var fixture=await Fixture.Create();
        Check.Equal("LocalPartyDungeonSelectorOpened",(await fixture.Send(0,15,Selector()))!.Outcome);
        var follower=fixture.Queued.Single(batch=>batch.Receiver==1&&batch.Has(0,27));
        Check.True(follower.Guard(),"The current selector was rejected before entry");
        Check.Equal("LocalPartyDungeonEntryStarted",(await fixture.Send(0,16,Enter()))!.Outcome);
        Check.Equal(LocalDungeonPhase.Loading,fixture.Core.Coordinator.For(fixture.Core.Leader)!.Run.Phase);
        Check.True(follower.Guard(),"A delayed required N27 was superseded by the same cohort's successful entry");
        var received=fixture.Queued.Where(batch=>batch.Receiver==1&&batch.Guard()).SelectMany(batch=>batch.Packets).ToArray();
        int selector=Array.FindIndex(received,packet=>packet.Class==0&&packet.Opcode==27);
        int dungeon=Array.FindIndex(received,packet=>packet.Class==0&&packet.Opcode==28);
        int room=Array.FindIndex(received,packet=>packet.Class==0&&packet.Opcode==29);
        Check.True(selector>=0&&dungeon>selector&&room>dungeon,"Follower loading context must precede its committed dungeon and room");
        Check.Equal(1,fixture.Core.Store.Commits);
    }

    private static async Task ConcurrentProjection()
    {
        await using var fixture=await Fixture.Create();
        Task<RouteResult?>? entry=null;
        fixture.QueuedBatch=batch=>
        {
            if(batch.Receiver!=0||!batch.Has(0,27)||entry is not null)return;
            var party=fixture.Core.World.For(fixture.Core.Leader)!;
            Check.Equal(0,LocalSessionProjectionGate.ForParty(party.Generation).CurrentCount);
            entry=fixture.Send(0,16,Enter());
            Check.True(!entry.IsCompleted,"Entry crossed the leader's incomplete selector projection");
            Check.Equal(0,fixture.Core.Store.Prepares);
        };
        await fixture.Send(0,15,Selector());
        Check.True(entry is not null);Check.Equal("LocalPartyDungeonEntryStarted",(await entry!.WaitAsync(fixture.Token))!.Outcome);
        Check.Equal(4,fixture.Queued.Count);
        Check.True(fixture.Queued.Take(2).All(batch=>batch.Has(0,27)),"The complete selector must be queued for every member before entry");
        Check.True(fixture.Queued.Skip(2).All(batch=>batch.Has(0,28)&&batch.Has(0,29)));
        Check.Equal(1,fixture.Core.Store.Commits);
    }

    private static async Task DeadlineDisposal()
    {
        await using var fixture=await Fixture.Create();
        await fixture.Send(0,15,Selector());await fixture.Send(0,16,Enter());
        var first=DeadlineTasks(fixture.Host);Check.Equal(1,first.Length);Check.True(!first[0].IsCompleted);
        foreach(int receiver in new[]{0,1})await fixture.Send(receiver,37,new byte[8]);
        var move=new byte[64];move[0]=1;
        await fixture.Send(0,45,move);
        var second=DeadlineTasks(fixture.Host);Check.True(second.Length>=1);
        Check.True(second.Any(task=>!first.Contains(task)&&!task.IsCompleted),"A new room must own a new pending loading deadline");
        await fixture.Host.DisposeAsync().AsTask().WaitAsync(fixture.Token);
        Check.True(first.Concat(second).All(task=>task.IsCompletedSuccessfully),"Host disposal returned before a captured loading task exited");
        Check.Equal(0,DeadlineTasks(fixture.Host).Length);
        await fixture.Host.DisposeAsync();
        Check.True(fixture.Core.Players.All(player=>player.Session.Snapshot.Active));
        Check.Equal(2,fixture.Core.Store.Commits);
    }

    private static async Task MemberAdmissionFeedback()
    {
        await using var fixture=await Fixture.Create();
        var member=fixture.Core.Players[1];
        await fixture.Send(0,15,Selector());fixture.Queued.Clear();
        Check.Equal("LocalPartyDungeonSelectorCancelDenied",(await fixture.Send(1,132,[]))!.Outcome);
        var denial=fixture.Queued.Single();
        Check.Equal(1,denial.Receiver);Check.True(denial.Guard());Check.Equal((ushort)488,denial.Packets.Single().Opcode);
        Check.Bytes(LocalServerNoticePackets.Announcement("只有队长可以在选图时取消本次地下城选择。"),denial.Packets[0].Body);
        await member.Change(c=>c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0}}},fixture.Core.Store);
        fixture.Queued.Clear();
        Check.Equal("LocalPartyDungeonRejected",(await fixture.Send(0,16,Enter()))!.Outcome);
        AssertFailure(16,LocalDungeonPackets.EntryFatigueRejected(1),"Player2 的疲劳值不足，队伍无法进入该地下城。");
        fixture.Core.Catalog.Definition=fixture.Core.Catalog.Definition with {MinimumLevel=85};
        await member.Change(c=>c with {Level=80},fixture.Core.Store);
        fixture.Queued.Clear();
        Check.Equal("LocalPartyDungeonRejected",(await fixture.Send(0,15,new PacketWriter(4).U32(42).Bytes()))!.Outcome);
        AssertFailure(15,LocalEntryPackets.Failure(4),"Player2 的等级不足，进入该地下城需要达到85级。");
        Check.Equal(0,fixture.Core.Store.Commits);
        void AssertFailure(ushort opcode,byte[] nativeFailure,string notice)
        {
            var batch=fixture.Queued.Single();Check.Equal(0,batch.Receiver);Check.True(batch.Guard());
            Check.True(batch.Packets.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,opcode),(0,488)}));
            Check.Equal((ushort)(200+opcode),batch.Packets[0].Sequence);Check.Bytes(nativeFailure,batch.Packets[0].Body);
            Check.Bytes(LocalServerNoticePackets.Announcement(notice),batch.Packets[1].Body);
        }
    }

    private static async Task FailedRequester()
    {
        await using var fixture=await Fixture.Create();
        await fixture.Send(0,15,Selector());fixture.Queued.Clear();
        fixture.RejectedReceiver=0;
        Check.Equal("LocalPartyDungeonEntryStarted",(await fixture.Send(0,16,Enter()))!.Outcome);
        var follower=fixture.Queued.Single(batch=>batch.Receiver==1);
        Check.True(follower.Guard());Check.True(follower.Has(0,28)&&follower.Has(0,29));
        Check.True(!fixture.Core.Players[0].Session.Snapshot.Active&&fixture.Core.Players[1].Session.Snapshot.Active);
        Check.Equal(1,fixture.Core.Store.Commits);
        Check.True(fixture.Core.Players.All(player=>player.Account.Selected!.Gameplay.Progression.Fatigue==155));
    }

    private static Task[] DeadlineTasks(LocalPartyDungeonHost host)
    {
        var gate=typeof(LocalPartyDungeonHost).GetField("_gate",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(host)!;
        lock(gate)
        {
            var work=(IEnumerable)typeof(LocalPartyDungeonHost).GetField("_work",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(host)!;
            return work.Cast<object>().Select(deadline=>(Task)deadline.GetType().GetProperty("Work")!.GetValue(deadline)!).ToArray();
        }
    }
    private static byte[] Selector()=>new byte[4];
    private static byte[] Enter()=>new PacketWriter(21).U32(42).U8(0).U16(0).U8(0).U8(0).U16(ushort.MaxValue)
        .U32(0).U8(0).U32(0).U8(0).Bytes();
    private sealed record Batch(int Receiver,WirePacket[] Packets,Func<bool> Guard)
    {public bool Has(byte packetClass,ushort opcode)=>Packets.Any(packet=>packet.Class==packetClass&&packet.Opcode==opcode);}
    private sealed class Fixture(LocalPartyDungeonCoordinatorTests.Fixture core) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(10));
        public LocalPartyDungeonCoordinatorTests.Fixture Core=>core;
        public LocalPartyDungeonHost Host {get;}=new(core.World,core.Coordinator);
        public List<RouteContext> Contexts {get;}=[];
        public List<Batch> Queued {get;}=[];
        public Action<Batch>? QueuedBatch;
        public int? RejectedReceiver;
        public CancellationToken Token=>_deadline.Token;
        public static async Task<Fixture> Create(bool unrelated=false)
        {
            var core=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2,19);var fixture=new Fixture(core);
            try
            {
                if(unrelated)core.Players.Add(await LocalPartyDungeonCoordinatorTests.Player.Create(3,core.Store,19));
                // Same complete synthetic stat vocabulary as native actor tests;
                // no PVF input or player data is loaded by these module tests.
                string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance",
                    "dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed",
                    "cast_speed","hit_recovery","jump_power","weight"];
                foreach(var player in core.Players)
                    await player.Change(character=>character with {Stats=new(keys.ToImmutableDictionary(key=>key,key=>key is "hp_max" or "mp_max"?100L:1L))},core.Store);
                for(int index=0;index<core.Players.Count;index++)
                {
                    int receiver=index;var player=core.Players[index];
                    fixture.Contexts.Add(new(player.Session,(_,_)=>throw new InvalidOperationException("A party projection bypassed the bounded batch queue"),
                        (_,_)=>ValueTask.CompletedTask)
                    {
                        ChannelId=19,NativeChannelInformation=true,NativePartyNotices=true,NativePeerKey=checked((uint)(100+index)),
                        OnlinePeers=()=>fixture.Contexts,
                        TrySendBatch=(frames,guard)=>
                        {
                            if(fixture.RejectedReceiver==receiver){player.Session.Cancel();return false;}
                            var batch=new Batch(receiver,frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)).ToArray(),guard);
                            fixture.Queued.Add(batch);fixture.QueuedBatch?.Invoke(batch);return true;
                        }
                    });
                }
                return fixture;
            }
            catch {await fixture.DisposeAsync();throw;}
        }
        public Task<RouteResult?> Send(int receiver,ushort opcode,byte[] body)
        {
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,checked((ushort)(200+opcode)),false,body,[]);
            return Host.HandleAsync(packet,Contexts[receiver],Token).AsTask();
        }
        public async ValueTask DisposeAsync()
        {try{await Host.DisposeAsync();}finally{try{await core.DisposeAsync();}finally{_deadline.Dispose();}}}
    }
}
