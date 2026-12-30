using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Real TcpServer/GameSession/PacketCodec; synthetic committed outcomes isolate
// Host dispatch and projection. Game/Storage tests own transaction verification.
internal static class WeiyangHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang real TCP native op1 removes preview without consuming the compass",Preview);
        yield return("Weiyang real TCP native op2 confirms entry before ACK1926 N28 N29 without ACK16",()=>Entry(false));
        yield return("Weiyang real TCP trial entry projects frozen encounter counts and preserves ticket fusion power",()=>Entry(true));
        yield return("Weiyang real TCP craft projects material and complete result before native result-slot ACK",Craft);
        yield return("Weiyang compass craft dispatches both native requests and projects the committed result before ACK",CompassDispatch);
        yield return("Weiyang real TCP rollback and malformed requests preserve ordinary routes",Refusals);
        yield return("Weiyang frozen ground recipes project native153 without allocating inventory identity",GroundRows);
        yield return("Weiyang real TCP pickup projects committed47 and48 assets and replay clears an absent result",GroundPickup);
        yield return("Weiyang complete empty gameplay snapshots clear both dedicated native containers",EmptyContainers);
        yield return("Weiyang compass box TCP result uses granted count and refreshes complete153 account inventory",CompassBoxResult);
        yield return("Weiyang actor synchronization binds committed worn jade after inventory and retains it across stat-only revisions",WornActor);
        yield return("Weiyang real TCP jade move rebinds actor only after ACK and authoritative inventory",MoveActor);
    }
    private static async Task WornActor()
    {
        await using var f=await Network.Create(actor:true);
        foreach(byte operation in new byte[]{0,1,2})
        {
            ushort sequence=(ushort)(90+operation);await f.Send(1781,[operation],sequence);
            AssertWorn((await f.Read(0,2,sequence)).Body);
        }
        await f.Barrier(93);
        await using var fresh=await Network.Create(actor:true);
        await fresh.Send(1781,[3],94);
        foreach(ushort opcode in new ushort[]{13,14,53,413,13,13,13})await fresh.Read(0,opcode,94);
        AssertWorn((await fresh.Read(0,2,94)).Body);await fresh.Barrier(95);
    }
    private static async Task MoveActor()
    {
        await using var f=await Network.Create(assets:true);
        f.Executor.Respond=(command,context)=>
        {
            var move=((LocalAssetsMoveCommand)command).Move;
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var source=before.Items.Single(row=>row.Location==47&&row.Slot==move.SourceSlot);
            var next=before with {Revision=before.Revision+1,Items=before.Items.Replace(source,source with {Slot=move.DestinationSlot})};
            var proposed=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next);
            return new LocalAssetsOutcome(LocalAssetsStatus.Moved,proposed,next,new(47,move.SourceSlot,1,47,move.DestinationSlot),true,true);
        };
        foreach(bool wear in new[]{true,false})
        {
            var request=new byte[28];request[0]=47;BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(1),wear?(ushort)0:(ushort)200);
            U32(request,3,400410171);U32(request,7,1);request[11]=47;
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(12),wear?(ushort)200:(ushort)0);U32(request,22,uint.MaxValue);
            ushort sequence=wear?(ushort)96:(ushort)97;await f.Send(19,request,sequence);
            Check.Equal((byte)1,(await f.Read(1,19,sequence)).Body[0]);
            Check.Equal((byte)47,(await f.Read(0,13,sequence)).Body[0]);
            var actor=(await f.Read(0,2,sequence)).Body;
            if(wear)AssertWorn(actor);else Check.Equal((byte)0,actor[133]);
        }
        await f.Barrier(98);
    }
    private static void AssertWorn(byte[] actor)
    {
        Check.Equal((byte)1,actor[0]);Check.Equal((byte)1,actor[133]);Check.Equal((byte)200,actor[134]);
        Check.Equal(400410171U,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(135)));
        Check.Bytes([6,0,0,0,226,0,0,0,0,0,0,0,0,0,0,0],actor[139..155]);
    }
    private static async Task CompassBoxResult()
    {
        foreach(uint box in new uint[]{490015913,490016662})
        foreach(bool detailed in new[]{true,false})
        {
            await using var f=await Network.Create(commerce:true);
            f.Executor.Respond=(command,context)=>
            {
                Check.True(command is LocalCashPackageOpenCommand {Slot:65,RandomRequest:true,RequestOpcode:160});
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var compass=f.Executor.Compass;
                return new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,account,assets,
                    [new(compass.InstanceId,compass.Template.TemplateId,48,compass.Slot,1)])
                    {OpenedBoxTemplate=box,GiftRewardAttachTypes=ImmutableDictionary<uint,byte>.Empty.Add(compass.Template.TemplateId,5),
                        GiftRewards=detailed?[new(compass.Template.TemplateId,1,compass.Template){AttachType=5}]:[]};
            };
            await f.Send(160,[65,0,1,0,0,0],60);
            var reply=new PacketReader((await f.Read(1,160,60)).Body);
            Check.Equal((byte)1,reply.U8());Check.Equal((byte)0,reply.U8());
            Check.Equal(box,reply.U32());Check.Equal((ushort)65,reply.U16());
            Check.Equal(1U,reply.U32());Check.Equal(0U,reply.U32());Check.Equal((ushort)1,reply.U16());
            Check.Equal(490015175U,reply.U32());Check.Equal(1U,reply.U32());
            Check.Equal((byte)0,reply.U8());Check.Equal((byte)5,reply.U8());reply.End();
            Check.Equal((byte)0,(await f.Read(0,13,60)).Body[0]);
            var inventory=(await f.Read(0,13,60)).Body;
            AssertRow(inventory,48,3,490015175,153);
            Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(inventory.AsSpan(9)));
            Check.Bytes([1,2,3,4,5,6,7,8],inventory.AsSpan(131,8).ToArray());
            Check.Equal((byte)21,inventory[140]);
            await f.Barrier(61);
        }
    }
    private static Task GroundRows()
    {
        foreach(bool compass in new[]{false,true})
        {
            var drop=Ground(compass);var wire=LocalDungeonDropsModule.Wire(drop);
            Check.True(!wire.NativeItemRaw.IsDefault,"Ground projection omitted the native153 core");
            Check.Equal(153,wire.NativeItemRaw.Length);Check.Equal(compass,wire.IsStackable);
            Check.Equal(drop.SceneSlot,BinaryPrimitives.ReadUInt16LittleEndian(wire.NativeItemRaw.AsSpan()));
            Check.Equal(drop.Reward.Template!.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(wire.NativeItemRaw.AsSpan()[2..]));
            Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(wire.NativeItemRaw.AsSpan()[6..]));
            Check.Equal(compass?(byte)0:(byte)1,wire.Binding);
            if(compass){Check.Bytes([1,2,3,4,5,6,7,8],wire.NativeItemRaw.AsSpan(128,8).ToArray());Check.Equal((byte)21,wire.NativeItemRaw[137]);}
            else Check.Bytes([6,0,0,0,226,0,0,0],wire.NativeItemRaw.AsSpan(128,8).ToArray());
            Check.Equal(169,LocalDungeonDropPackets.DeathNotice(402,[wire],1).Length);
        }
        return Task.CompletedTask;
    }
    private static Task EmptyContainers()
    {
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var packets=LocalAssetsModule.GameplayPackets(assets);
        Check.Bytes([47,0,0],packets.Single(p=>p.Opcode==13&&p.Body[0]==47).Body);
        Check.Bytes([48,0,0],packets.Single(p=>p.Opcode==13&&p.Body[0]==48).Body);
        return Task.CompletedTask;
    }
    private static async Task GroundPickup()
    {
        foreach(bool compass in new[]{false,true})
        {
            await using var f=await Network.Create(pickup:true);var drop=Ground(compass);var grant=LocalWeiyangGroundRewards.ToGrant(drop.Reward);
            var result=new LocalItemAsset(Guid.NewGuid(),grant.Template,1,compass?(byte)48:(byte)47,7,grant.Attributes,grant.Raw119,[]);
            var granted=new LocalAssetGrantResult(result.InstanceId,result.Template.TemplateId,result.Location,result.Slot,1);
            f.Executor.Respond=(_,context)=>
            {
                var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var old=context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var assets=old with {Items=[Material(10),result]};
                var pickup=new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Accepted,a,assets,
                    LocalDungeonState.Empty,drop,granted,Apply:true){GrantedRows=[granted]};
                return new LocalDungeonPickupBatchOutcome([pickup],a,assets,pickup.Run,Apply:true);
            };
            byte[] body=new byte[20];U32(body,0,drop.ObjectKey);await f.Send(43,body,50);
            Check.Bytes([1],(await f.Read(1,43,50)).Body);var picked=await f.Read(0,39,50);
            Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(picked.Body.AsSpan(16)));
            var delta=await f.Read(0,14,50);AssertRow(delta.Body,result.Location,7,result.Template.TemplateId,153);
            if(compass)Check.Bytes([1,2,3,4,5,6,7,8],delta.Body[131..139]);else Check.Bytes([6,0,0,0,226,0,0,0],delta.Body[131..139]);
            await f.Barrier(51);
            // A result moved or consumed since the original commit is absent
            // from this current replacement; never resurrect its old UID/row.
            f.Executor.Respond=(_,context)=>
            {
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=context.Snapshot.Get<LocalAssetsSnapshot>()! with {Items=[Material(10)]};
                var pickup=new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Replay,account,assets,
                    LocalDungeonState.Empty,drop,granted){GrantedRows=[granted]};
                return new LocalDungeonPickupBatchOutcome([pickup],account,assets,pickup.Run);
            };
            await f.Send(43,body,50);Check.Bytes([1],(await f.Read(1,43,50)).Body);
            Check.Bytes([0,0,0],(await f.Read(0,14,50)).Body);Check.Bytes([result.Location,0,0],(await f.Read(0,13,50)).Body);
            Check.Equal((byte)0,(await f.Read(0,13,50)).Body[0]);await f.Barrier(52);
        }
    }
    private static LocalDungeonGroundDrop Ground(bool compass)
    {
        var template=compass?new LocalItemTemplate(490015175,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,400000187)}:Odd(0).Template;
        var source=new LocalWeiyangDungeonSource("synthetic.etc",new('A',64));
        var selection=new LocalWeiyangDropPlan(LocalWeiyangSampling.Policy,new('B',64),1,"common",1,source,[],
            [new(0,"group",0,0,template.TemplateId,100000)],[],"");
        selection=selection with {Hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(selection)))};
        string generation=compass?JsonSerializer.Serialize(new LocalWeiyangCompassPlan(LocalWeiyangSampling.Policy,template.TemplateId,
            new(1,2,3,4,5,6,7,8,NormalMonsterCount:21),new('B',64),source,source,[])):
            JsonSerializer.Serialize(new LocalWeiyangOddPlan(template.TemplateId,new(new(6,-30,0),null,null,null),"seal",[],
                LocalWeiyangSampling.Policy,[],LocalWeiyangOddOperation.Generate,1,false,[],[]));
        var domain=new LocalWeiyangGroundDomain(Guid.NewGuid(),400000187,0,1,new('C',64),0,0,1001,402,"common");
        var reward=new LocalDungeonDropReward(0,template,compass?0U:1U){Weiyang=new(domain,JsonSerializer.Serialize(selection),0,generation)};
        return new(0x01920001,0,0,402,1,"synthetic",reward){SceneSlot=3};
    }
    private static async Task Preview()
    {
        await using var f=await Network.Create(revival:true);
        f.Executor.Respond=(command,context)=>
        {
            var d=(LocalWeiyangDungeonCommand)command;var a=context.Snapshot.Get<LocalAccountSnapshot>()!;
            return new LocalWeiyangDungeonOutcome(d.Operation==0?LocalWeiyangDungeonStatus.Previewed:LocalWeiyangDungeonStatus.Cancelled,
                a,context.Snapshot.Get<LocalAssetsSnapshot>(),LocalDungeonState.Empty,f.Executor.Compass);
        };
        byte[] request=Dungeon(0,3);await f.Send(1782,request,10);
        var rows=await f.Read(0,14,10);AssertRow(rows.Body,48,3,490015175,153);
        Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(rows.Body.AsSpan(9)));
        var preview=await f.Read(0,1927,10);Check.Equal(154,preview.Body.Length);Check.Equal((byte)0,preview.Body[0]);
        Check.Bytes([1,2,3,4,5,6,7,8],preview.Body[129..137]);Check.Equal((byte)21,preview.Body[138]);
        Check.Bytes([1,0,0,0,0,0,3,0,0,0],(await f.Read(1,1782,10)).Body);
        Check.Bytes(request,((LocalWeiyangDungeonCommand)f.Executor.Commands.Single()).Body.ToArray());
        // C1B772 BA9181 -> BA9720 -> B880A9 writes op1 for removing the selected compass.
        await f.Send(1782,Dungeon(1,3),11);Check.Bytes([1],(await f.Read(0,1927,11)).Body);
        Check.Bytes([1,0,0,0,0,1,255,255,255,255],(await f.Read(1,1782,11)).Body);await f.Barrier(12);
        Check.True(f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Contains(f.Executor.Compass));
    }
    private static async Task Entry(bool trial)
    {
        await using var f=await Network.Create();
        byte common=trial?(byte)0:(byte)21,followers=trial?(byte)0:(byte)2;
        f.Executor.Respond=(command,context)=>
        {
            var a=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var compass=f.Executor.Compass with {Attributes=f.Executor.Compass.Attributes with
                {WeiyangCompass=f.Executor.Compass.Attributes.WeiyangCompass! with {Native10=12}}};
            var run=Run(a,compass,common,followers);return new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Admitted,
                a,assets with {Items=assets.Items.Remove(f.Executor.Compass)},run,f.Executor.Compass,true){ActorSpace=new(context.SessionId)};
        };
        // C1B772 enter button -> confirmation callback BA9310 -> B87E90 writes op2.
        await f.Send(1782,Dungeon(2,3),20);
        var delta=await f.Read(0,14,20);AssertRow(delta.Body,48,3,uint.MaxValue,153);
        Check.Bytes([1,0,0,0,0,2,255,255,255,255],(await f.Read(1,1782,20)).Body);
        await f.Read(0,27,20);
        Check.Bytes([1,2,3,4,5,6,7,8,common,followers,1,0,0,0,12,0,0,0],(await f.Read(0,1926,20)).Body);
        foreach(ushort opcode in new ushort[]{5,2,2,28,29,36,2,120})await f.Read(0,opcode,20);
        await f.Barrier(21);Check.True(f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Loading);
        // A replay acknowledges the committed run without another scene or monster snapshot.
        f.Executor.Respond=(_,context)=>new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Replayed,
            context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalAssetsSnapshot>(),context.Snapshot.Get<LocalDungeonState>()!);
        await f.Send(1782,Dungeon(2,3),20);Check.Bytes([1,0,0,0,0,2,255,255,255,255],(await f.Read(1,1782,20)).Body);await f.Barrier(22);
    }
    private static async Task Craft()
    {
        await using var f=await Network.Create();
        f.Executor.Respond=(command,context)=>
        {
            var c=(LocalWeiyangOddCraftCommand)command;var a=context.Snapshot.Get<LocalAccountSnapshot>()!;
            var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;var result=Odd(2,400410171);
            var next=before with {Gold=90,Items=[f.Executor.Compass,Material(7),result]};
            return new LocalWeiyangOddOutcome(a,next,c.Operation,2,Apply:true){BeforeAssets=before};
        };
        byte[] request=Compound();await f.Send(1783,request,30);
        var bag=await f.Read(0,14,30);Check.Bytes([0,2,0],bag.Body[..3]);
        Check.Equal(90U,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(9)));
        Check.Equal((ushort)65,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(156)));
        Check.Equal(7U,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(162)));
        var odd=await f.Read(0,14,30);Check.Bytes([47,3,0],odd.Body[..3]);
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(odd.Body.AsSpan(5)));
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(odd.Body.AsSpan(158)));
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(odd.Body.AsSpan(309)));
        Check.Equal(400410171U,BinaryPrimitives.ReadUInt32LittleEndian(odd.Body.AsSpan(311)));
        Check.Bytes([6,0,0,0,226,0,0,0],odd.Body[437..445]);
        Check.Bytes([1,0,0,0,0,2,0,0,0],(await f.Read(1,1783,30)).Body);
        var sent=(LocalWeiyangOddCraftCommand)f.Executor.Commands.Single();Check.Equal((byte)1,sent.Mode);
        Check.Equal(65,sent.MaterialSlot);Check.Bytes(request,sent.Body.ToArray());await f.Barrier(31);
        f.Executor.Respond=(command,context)=>new LocalWeiyangOddOutcome(context.Snapshot.Get<LocalAccountSnapshot>()!,
            context.Snapshot.Get<LocalAssetsSnapshot>(),LocalWeiyangOddOperation.Seal,2){BeforeAssets=context.Snapshot.Get<LocalAssetsSnapshot>()};
        byte[] seal=new byte[25];seal.AsSpan(0,13).Fill(0xC7);I32(seal,13,2);U32(seal,17,400410171);I32(seal,21,65);
        await f.Send(1784,seal,32);await f.Read(0,14,32);await f.Read(0,14,32);
        Check.Bytes([1,0,0,0,0,2,0,0,0],(await f.Read(1,1784,32)).Body);await f.Barrier(33);
    }
    private static async Task CompassDispatch()
    {
        await using var f=await Network.Create();
        foreach(ushort opcode in new ushort[]{1822,1823})
        {
            byte[] body=new byte[opcode==1822?45:25];
            int sourceCount=opcode==1822?4:1;
            for(int i=0;i<sourceCount;i++)
            {
                I32(body,13+8*i,3+i);
                U32(body,17+8*i,490015175);
            }
            if(opcode==1823)I32(body,21,0);
            f.Executor.Respond=(command,context)=>
            {
                var craft=(LocalWeiyangCompassCraftCommand)command;
                Check.Equal(opcode,craft.Opcode);Check.Bytes(body,craft.Body.ToArray());
                Check.Equal(opcode==1823?0:-1,craft.MaterialSlot);
                Check.Equal(sourceCount,craft.Sources.Length);
                for(int i=0;i<sourceCount;i++)Check.Equal(new LocalWeiyangCompassCraftSource(3+i,490015175),craft.Sources[i]);
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var compass=before.Items.Single(r=>r.Location==48);
                var changed=compass with {Attributes=compass.Attributes with {WeiyangCompass=compass.Attributes.WeiyangCompass! with {Native10=12}}};
                var items=before.Items.Replace(compass,changed);
                if(opcode==1823)items=items.Remove(items.Single(r=>r.Location==47&&r.Slot==0));
                return new LocalWeiyangCompassCraftOutcome(account,before with {Items=items},opcode,compass.Slot){BeforeAssets=before};
            };
            await f.Send(opcode,body,40);
            if(opcode==1823)
            {
                var removed=await f.Read(0,14,40);
                Check.Bytes([47,1,0,0,0,255,255,255,255],removed.Body[..9]);
            }
            var result=await f.Read(0,14,40);
            AssertRow(result.Body,48,3,490015175,153);
            Check.Equal((ushort)12,BinaryPrimitives.ReadUInt16LittleEndian(result.Body.AsSpan(141)));
            Check.Bytes([1,0,0,0,0,3,0,0,0],(await f.Read(1,opcode,40)).Body);
            await f.Barrier(41);
        }
        Check.Equal(2,f.Executor.Commands.Count);
    }
    private static async Task Refusals()
    {
        await using var f=await Network.Create();
        f.Executor.Respond=(_,context)=>new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.PersistenceFailure,
            context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalAssetsSnapshot>(),LocalDungeonState.Empty,Reason:"synthetic rollback");
        foreach(var (opcode,body) in new (ushort,byte[])[]{(1782,Dungeon(2,3)),(1783,new byte[33]),(1822,new byte[44]),(1823,new byte[24])})
        {
            await f.Send(opcode,body,40);Check.Bytes([0,0,0],(await f.Read(1,opcode,40)).Body);var notice=await f.Read(0,488,40);
            if(opcode==1782)Check.Bytes(LocalServerNoticePackets.Announcement("未央入场记录保存失败，请稍后重试。"),notice.Body);
            await f.Barrier(41);
        }
        Check.Equal(1,f.Executor.Commands.Count);Check.Equal(1,f.Server.ActiveConnections);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
    private static LocalItemAsset Odd(ushort slot,uint template=400410171)=>new(Guid.NewGuid(),
        new(template,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")},1,47,slot,
        new(1,0){WeiyangOdd=new(new(6,-30,0),null,null,null)},ImmutableArray.Create(new byte[119]),[]);
    private static LocalItemAsset Material(uint count)=>new(Guid.NewGuid(),new(9001,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64)),
        count,0,65,new(0,0),ImmutableArray.Create(new byte[119]),[]);
    private static LocalDungeonState Run(LocalAccountSnapshot a,LocalItemAsset compass,byte common,byte followers)
    {
        var room=new LocalDungeonRoom(0,0,1001,[new(2001,100,0)]);var definition=new LocalDungeonDefinition(400000187,100,0,0,0,room);
        var source=new LocalWeiyangDungeonSource("synthetic.dgn",new('A',64));
        var item=new LocalWeiyangCompassTemplate(490015175,definition.Id,1,0,1,[],source);
        var dungeon=new LocalWeiyangDungeonResource(definition.Id,"[miang devil palace]",100,100,0,1,1,1,null,null,true,[],
            ImmutableDictionary<string,int>.Empty.Add("common",common).Add("follower",followers),ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],source,new('A',64));
        var floor=new LocalWeiyangFloorResource(1,2,0,0,[],[item],[],source,source);
        var resources=new LocalWeiyangRunResources(new('A',64),item,floor,dungeon,[]);var runId=Guid.NewGuid();
        var plan=new LocalWeiyangRunPlan("synthetic",runId,123,resources,item,new(0,[]),definition,[],[],new('A',64));
        return new(a.OwnerGuid,a.Epoch,a.Selected!.Id,LocalDungeonPhase.Loading,246,[definition.Id],definition,123)
            {RunId=runId,Room=room,ActorFirst=402,WeiyangEntry=new(plan,compass,0,DateTimeOffset.UnixEpoch,"synthetic")};
    }
    private static byte[] Dungeon(byte op,int slot){var b=new byte[18];b.AsSpan(0,13).Fill(0xA5);b[13]=op;I32(b,14,slot);return b;}
    private static byte[] Compound(){var b=new byte[34];b.AsSpan(0,13).Fill(0xB6);b[13]=1;I32(b,14,0);U32(b,18,400410171);I32(b,22,1);U32(b,26,400410171);I32(b,30,65);return b;}
    private static void I32(byte[] b,int p,int v)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(p),v);
    private static void U32(byte[] b,int p,uint v)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(p),v);
    private static void AssertRow(byte[] b,byte list,ushort slot,uint template,int size)
    {Check.Equal(3+size,b.Length);Check.Bytes([list,1,0],b[..3]);Check.Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(3)));Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(5)));}
    private sealed record Boot:SessionCommand;
    private sealed record AdvanceStats:SessionCommand;
    private sealed record Bootstrap(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"Boot";}
    private sealed class Executor:ICommandExecutor
    {
        public bool WornBootstrap;
        public LocalItemAsset Compass=null!;public ConcurrentQueue<SessionCommand> Commands {get;}=new();
        public Func<SessionCommand,CommandContext,IModuleOutcome> Respond=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Boot)
            {
                var stats=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance",
                    "dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed",
                    "attack_speed","cast_speed","hit_recovery","jump_power","weight"}.ToImmutableDictionary(key=>key,_=>1L);
                var c=new LocalCharacter(1,0,"未央",0,100,0,0,new(stats),125,0,500,330,0,0,new('A',64));
                var a=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.TownReady,[c],c);
                Compass=new(Guid.NewGuid(),new(490015175,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                    {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,400000187)},1,48,3,
                    new(0,0){WeiyangCompass=new(1,2,3,4,5,6,7,8,NormalMonsterCount:21)},ImmutableArray.Create(new byte[119]),[]);
                var assets=new LocalAssetsSnapshot(a.OwnerGuid,1,1,0,[]){Gold=100,Items=[Compass,Odd(WornBootstrap?(ushort)200:(ushort)0),Odd(1),Material(10)]};
                return ValueTask.FromResult(new CommandEffect("Boot",new Bootstrap([a,assets,new LocalChannelState(LocalChannelKind.Town,true),LocalDungeonState.Empty,new LocalDungeonActorSpace(context.SessionId)])));
            }
            if(command is AdvanceStats)
            {
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var selected=account.Selected! with {Revision=account.Selected!.Revision+1};
                return ValueTask.FromResult(new CommandEffect("StatsOnly",new Bootstrap([account with {Selected=selected,Characters=[selected]}])));
            }
            Commands.Enqueue(command);return ValueTask.FromResult(new CommandEffect("SyntheticCommittedOutcome",Respond(command,context)));
        }
    }
    private sealed class Lifecycle(Channel<GameSession> ready):IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new Boot(),token);await ready.Writer.WriteAsync(context.Session,token);}
        public ValueTask ClosedAsync(TransportKind transport,GameSession owner)=>ValueTask.CompletedTask;
    }
    private sealed class Echo:IFrameHandler
    {public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t){await c.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,120,p.Sequence,[42]),t);return new("Echo");}}
    private sealed class ActorProbe:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body[0]==1)await context.Session.SubmitAsync(new AdvanceStats(),token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            if(packet.Body[0]==3)
                await LocalAssetsModule.ProjectGameplayAsync(context,packet.Sequence,account,context.Session.Snapshot.Get<LocalAssetsSnapshot>()!,token);
            else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                LocalActorProjection.Mode1(context,LocalEntryModule.View(account.Selected!),packet.Body[0]==2)),token);
            return new("ActorProbe");
        }
    }
    private sealed class Network:IAsyncDisposable
    {
        public Executor Executor=new();public MemorySink Sink=new();public TcpServer Server=null!;public GameSession Owner=null!;private Socket socket=null!;
        private readonly CancellationTokenSource deadline=new(TimeSpan.FromSeconds(20));
        public static async Task<Network> Create(bool pickup=false,bool revival=false,bool commerce=false,bool actor=false,bool assets=false)
        {
            var f=new Network();var ready=Channel.CreateBounded<GameSession>(1);
            f.Executor.WornBootstrap=actor;
            IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes=LocalWeiyangModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Echo())]);
            if(commerce)routes=routes.Concat(LocalCommerceModule.Routes());
            if(pickup)routes=LocalDungeonDropsModule.Routes(routes);
            if(assets)routes=LocalAssetsModule.Routes(routes);
            if(actor)routes=routes.Concat([new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1781),new ActorProbe())]);
            if(revival)
            {
                // Match Program's actual wrapping order. A second inner wait
                // on this same non-reentrant session gate must fail promptly.
                routes=LocalRevivalModule.Routes(routes);
                f.deadline.CancelAfter(TimeSpan.FromSeconds(5));
            }
            f.Server=new(new(){ChannelPort=0,GamePort=0,MaximumConnections=1,ReceiveQueueCapacity=4,SendQueueCapacity=8},
                new RouteRegistry(routes),
                f.Sink,NullLogger.Instance,()=>new GameSession(8,f.Executor),new Lifecycle(ready),nativePartyNotices:true);
            try{await f.Server.StartAsync();f.socket=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);await f.socket.ConnectAsync(IPAddress.Loopback,f.Server.GamePort,f.deadline.Token);f.Owner=await ready.Reader.ReadAsync(f.deadline.Token);return f;}
            catch{await f.DisposeAsync();throw;}
        }
        public async Task Send(ushort op,byte[] body,ushort seq)
        {var b=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,seq,body);int at=0;while(at<b.Length)at+=await socket.SendAsync(b.AsMemory(at),SocketFlags.None,deadline.Token);}
        public async Task<WirePacket> Read(byte cls,ushort op,ushort seq)
        {
            var h=new byte[16];
            try{await Exact(h);}
            catch(EndOfStreamException error)
            {var failed=Sink.Traces.LastOrDefault(t=>t.Exception is not null);throw new InvalidOperationException($"Connection closed before{cls}/{op}: {failed?.Detail}",error);}
            int length=BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(3));Check.True(length>=16&&length<=WireRules.MaximumFrameBytes);
            var raw=new byte[length];h.CopyTo(raw,0);await Exact(raw.AsMemory(16));var p=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal(cls,p.Class);Check.Equal(op,p.Opcode);Check.Equal(seq,p.Sequence);return p;
        }
        private async Task Exact(Memory<byte> b){int at=0;while(at<b.Length){int n=await socket.ReceiveAsync(b[at..],SocketFlags.None,deadline.Token);if(n==0)throw new EndOfStreamException();at+=n;}}
        public async Task Barrier(ushort seq){await Send(120,[],seq);Check.Bytes([42],(await Read(1,120,seq)).Body);}
        public async ValueTask DisposeAsync(){socket?.Dispose();if(Server is not null)await Server.DisposeAsync();deadline.Dispose();if(Owner is not null)Check.True(Owner.Completion.IsCompleted);}
    }
}
