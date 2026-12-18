using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    private static async Task PickupProjection()
    {
        await using var session=new GameSession(16,new FoundationExecutor());
        var character=new LocalCharacter(1,0,"Pickup",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),
            125,0,100,200,5,0,new('A',64));
        var account=new LocalAccountSnapshot("local",session.Id,1,LocalEntryPhase.Selected,[character],character);
        var frames=new List<WirePacket>();int wireBytes=0;
        var context=new RouteContext(session,(raw,_)=>{
            wireBytes+=raw.Length;frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        const uint key=404U<<16;
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,key);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,43,3,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        foreach(var reward in Rules().Generate(Domain,1,_=>0))
        {
            var grant=LocalWeiyangGroundRewards.ToGrant(reward);
            byte location=LocalWeiyangAssetRules.Inventory(grant.Template);
            var existing=Enumerable.Range(0,80).Select(i=>new LocalItemAsset(Guid.NewGuid(),grant.Template,1,location,
                (ushort)i,grant.Attributes,grant.Raw119,grant.Detail)).ToImmutableArray();
            var row=existing[^1];
            var assets=new LocalAssetsSnapshot(session.Id,1,1,1,[]){Items=existing};
            var receipt=new LocalAssetGrantResult(row.InstanceId,row.Template.TemplateId,location,row.Slot,1);
            var drop=new LocalDungeonGroundDrop(key,2,0,404,1,"test",reward){SceneSlot=1};
            var accepted=new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Accepted,account,assets,
                LocalDungeonState.Empty,drop,receipt){GrantedRows=[receipt]};
            await Send(accepted);
            Console.WriteLine($"Weiyang pickup projection list={location} occupied=80 frames={frames.Count} wireBytes={wireBytes}");
            Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,43),(0,39),(0,14)}));
            byte[] delta=frames[^1].Body;
            Check.Equal(location,delta[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
            Check.Equal(row.Slot,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3)));
            Check.Equal(156,delta.Length);

            var first=existing[0];
            var firstReceipt=new LocalAssetGrantResult(first.InstanceId,first.Template.TemplateId,location,first.Slot,1);
            await Send(accepted with {GrantedRows=[receipt,firstReceipt]});
            delta=frames.Single(f=>f.Opcode==14).Body;
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
            Check.Equal(first.Slot,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3)));
            Check.Equal(row.Slot,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(156)));

            // If a grant identity cannot be matched, use the current complete container.
            await Send(accepted with {GrantedRows=[receipt with {InstanceId=Guid.NewGuid()}]});
            Check.Equal((ushort)80,BinaryPrimitives.ReadUInt16LittleEndian(frames.Single(f=>f.Opcode==13&&f.Body[0]==location).Body.AsSpan(1)));

            // A replay after sale must project the live inventory, even when it is now empty.
            var empty=assets with {Items=[]};
            await Send(accepted with {Result=LocalDungeonPickupStatus.Replay,Assets=empty});
            Check.True(frames.All(f=>f.Opcode!=39));
            Check.Bytes([location,0,0],frames.Single(f=>f.Opcode==13&&f.Body[0]==location).Body);

            async Task Send(LocalDungeonPickupOutcome result)
            {
                frames.Clear();wireBytes=0;
                await LocalDungeonDropsModule.ProjectPickupAsync(request,context,result,CancellationToken.None);
            }
        }
    }
}
