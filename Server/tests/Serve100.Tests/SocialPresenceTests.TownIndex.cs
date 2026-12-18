using System.Diagnostics;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SocialPresenceTests
{
    private static async Task OrdinaryMovementIndex()
    {
        await using var world=new LocalPartyWorld(64);
        var module=new LocalPartyModule(world);
        var sessions=new List<GameSession>();var peers=new List<RouteContext>();
        var pending=new List<(RouteContext Peer,ushort[] Ops,Func<bool> Guard)>();int enumerations=0;
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,35,1,false,[],[]);
        async Task<RouteContext> Join(ushort id,int channel,ushort area)
        {
            var session=new GameSession(8,new Executor(id));sessions.Add(session);
            await session.SubmitAsync(new ObserveFrameCommand("Boot"));
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var actor=account.Selected! with{Area=area};
            await session.SubmitAsync(new Change(account with{Selected=actor,Characters=[actor]}));
            RouteContext? peer=null;
            peer=new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channel,OnlinePeers=()=>{enumerations++;return peers;},TrySendBatch=(frames,guard)=>
                {pending.Add((peer!,frames.Select(raw=>Decode(raw).Opcode).ToArray(),guard));return true;}};
            peers.Add(peer);return peer;
        }
        Task Apply(RouteContext peer,Func<LocalCharacter,LocalCharacter> update)=>module.HandleAsync(packet,new ApplyCharacter(update),peer,default).AsTask();
        try
        {
            for(ushort id=1;id<=36;id++)await Join(id,id>24?20:19,(ushort)(id%3==0?2:0));
            var mover=peers[0];await Apply(mover,c=>c with{X=101});pending.Clear();enumerations=0;
            long start=Stopwatch.GetTimestamp();
            for(ushort x=102;x<122;x++)await Apply(mover,c=>c with{X=x});
            Check.Equal(0,enumerations);
            Check.True(pending.All(batch=>batch.Peer.ChannelId==19&&batch.Peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Area==0));
            Check.Equal(20*15,pending.Count);Check.True(pending.All(batch=>batch.Ops.SequenceEqual(new ushort[]{22})));
            Console.WriteLine($"Town index: 20 moves, 36 connections, {pending.Count} visible deliveries, {enumerations} transport enumerations, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}ms");
            var oldMove=pending[0].Guard;pending.Clear();
            await Apply(mover,c=>c with{Area=1});Check.True(!oldMove());
            Check.True(pending.All(batch=>batch.Ops.SequenceEqual(new ushort[]{23})));pending.Clear();
            // A private room has no cross-account audience, including another owner in the same area.
            await Apply(peers[1],c=>c with{Area=1});pending.Clear();await Apply(mover,c=>c with{X=123});Check.Equal(0,pending.Count);
            await Apply(mover,c=>c with{Area=0});Check.True(pending.Any(batch=>batch.Ops.Contains((ushort)2)));pending.Clear();
            await Apply(mover,c=>c with{X=124});var beforeReselect=pending[0].Guard;
            var account=mover.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            await mover.Session.SubmitAsync(new Change(account with{Epoch=account.Epoch+1}));Check.True(!beforeReselect());
            pending.Clear();await Apply(mover,c=>c with{X=125});pending.Clear();
            mover.Session.Cancel();await module.ClosedAsync(mover,default);
            Check.True(pending.Count>0&&pending.All(batch=>batch.Ops.SequenceEqual(new ushort[]{6})));
            var leave=pending[0].Guard;Check.True(leave());pending.Clear();
            peers.Remove(mover);var replacement=await Join(1,19,0);await Apply(replacement,c=>c with{X=126});
            Check.True(!leave(),"Old disconnect cannot delete the reconnected character");
        }
        finally {foreach(var session in sessions)await session.DisposeAsync();}
    }
}
