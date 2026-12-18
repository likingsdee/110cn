using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NativeApcPotionTests
{
    private static async Task PartyRefusal()
    {
        const uint doll=2600029;
        var template=PotionTests.Template(doll);
        var catalog=new LocalPvfPotionCatalog(actor=>actor==5405);
        Check.True(catalog.Prepare(template,CraftedText));
        await using var f=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2,decorate:(store,inner)=>
            new LocalPartyDungeonGuardExecutor(new LocalPotionExecutor(store,catalog,inner,()=>1_000_000,true)));
        var player=f.Players[1];var account=player.Account;
        var stock=LocalAssetsRules.PlanGrant(account,f.Store.Accounts[account.Account].Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        stock=LocalItemRules.WithItems(stock,LocalItemRules.All(stock).Select(item=>item with {InstanceId=Guid.NewGuid()}));
        f.Store.Accounts[account.Account]=new(account,stock);await player.Publish(stock);
        Check.True((await f.Enter()).Accepted);await f.Load();
        account=player.Account;stock=f.Store.Accounts[account.Account].Assets;
        var source=LocalItemRules.All(stock).Single();
        var use=new LocalPotionUseRequest(source.Slot,0,1234,doll,0);
        byte[] body=new PacketWriter(15).U16(use.Slot).U8(use.List).U32(use.NativeReference).U32(use.TemplateId).U32(0).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,44,500,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();var peers=new List<WirePacket>();
        var context=new RouteContext(player.Session,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=1,NativeRequestIsNew=true};
        var peer=new RouteContext(f.Leader.Session,(bytes,_)=>
            {peers.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=1};
        context=context with {OnlinePeers=()=>[context,peer]};
        var canonical=f.Coordinator.For(f.Leader)!.Run;
        var runs=f.Players.Select(p=>p.Session.Snapshot.Get<LocalDungeonState>()).ToArray();int commits=f.Store.Commits;
        await using var host=new LocalPartyDungeonHost(f.World,f.Coordinator);
        Check.True(await host.HandleAsync(packet,context,default) is null);
        var handler=LocalPotionModule.Routes().Single().Value;
        var result=await handler.HandleAsync(packet,context,default);
        Check.Equal("LocalPotionRejected",result.Outcome);
        Check.Equal(commits,f.Store.Commits);Check.True(LocalItemRules.SameAssets(stock,f.Store.Accounts[account.Account].Assets));
        Check.True(ReferenceEquals(canonical,f.Coordinator.For(f.Leader)!.Run));
        for(int i=0;i<runs.Length;i++)Check.True(ReferenceEquals(runs[i],f.Players[i].Session.Snapshot.Get<LocalDungeonState>()));
        Check.True(player.Account.Selected!.Gameplay.PotionCooldowns.IsEmpty);Check.Equal(0,peers.Count);
        Check.Bytes(LocalPotionPackets.Rejected(use),frames[0].Body);Check.Equal((ushort)500,frames[0].Sequence);
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,44),(0,488)}),
            "A supported crafted doll needs its exact personal refusal after the native failed callback");
        Check.Bytes(LocalServerNoticePackets.Announcement("组队副本暂不支持使用该人偶，道具未消耗。"),frames[1].Body);
        frames.Clear();
        await handler.HandleAsync(packet,context with {NativeRequestIsNew=false},default);
        Check.True(frames.All(frame=>frame.Opcode!=488));Check.Equal(0,peers.Count);
        Check.True(LocalItemRules.SameAssets(stock,f.Store.Accounts[account.Account].Assets));
        frames.Clear();
        byte[] otherBody=new PacketWriter(15).U16(use.Slot).U8(0).U32(use.NativeReference).U32(8008).U32(0).Bytes();
        var other=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,44,501,otherBody),
            TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(other,context,default);
        Check.True(frames.All(frame=>frame.Opcode!=488));Check.Equal(0,peers.Count);
        Check.True(LocalItemRules.SameAssets(stock,f.Store.Accounts[account.Account].Assets));
    }
}
