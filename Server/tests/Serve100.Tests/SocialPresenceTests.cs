using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SocialPresenceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ordinary town movement indexes the visible scene and fences queued moves area returns reselect and disconnect",OrdinaryMovementIndex);
        yield return("Prey and Siroco keep independent movement indexes when either channel gains a connection",RaidChannelMovement);
        yield return("Prey movement visits only the moving actor's viewers in a busy scene",PreyMovement);
        yield return("Prey projection retries a declined batch and a stale guard on the next movement",PreyRetries);
        yield return("Prey lobby projects actual peers and isolates the waiting room",()=>RaidLobby(50,LocalChannelKind.Prey,59));
        yield return("Siroco lobby projects actual peers and isolates the waiting room",()=>RaidLobby(67,LocalChannelKind.Siroco,83));
        yield return("Ozma lobby projects peers and isolates the waiting room",()=>RaidLobby(76,LocalChannelKind.Ozma,98));
        yield return("Ozma guide lobby projects channel 78 and isolates the waiting room",()=>RaidLobby(78,LocalChannelKind.OzmaGuide,98));
        yield return("Siroco guide lobby projects channel 68 and isolates the waiting room",()=>RaidLobby(68,LocalChannelKind.SirocoGuide,83));
        yield return("Raid teammate leaving room appends Mode0 and Mode1 after N6 without N23 while non-teammate sends only N6",RaidTeammateRoomLeavePreservesCache);
        yield return("Social presence writes peer actors once and uses native position and leave notices",Projection);
        yield return("Expert stall peer notices fence stale opens and synchronize late visitors updates and closure",ExpertStalls);
        yield return("Expert stall real TCP presence uses a separate projection with the party world active",ExpertStallTransport);
        yield return("Social presence real TCP writes position, first and idle-final outfits and disconnect removal",Transport);
        yield return("Actor refresh compares public fields for non-movement and removes the actor on rapid area changes",PeerChanges);
        yield return("Actor refresh first and final outfits reach self and nearby peer, reselect cancels pending",BurstAppearance);
        yield return("Seria private rooms isolate actor movement and outfit refresh then restore outdoor visibility",PrivateRooms);
    }
    private static async Task RaidLobby(int channelId,LocalChannelKind kind,byte town)
    {
        await using var first=new GameSession(8,new Executor(1));
        await using var second=new GameSession(8,new Executor(2));
        foreach(var session in new[]{first,second})await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var pending=new List<Pending>();
        RouteContext Context(GameSession session)
        {
            RouteContext? ctx=null;
            ctx=new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channelId,TrySendProjection=(frames,guard,sent)=>{pending.Add(new(ctx!,frames,guard,sent));return true;}};
            return ctx;
        }
        var a=Context(first);var b=Context(second);
        var service=new LocalSocialPresenceModule(includeOrdinaryTown:false);
        async Task Place(GameSession owner,ushort area,ushort x,Guid raidId=default)
        {
            var channel=new LocalChannelState(kind,true,new(town,area,x,220,5)){SelectionGeneration=1};
            var uid=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            bool guide=kind is LocalChannelKind.SirocoGuide or LocalChannelKind.OzmaGuide;
            var raid=new LocalRaidState(owner.Id,1,uid,1,raidId,1,LocalRaidLobbyRules.Type(kind),
                guide?LocalRaidMode.Guide:LocalRaidMode.Normal,LocalRaidPhase.Recruiting,[],0,guide?uid:(ushort)1,
                guide?[uid]:[1,2],new string('A',64)){ChannelType=(byte)channelId};
            await owner.SubmitAsync(new PlaceRaid(channel,raid));
        }
        List<WirePacket> Drain(RouteContext receiver)
        {
            var packets=new List<WirePacket>();
            foreach(var intent in pending.Where(item=>item.Recipient==receiver&&item.Guard()).ToArray())
            {packets.AddRange(intent.Frames.Select(Decode));intent.Sent();pending.Remove(intent);}
            return packets;
        }
        await Place(first,1,500);await Place(second,1,660);
        service.RefreshAll([a,b]);
        foreach(var (receiver,uid,x) in new[]{(a,(ushort)2,(ushort)660),(b,(ushort)1,(ushort)500)})
        {
            var packets=Drain(receiver);
            Check.True(packets.Any(p=>p.Opcode==2),"Missing nearby raid character");
            Check.Bytes(LocalEntryPackets.Area(uid,town,1,x,220,5,1),packets.Single(p=>p.Opcode==23).Body);
        }
        await Place(first,1,501);service.RefreshAll([a,b]);
        Check.Bytes(LocalEntryPackets.Position(1,501,220,5),Drain(b).Single().Body);
        await Place(first,2,501);service.RefreshAll([a,b]);
        Check.Bytes(LocalSocialPresencePackets.Remove(1),Drain(b).Single().Body);
        // The same private map coordinates alone do not establish shared raid membership.
        var shared=Guid.NewGuid();
        await Place(first,2,501,shared);await Place(second,2,660,Guid.NewGuid());
        service.RefreshAll([a,b]);Check.Equal(0,Drain(a).Count);Check.Equal(0,Drain(b).Count);
        if(kind is LocalChannelKind.SirocoGuide or LocalChannelKind.OzmaGuide)return; // Each guide run has a single participant.
        await Place(second,2,660,shared);service.RefreshAll([a,b]);
        Check.True(Drain(a).Any(p=>p.Opcode==23));Check.True(Drain(b).Any(p=>p.Opcode==23));
        await Place(second,2,660,Guid.NewGuid());service.RefreshAll([a,b]);
        Check.Bytes(LocalSocialPresencePackets.Remove(2),Drain(a).Single().Body);
        Check.Bytes(LocalSocialPresencePackets.Remove(1),Drain(b).Single().Body);
    }
    private static async Task RaidTeammateRoomLeavePreservesCache()
    {
        await using var first=new GameSession(8,new Executor(1));
        await using var second=new GameSession(8,new Executor(2));
        await using var outsider=new GameSession(8,new Executor(3));
        foreach(var session in new[]{first,second,outsider})await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var pending=new List<Pending>();
        RouteContext Context(GameSession session)
        {
            RouteContext? ctx=null;
            ctx=new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=76,NativeChannelInformation=true,TrySendProjection=(frames,guard,sent)=>{pending.Add(new(ctx!,frames,guard,sent));return true;}};
            return ctx;
        }
        var a=Context(first);var b=Context(second);var c=Context(outsider);
        var service=new LocalSocialPresenceModule(includeOrdinaryTown:false);
        var sharedRaid=Guid.NewGuid();
        async Task Place(GameSession owner,ushort area,ushort x,Guid raidId,ImmutableArray<ushort> members)
        {
            var channel=new LocalChannelState(LocalChannelKind.Ozma,true,new(98,area,x,220,5)){SelectionGeneration=1};
            var uid=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            var raid=new LocalRaidState(owner.Id,1,uid,1,raidId,1,7,LocalRaidMode.Normal,
                raidId==Guid.Empty?LocalRaidPhase.None:LocalRaidPhase.Recruiting,[],0,1,members,new string('A',64)){ChannelType=76};
            await owner.SubmitAsync(new PlaceRaid(channel,raid));
        }
        List<WirePacket> Drain(RouteContext receiver)
        {
            var packets=new List<WirePacket>();
            foreach(var intent in pending.Where(item=>item.Recipient==receiver&&item.Guard()).ToArray())
            {packets.AddRange(intent.Frames.Select(Decode));intent.Sent();pending.Remove(intent);}
            return packets;
        }
        await Place(first,1,500,sharedRaid,[1,2]);
        await Place(second,1,660,sharedRaid,[1,2]);
        await Place(outsider,1,720,Guid.Empty,[]);
        service.RefreshAll([a,b,c]);
        Drain(a);Drain(b);Drain(c);

        // Teammate 1 enters waiting room (area 2): teammate 2 gets N6 + Mode0 + TownMode1 (no N23/N22), outsider gets only N6.
        await Place(first,2,501,sharedRaid,[1,2]);
        service.RefreshAll([a,b,c]);
        var forTeammate=Drain(b);
        Check.Equal(3,forTeammate.Count);
        Check.Equal((ushort)6,forTeammate[0].Opcode);Check.Bytes(LocalSocialPresencePackets.Remove(1),forTeammate[0].Body);
        Check.Equal((ushort)2,forTeammate[1].Opcode);Check.Equal((byte)0,forTeammate[1].Body[0]);
        Check.Equal((ushort)2,forTeammate[2].Opcode);Check.Equal((byte)1,forTeammate[2].Body[0]);
        var forOutsider=Drain(c);
        Check.Equal(1,forOutsider.Count);
        Check.Equal((ushort)6,forOutsider[0].Opcode);Check.Bytes(LocalSocialPresencePackets.Remove(1),forOutsider[0].Body);
    }
    private sealed class RaidPeers : IAsyncDisposable
    {
        public readonly LocalSocialPresenceModule Presence=new(includeOrdinaryTown:false);
        public readonly List<RouteContext> Online=[];
        public readonly List<Pending> Pending=[];
        public int Enumerations;
        public GameSession? RejectOnce;

        public async Task<RouteContext> Join(ushort id,Guid raid,int channelId=50)
        {
            var session=new GameSession(8,new Executor(id));
            RouteContext? peer=null;
            peer=new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {
                ChannelId=channelId,OnlinePeers=()=>{Enumerations++;return Online;},
                TrySendProjection=(frames,guard,sent)=>
                {
                    if(RejectOnce==session){RejectOnce=null;return false;}
                    Pending.Add(new(peer!,frames,guard,sent));return true;
                }
            };
            Online.Add(peer);Presence.ConnectionOpened(channelId);
            await session.SubmitAsync(new ObserveFrameCommand("Boot"));
            await Place(peer,raid,100);return peer;
        }
        public static async Task Place(RouteContext peer,Guid raidId,ushort x)
        {
            var session=peer.Session;
            var uid=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            var kind=peer.ChannelId switch {50=>LocalChannelKind.Prey,67=>LocalChannelKind.Siroco,68=>LocalChannelKind.SirocoGuide,
                76=>LocalChannelKind.Ozma,78=>LocalChannelKind.OzmaGuide,
                _=>throw new ArgumentOutOfRangeException(nameof(peer))};
            byte town=kind switch {LocalChannelKind.Prey=>59,LocalChannelKind.Ozma or LocalChannelKind.OzmaGuide=>98,_=>83};
            bool guide=kind is LocalChannelKind.SirocoGuide or LocalChannelKind.OzmaGuide;
            var channel=new LocalChannelState(kind,true,new(town,guide||kind==LocalChannelKind.Ozma?(ushort)1:(ushort)2,x,220,5)){SelectionGeneration=1};
            var raid=new LocalRaidState(session.Id,1,uid,1,raidId,1,LocalRaidLobbyRules.Type(kind),
                guide?LocalRaidMode.Guide:LocalRaidMode.Normal,LocalRaidPhase.Recruiting,
                [],0,uid,[uid],new string('A',64)){ChannelType=(byte)peer.ChannelId};
            await session.SubmitAsync(new PlaceRaid(channel,raid));
        }
        public void Drain()
        {
            foreach(var intent in Pending){Check.True(intent.Guard());intent.Sent();}
            Pending.Clear();
        }
        public async ValueTask DisposeAsync()
        {
            foreach(var peer in Online)await peer.Session.DisposeAsync();
        }
    }

    private static async Task RaidChannelMovement()
    {
        await using var peers=new RaidPeers();
        var raid=Guid.NewGuid();
        var prey=await peers.Join(1,raid);var preyViewer=await peers.Join(2,raid);
        var siroco=await peers.Join(1,raid,67);var sirocoViewer=await peers.Join(2,raid,67);
        var guide=await peers.Join(1,raid,68);var guideViewer=await peers.Join(2,raid,68);
        peers.Presence.Refresh(prey);peers.Presence.Refresh(siroco);peers.Presence.Refresh(guide);
        Check.Equal(6,peers.Pending.Count);peers.Drain();
        var ozma=await peers.Join(1,raid,76);var ozmaViewer=await peers.Join(2,raid,76);
        var ozmaGuide=await peers.Join(1,raid,78);var ozmaGuideViewer=await peers.Join(2,raid,78);
        peers.Presence.Refresh(ozma);peers.Presence.Refresh(ozmaGuide);
        Check.Equal(4,peers.Pending.Count);peers.Drain();
        await RaidPeers.Place(ozma,raid,201);peers.Presence.Refresh(ozma,movement:true);
        Check.Equal(ozmaViewer,peers.Pending.Single().Recipient);peers.Drain();
        await RaidPeers.Place(ozmaGuide,raid,201);peers.Presence.Refresh(ozmaGuide,movement:true);
        Check.Equal(ozmaGuideViewer,peers.Pending.Single().Recipient);peers.Drain();
        peers.Enumerations=0;
        var newcomer=await peers.Join(3,raid,67);
        await RaidPeers.Place(prey,raid,201);peers.Presence.Refresh(prey,movement:true);
        Check.Equal(0,peers.Enumerations);
        Check.Equal(preyViewer,peers.Pending.Single().Recipient);peers.Drain();

        await RaidPeers.Place(guide,raid,183);peers.Presence.Refresh(guide,movement:true);
        Check.Equal(0,peers.Enumerations);Check.Equal(guideViewer,peers.Pending.Single().Recipient);peers.Drain();
        await RaidPeers.Place(siroco,raid,220);peers.Presence.Refresh(siroco,movement:true);
        Check.Equal(1,peers.Enumerations);
        Check.True(peers.Pending.Any(batch=>batch.Recipient==newcomer&&Decode(batch.Frames[^1]).Opcode==23));
        Check.True(peers.Pending.All(batch=>batch.Recipient.ChannelId==67));peers.Drain();
        await RaidPeers.Place(siroco,raid,221);peers.Presence.Refresh(siroco,movement:true);
        Check.Equal(1,peers.Enumerations);
        Check.True(peers.Pending.Select(batch=>batch.Recipient).ToHashSet().SetEquals([sirocoViewer,newcomer]));
        Check.True(peers.Pending.All(batch=>Decode(batch.Frames.Single()).Opcode==22));peers.Drain();
    }

    private static async Task PreyMovement()
    {
        await using var peers=new RaidPeers();
        var raid=Guid.NewGuid();var other=Guid.NewGuid();
        const int nearby=12;
        for(ushort id=1;id<=nearby+6;id++)await peers.Join(id,id<=nearby?raid:other);
        var mover=peers.Online[0];var remote=peers.Online[^1];
        int fullChecks=peers.Presence.Refresh(mover,movement:false);
        Check.Equal(nearby*(nearby-1)+6*5,fullChecks);
        Check.Equal(fullChecks,peers.Pending.Count);
        Check.True(peers.Pending.All(batch=>batch.Frames.Select(frame=>Decode(frame).Opcode).SequenceEqual(new ushort[]{2,2,23})));
        Check.True(peers.Pending.All(batch=>Decode(batch.Frames[0]).Body[0]==0&&Decode(batch.Frames[1]).Body[0]==1));
        peers.Drain();peers.Enumerations=0;
        await RaidPeers.Place(mover,raid,150);
        int pairChecks=peers.Presence.Refresh(mover,movement:true);
        Check.Equal(nearby-1,pairChecks);
        Check.Equal(nearby-1,peers.Pending.Count);
        Check.True(peers.Pending.Select(batch=>batch.Recipient).ToHashSet().SetEquals(peers.Online.Skip(1).Take(nearby-1)));
        foreach(var intent in peers.Pending)
        {
            var move=Decode(intent.Frames.Single());Check.Equal((ushort)22,move.Opcode);
            Check.Bytes(LocalEntryPackets.Position(1,150,220,5),move.Body);
        }
        Check.Equal(0,peers.Enumerations);
        peers.Drain();

        // A raid delivery can relocate a different owner without a packet from that connection.
        await RaidPeers.Place(remote,raid,400);
        await RaidPeers.Place(mover,raid,160);
        peers.Presence.Refresh(mover,movement:true);
        Check.True(peers.Pending.Any(batch=>batch.Recipient==mover&&Decode(batch.Frames[^1]).Opcode==23));
        Check.True(peers.Pending.Any(batch=>batch.Recipient==peers.Online[nearby]&&Decode(batch.Frames.Single()).Opcode==6));
        peers.Drain();
        remote.Session.Cancel();
        peers.Presence.Refresh(remote);
        Check.Equal(nearby,peers.Pending.Count);
        Check.True(peers.Pending.All(batch=>Decode(batch.Frames.Single()).Opcode==6));peers.Drain();
    }
    private static async Task PreyRetries()
    {
        await using var peers=new RaidPeers();var raid=Guid.NewGuid();
        var a=await peers.Join(1,raid);var b=await peers.Join(2,raid);var c=await peers.Join(3,raid);
        peers.RejectOnce=b.Session;
        peers.Presence.Refresh(a);peers.Drain();
        await RaidPeers.Place(c,raid,101);
        peers.Presence.Refresh(c,movement:true);
        Check.True(peers.Pending.Any(batch=>batch.Recipient==b&&Decode(batch.Frames[^1]).Opcode==23
            &&Decode(batch.Frames[^1]).Body.AsSpan(0,2).SequenceEqual(new byte[]{1,0})),"Declined actor must be retried");
        peers.Drain();

        await RaidPeers.Place(a,raid,200);peers.Presence.Refresh(a,movement:true);
        var dropped=peers.Pending.Single(batch=>batch.Recipient==b);
        peers.Pending.Remove(dropped);peers.Drain();
        await RaidPeers.Place(a,raid,201);Check.True(!dropped.Guard());
        await RaidPeers.Place(a,raid,200);
        await RaidPeers.Place(c,raid,102);peers.Presence.Refresh(c,movement:true);
        var retry=peers.Pending.Single(batch=>batch.Recipient==b&&Decode(batch.Frames[^1]).Opcode==23);
        Check.Bytes(LocalEntryPackets.Area(1,59,2,200,220,5,1),Decode(retry.Frames[^1]).Body);
        Check.True(!dropped.Guard());peers.Drain();
    }
    private sealed record PlaceRaid(LocalChannelState Channel,LocalRaidState Raid):SessionCommand;
    private sealed record Change(LocalAccountSnapshot Account) : SessionCommand;
    private static async Task PrivateRooms()
    {
        await using var first=new GameSession(8,new Executor(1));await using var second=new GameSession(8,new Executor(2));
        await using var world=new LocalPartyWorld(2);
        await first.SubmitAsync(new ObserveFrameCommand("Boot"));await second.SubmitAsync(new ObserveFrameCommand("Boot"));
        async Task Area(GameSession session,ushort area)
        {
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var c=account.Selected! with {Area=area};
            await session.SubmitAsync(new Change(account with {Selected=c,Characters=[c]}));
        }
        await Area(first,1);await Area(second,1);
        var sentFirst=new List<WirePacket>();var sentSecond=new List<WirePacket>();
        RouteContext? a=null,b=null;
        RouteContext Context(GameSession session,List<WirePacket> sent,Func<RouteContext[]> peers)=>new(session,
            (raw,_)=>{sent.Add(Decode(raw));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
        {OnlinePeers=peers,TrySendBatch=(frames,guard)=>{if(!guard())return false;sent.AddRange(frames.Select(Decode));return true;}};
        a=Context(first,sentFirst,()=>[b!]);b=Context(second,sentSecond,()=>[a!]);
        var module=new LocalPartyModule(world);
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,35,1,false,[],[]);
        async Task Apply(RouteContext source,Func<LocalCharacter,LocalCharacter> update)
            =>await module.HandleAsync(packet,new ApplyCharacter(update),source,default);
        await Apply(a,c=>c with {X=101});Check.Equal(0,sentSecond.Count);
        var refresh=new LocalTownAppearance(TimeProvider.System);
        await refresh.ChangedAsync(a,2,LocalEntryModule.View(first.Snapshot.Get<LocalAccountSnapshot>()!.Selected!),false,default);
        Check.Equal(1,sentFirst.Count);Check.Equal(0,sentSecond.Count);sentFirst.Clear();
        await Apply(a,c=>c with {Area=0});Check.Equal(0,sentFirst.Count);Check.Equal(0,sentSecond.Count);
        await Apply(b,c=>c with {Area=0});
        Check.True(sentFirst.Any(p=>p.Opcode==2));Check.True(sentSecond.Any(p=>p.Opcode==2));
        sentFirst.Clear();sentSecond.Clear();
        await Apply(a,c=>c with {Area=1});
        Check.Equal(0,sentFirst.Count);Check.True(sentSecond.Select(p=>p.Opcode).SequenceEqual(new ushort[]{23}));
        sentSecond.Clear();await Apply(b,c=>c with {X=102});Check.Equal(0,sentFirst.Count);
    }
    private sealed record ShopChange(bool Active,byte Job=3):SessionCommand;
    private sealed class Executor(ushort id,string? authenticatedAccount=null,bool deferTown=false) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is PlaceRaid raid)return ValueTask.FromResult(new CommandEffect("Place",new LocalSocialOutcome("Placed",[raid.Channel,raid.Raid])));
            if(command is ShopChange shopChange)
            {
                var owner=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var shopCharacter=owner.Selected!;
                var expert=new LocalExpertJobState(shopChange.Job,5,300,300,ImmutableHashSet<uint>.Empty);
                shopCharacter=shopCharacter with {Gameplay=shopCharacter.Gameplay with {ExpertJob=expert}};
                var state=new LocalExpertJobShopState(Guid.NewGuid(),owner.OwnerGuid,owner.Epoch,shopCharacter.Id,shopCharacter.Town,shopCharacter.Area,
                    expert.Job,50,shopCharacter.X,shopCharacter.Y,shopChange.Active){AnchorX=shopCharacter.X,AnchorY=shopCharacter.Y};
                return ValueTask.FromResult(new CommandEffect("Shop",new LocalSocialOutcome("Changed",
                    [owner with {Selected=shopCharacter,Characters=[shopCharacter]},state])));
            }
            if(command is Change change)return ValueTask.FromResult(new CommandEffect("Change",new LocalSocialOutcome("Changed",[change.Account])));
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            var stats=new LocalCharacterStats(keys.ToImmutableDictionary(k=>k,k=>k=="inventory_limit"?10000L:100L));
            var character=new LocalCharacter(id,0,"Present"+id,0,5,0,1,stats,38,0,100,100,0,0,new string('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}}};
            var account=new LocalAccountSnapshot(authenticatedAccount??"cloud:"+id,context.SessionId,1,
                deferTown&&command is not ObserveFrameCommand {Name:"TownReady"}?LocalEntryPhase.TownLoading:LocalEntryPhase.TownReady,[character],character);
            return ValueTask.FromResult(new CommandEffect("Boot",new LocalSocialOutcome("Boot",[account,new LocalChannelState(LocalChannelKind.Town,!deferTown)])));
        }
    }
    private sealed class ApplyCharacter(Func<LocalCharacter,LocalCharacter> apply):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext source,CancellationToken token)
        {
            var account=source.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var next=apply(account.Selected!);
            await source.Session.SubmitAsync(new Change(account with {Selected=next,Characters=[next]}),token);
            return new("Changed");
        }
    }
    private static async Task PeerChanges()
    {
        await using var owner=new GameSession(8,new Executor(1));await using var observer=new GameSession(8,new Executor(2));
        await using var world=new LocalPartyWorld(2);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));await observer.SubmitAsync(new ObserveFrameCommand("Boot"));
        var batches=new List<(WirePacket[] Packets,Func<bool> Guard)>();
        var peer=new RouteContext(observer,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {TrySendBatch=(frames,guard)=>{batches.Add((frames.Select(Decode).ToArray(),guard));return true;}};
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>[peer]};
        var module=new LocalPartyModule(world);
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,120,1,false,[],[]);
        async Task Apply(Func<LocalCharacter,LocalCharacter> change)=>await module.HandleAsync(packet,new ApplyCharacter(change),context,default);
        await Apply(c=>c with {Revision=c.Revision+1,Stats=new(c.Stats.Values.ToImmutableSortedDictionary().ToImmutableDictionary())});
        Check.Equal(0,batches.Count);
        await Apply(c=>c with {Name="Renamed"});
        Check.Equal((byte)0,batches.Single().Packets.Single().Body[0]);batches.Clear();
        await Apply(c=>c with {Stats=new(c.Stats.Values.SetItem("strength",301L))});
        Check.Equal((byte)1,batches.Single().Packets.Single().Body[0]);batches.Clear();
        await Apply(c=>c with {Area=1});await Apply(c=>c with {Area=2});
        Check.Equal((ushort)23,batches.Single().Packets.Single().Opcode);Check.True(batches.Single().Guard());
        await Apply(c=>c with {Area=0});Check.True(!batches[0].Guard());
        Check.True(batches[1].Packets.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{2,2,23}));
    }
    private sealed record Pending(RouteContext Recipient,IReadOnlyList<byte[]> Frames,Func<bool> Guard,Action Sent);
    private sealed class AppearanceClock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Milliseconds;
    }
    private static async Task BurstAppearance()
    {
        await using var owner=new GameSession(8,new Executor(1));
        await using var observer=new GameSession(8,new Executor(2));
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));await observer.SubmitAsync(new ObserveFrameCommand("Boot"));
        var clock=new AppearanceClock();var refresh=new LocalTownAppearance(clock);
        var self=new List<WirePacket>();var nearby=new List<WirePacket>();
        var other=new RouteContext(observer,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {TrySendBatch=(frames,guard)=>{Check.True(guard());nearby.AddRange(frames.Select(Decode));return true;}};
        var source=new RouteContext(owner,(raw,_)=>{self.Add(Decode(raw));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
        {OnlinePeers=()=>[other],TrySendBatch=(frames,guard)=>{Check.True(guard());self.AddRange(frames.Select(Decode));return true;}};
        async Task Wear(ushort sequence,uint template)
        {
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var before=account.Selected!;
            var character=before with {Weapon=new(Guid.NewGuid(),template,50,10,10,1,1,before.StoredResourceHash)};
            await owner.SubmitAsync(new Change(account with {Selected=character,Characters=[character]}));
            await refresh.ChangedAsync(source,sequence,LocalEntryModule.View(character),false,default);
            refresh.MoveCompleted();
        }
        await Wear(1,1001);
        var prior=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var identical=prior with {Weapon=prior.Weapon! with {InstanceId=Guid.NewGuid(),QualitySeed=10}};
        await LocalTownAppearance.SendMoveAsync(source,new(7,0,9,1001,1,3,12,1001,0,uint.MaxValue,0,0),
            prior,LocalEntryModule.View(identical),false,default);
        Check.Equal(1,self.Count);Check.Equal(1,nearby.Count);
        clock.Milliseconds=75;await Wear(2,1002);
        clock.Milliseconds=125;await Wear(3,1003);
        clock.Milliseconds=375;Check.Equal(TimeSpan.FromMilliseconds(50),refresh.Remaining!.Value);
        Check.Equal(1,self.Count);Check.Equal(1,nearby.Count);
        clock.Milliseconds=425;refresh.Flush(source);
        Check.True(self.Select(p=>p.Sequence).SequenceEqual(new ushort[]{1,3}));
        Check.True(nearby.All(p=>p.Sequence==0));Check.Equal(2,nearby.Count);
        foreach(var frames in new[]{self,nearby})
            Check.True(frames.Select(p=>LocalEntryTests.WalkActor(p.Body,0).Wear[12]).SequenceEqual(new uint[]{1001,1003}));
        clock.Milliseconds=1000;await Wear(4,1004);
        clock.Milliseconds=1020;await Wear(5,1005);
        var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        await owner.SubmitAsync(new Change(current with {Epoch=current.Epoch+1}));
        refresh.CheckScene(source);refresh.Flush(source);
        Check.Equal(3,self.Count);Check.Equal(3,nearby.Count);
        // A different-area observer cannot see the next outfit even with a live socket.
        var remote=observer.Snapshot.Get<LocalAccountSnapshot>()!;
        var away=remote.Selected! with {Area=1};
        await observer.SubmitAsync(new Change(remote with {Selected=away,Characters=[away]}));
        await Wear(6,1006);Check.Equal(4,self.Count);Check.Equal(3,nearby.Count);
        clock.Milliseconds=1030;refresh.BeginMove();
        clock.Milliseconds=1500;await Wear(7,1007);
        Check.Equal(4,self.Count);Check.Equal(TimeSpan.FromMilliseconds(300),refresh.Remaining!.Value);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var crossed=account.Selected! with {Area=2};
        await owner.SubmitAsync(new Change(account with {Selected=crossed,Characters=[crossed]}));
        refresh.CheckScene(source);refresh.Flush(source);
        Check.Equal(5,self.Count);Check.Equal(1007u,LocalEntryTests.WalkActor(self[^1].Body,0).Wear[12]);Check.Equal(3,nearby.Count);
    }
    private static async Task Projection()
    {
        await using var first=new GameSession(8,new Executor(1));await using var second=new GameSession(8,new Executor(2));
        await first.SubmitAsync(new ObserveFrameCommand("Boot"));await second.SubmitAsync(new ObserveFrameCommand("Boot"));
        var pending=new List<Pending>();RouteContext[] peers=[];
        RouteContext Context(GameSession session)
        {
            RouteContext? context=null;
            context=new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {OnlinePeers=()=>peers,TrySendProjection=(frames,guard,sent)=>{pending.Add(new(context!,frames,guard,sent));return true;}};
            return context;
        }
        var left=Context(first);var right=Context(second);peers=[left,right];var service=new LocalSocialPresenceModule();
        service.Refresh(left);Check.Equal(2,pending.Count);
        foreach(var item in pending){Check.True(item.Guard());Check.Equal((ushort)2,Decode(item.Frames[0]).Opcode);item.Sent();}
        pending.Clear();service.Refresh(left);Check.Equal(0,pending.Count);
        async Task Move(ushort x,ushort area)
        {
            var account=first.Snapshot.Get<LocalAccountSnapshot>()!;var character=account.Selected! with {X=x,Area=area};
            await first.SubmitAsync(new Change(account with {Selected=character,Characters=[character]}));
        }
        await Move(200,0);service.Refresh(left);Check.Equal(1,pending.Count);var motion=pending.Single();
        Check.Equal(second,motion.Recipient.Session);Check.Equal((ushort)22,Decode(motion.Frames.Single()).Opcode);
        // A queued old motion must be skipped if the peer leaves before it is written.
        await Move(200,1);service.Refresh(left);Check.True(!motion.Guard());
        var removed=pending.Last(item=>item.Recipient.Session==second);
        Check.Equal((ushort)6,Decode(removed.Frames[0]).Opcode);Check.Bytes([1,0],Decode(removed.Frames[0]).Body);
        foreach(var item in pending.Where(item=>item.Guard()).ToArray())item.Sent();
        pending.Clear();service.Refresh(left);Check.Equal(0,pending.Count);
        await Move(300,0);service.Refresh(left);Check.Equal(2,pending.Count);
        foreach(var item in pending){Check.Equal((ushort)2,Decode(item.Frames[0]).Opcode);Check.True(item.Guard());item.Sent();}
    }
    private static LocalExpertJobShopModule TestShops()=>new(null!,new ExpertJobOperationTests.Catalog(3),null!,null!,null!);

    private static async Task ExpertStalls()
    {
        foreach(byte job in new byte[]{3,1})await One(job);
        static async Task One(byte job)
        {
        await using var seller=new GameSession(8,new Executor(1));await using var buyer=new GameSession(8,new Executor(2));
        await using var late=new GameSession(8,new Executor(3));
        foreach(var session in new[]{seller,buyer,late})await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var pending=new List<Pending>();
        RouteContext Context(GameSession session)
        {
            RouteContext? peer=null;
            peer=new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                {TrySendProjection=(frames,guard,sent)=>{pending.Add(new(peer!,frames,guard,sent));return true;}};
            return peer;
        }
        var owner=Context(seller);var receiver=Context(buyer);var lateReceiver=Context(late);
        var projection=new LocalExpertJobShopProjection(TestShops());
        RouteContext[] peers=[owner,receiver];
        void Refresh()=>projection.RefreshAll(()=>peers);
        Pending Take(GameSession who,params ushort[] opcodes)
        {
            var item=pending.Single(row=>row.Recipient.Session==who);
            Check.True(item.Frames.Select(frame=>Decode(frame).Opcode).SequenceEqual(opcodes));
            pending.Remove(item);return item;
        }
        static void Sent(Pending item){Check.True(item.Guard());item.Sent();}
        await seller.SubmitAsync(new ShopChange(true,job));Refresh();
        var stale=Take(buyer,525);
        Check.Equal(job==3?(byte)1:(byte)5,Decode(stale.Frames.Single()).Body[7]);
        await seller.SubmitAsync(new ShopChange(false,job));Refresh();
        Check.True(!stale.Guard());Sent(Take(buyer,526));
        await seller.SubmitAsync(new ShopChange(true,job));Refresh();Sent(Take(buyer,525));
        peers=[owner,receiver,lateReceiver];Refresh();Sent(Take(late,525));
        var account=seller.Snapshot.Get<LocalAccountSnapshot>()!;var character=account.Selected!;
        var leveled=character with {Gameplay=character.Gameplay with {ExpertJob=job==3
            ?character.Gameplay.ExpertJob! with {MachineLevel=2}:character.Gameplay.ExpertJob! with {Level=6}}};
        await seller.SubmitAsync(new Change(account with {Selected=leveled,Characters=[leveled]}));Refresh();
        var update=Take(buyer,531);Check.Equal(job==3?(byte)2:(byte)6,Decode(update.Frames.Single()).Body[7]);
        Sent(update);Sent(Take(late,531));
        Refresh();Check.Equal(0,pending.Count);
        var moved=leveled with {Area=1};
        await seller.SubmitAsync(new Change(account with {Selected=moved,Characters=[moved]}));Refresh();
        Sent(Take(buyer,526));Sent(Take(late,526));
        Check.Equal(0,pending.Count);
        }
    }

    private sealed class StallRoute:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command=packet.Opcode==120?new ObserveFrameCommand("TownReady"):new ShopChange(packet.Opcode==590);
            await context.Session.SubmitAsync(command,token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,[1]),token);
            return new("ExpertStallTest");
        }
    }

    private static async Task ExpertStallTransport()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));var token=deadline.Token;
        int next=0;var handler=new StallRoute();
        var routes=new ushort[]{120,590,592}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler));
        await using var parties=new LocalPartyWorld(4);
        await using var server=new TcpServer(new(){GamePort=0,ChannelPort=0,MaximumConnections=4,SendQueueCapacity=32},
            RouteRegistry.Foundation(routes,false),new Sink(),NullLogger.Instance,
            ()=>new GameSession(8,new Executor(checked((ushort)Interlocked.Increment(ref next)),LocalAccountSnapshot.LocalAccount,deferTown:true)),new Lifecycle(),
            partyWorld:parties,socialTownPresence:true,expertShops:TestShops());
        await server.StartAsync(token);
        using var seller=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var buyer=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await seller.ConnectAsync(IPAddress.Loopback,server.GamePort,token);await ReadUntil(seller,1);
            await Send(seller,120,1);await ReadUntil(seller,120);
            await Send(seller,590,2);await ReadUntil(seller,590);
            await buyer.ConnectAsync(IPAddress.Loopback,server.GamePort,token);await ReadUntil(buyer,1);
            await Send(buyer,120,1);await ReadUntil(buyer,120);
            var opened=await ReadUntil(buyer,525);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(opened.Body.AsSpan(1)));
            seller.Dispose();
            var closed=await ReadUntil(buyer,526);Check.Bytes([1,0],closed.Body);
        }
        finally{seller.Dispose();buyer.Dispose();await server.StopAsync();}
        Check.Equal(0,server.ActiveConnections);

        async Task Send(Socket socket,ushort opcode,ushort sequence)
        {
            byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,[]);
            int at=0;
            while(at<frame.Length)
            {
                int sent=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None,token);
                if(sent==0)throw new EndOfStreamException();
                at+=sent;
            }
        }
        async Task<WirePacket> ReadUntil(Socket socket,ushort opcode)
        {
            while(true)
            {
                byte[] prefix=new byte[16];await Exact(prefix);
                int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));
                if(length is <16 or >1048576)throw new InvalidDataException("Stall frame length is invalid");
                byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));
                var packet=Decode(frame);
                if(packet.Opcode==opcode)return packet;
            }
            async Task Exact(Memory<byte> bytes)
            {
                int at=0;
                while(at<bytes.Length)
                {
                    int count=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);
                    if(count==0)throw new EndOfStreamException();
                    at+=count;
                }
            }
        }
    }

    private static WirePacket Decode(byte[] bytes)=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
    private sealed class Sink : IDiagnosticSink
    {public ValueTask RecordAsync(FrameTrace trace,CancellationToken token)=>ValueTask.CompletedTask;}
    private sealed class Lifecycle : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new ObserveFrameCommand("Boot"),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,[1]),token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==8)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,8,packet.Sequence,[1]),token);
            else if(packet.Opcode==19)
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var selected=account.Selected!;
                uint template=BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(3));
                var character=selected with {Weapon=new(Guid.NewGuid(),template,50,10,10,1,1,selected.StoredResourceHash)};
                await context.Session.SubmitAsync(new Change(account with {Selected=character,Characters=[character]}),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,[1]),token);
                await LocalTownAppearance.SendAsync(context,packet.Sequence,LocalEntryModule.View(character),false,token);
            }
            else
            {
                var position=LocalEntryPackets.ReadPositionRequest(packet.Body);var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var character=account.Selected! with {X=position.X,Y=position.Y};
                await context.Session.SubmitAsync(new Change(account with {Selected=character,Characters=[character]}),token);
            }
            return new("Observed");
        }
    }
    private static async Task Transport()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));var token=deadline.Token;
        int next=0;
        var routes=new ushort[]{8,19,35}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler()));
        await using var server=new TcpServer(new(){GamePort=0,ChannelPort=0,MaximumConnections=4,SendQueueCapacity=16},
            RouteRegistry.Foundation(routes,false),new Sink(),NullLogger.Instance,
            ()=>new GameSession(8,new Executor(checked((ushort)Interlocked.Increment(ref next)),LocalAccountSnapshot.LocalAccount)),new Lifecycle(),socialTownPresence:true);
        await server.StartAsync(token);
        using var first=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var second=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await first.ConnectAsync(IPAddress.Loopback,server.GamePort,token);Check.Equal((ushort)1,(await Read(first)).Opcode);
            await second.ConnectAsync(IPAddress.Loopback,server.GamePort,token);Check.Equal((ushort)1,(await Read(second)).Opcode);
            await Send(first,35,new PacketWriter().U16(100).U16(100).U8(5).U16(100).Bytes());
            Check.Equal((ushort)2,(await Read(first)).Opcode);Check.Equal((ushort)22,(await Read(first)).Opcode);
            Check.Equal((ushort)2,(await Read(second)).Opcode);Check.Equal((ushort)22,(await Read(second)).Opcode);
            // FIFO ping replies prove each preceding presence batch completed its send callback.
            await Send(first,8,[]);Check.Equal((ushort)8,(await Read(first)).Opcode);
            await Send(second,8,[]);Check.Equal((ushort)8,(await Read(second)).Opcode);
            await Send(first,35,new PacketWriter().U16(200).U16(100).U8(5).U16(100).Bytes());
            var move=await Read(second);Check.Equal((ushort)22,move.Opcode);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(move.Body));
            Check.Equal((ushort)200,BinaryPrimitives.ReadUInt16LittleEndian(move.Body.AsSpan(2)));
            // Queue three moves before reading any replies. Neither socket sends
            // another request until the idle dispatcher's final outfit arrives.
            for(ushort seq=10;seq<=12;seq++)
            {
                var body=new PacketWriter().U8(0).U16(9).U32((uint)(1000+seq)).U32(1)
                    .U8(3).U16(12).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
                await Send(first,19,body,seq);
            }
            Check.Equal((ushort)19,(await Read(first)).Opcode);
            await Outfit(first,10,1010);await Outfit(second,0,1010);
            Check.Equal((ushort)11,(await Read(first)).Sequence);Check.Equal((ushort)12,(await Read(first)).Sequence);
            await Outfit(first,12,1012);await Outfit(second,0,1012);
            first.Dispose();var removed=await Read(second);Check.Equal((ushort)6,removed.Opcode);Check.Bytes([1,0],removed.Body);
        }
        finally {first.Dispose();second.Dispose();await server.StopAsync();}
        Check.Equal(0,server.ActiveConnections);Check.Equal(4,server.AvailableConnectionSlots);
        async Task Outfit(Socket socket,ushort sequence,uint template)
        {
            var packet=await Read(socket);
            Check.Equal((ushort)2,packet.Opcode);Check.Equal(sequence,packet.Sequence);
            Check.Equal(template,LocalEntryTests.WalkActor(packet.Body,0).Wear[12]);
        }
        async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence=1)
        {
            byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;
            while(at<frame.Length){int sent=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None,token);if(sent==0)throw new EndOfStreamException();at+=sent;}
        }
        async Task<WirePacket> Read(Socket socket)
        {
            byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));
            if(length is <16 or >1048576)throw new InvalidDataException("Presence frame length is invalid");
            byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));return Decode(frame);
            async Task Exact(Memory<byte> bytes)
            {int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(n==0)throw new EndOfStreamException();at+=n;}}
        }
    }
}
