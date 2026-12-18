using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneEquipmentTests
{
    internal static LocalSpecialAsset Stone(ushort slot=80,uint id=10605201,byte camp=1,uint skill=9)
    {
        var template=new LocalSpecialTemplate(id,LocalSpecialItemKind.RuneStone,320,0,95,1,Hash)
            {RuneStone=new(0,2,0,camp,skill)};
        var raw=new byte[153];raw[147]=0xA5;
        return new(Guid.NewGuid(),template,46,slot,new(1,0),raw.ToImmutableArray()){RuneStone=new(Guid.NewGuid())};
    }
    private static LocalGameplayProfile SocketPlan(LocalAccountSnapshot account,LocalRuneSocketCommand command)
    {
        var profile=account.Selected!.Gameplay;return LocalRuneStoneRules.Plan(account,profile,LocalRuneStoneRules.Request(profile,command)).Next;
    }
    private static Task RuneStoneMoves()
    {
        var talismans=Enumerable.Range(0,3).Select(n=>Item(id:(uint)(100400002+n),skill:(uint)(9+n)) with {Location=3,Slot=(ushort)(34+n)}).ToArray();
        var stone=Stone(camp:5);
        foreach(ushort socket in Enumerable.Range(320,9).Select(n=>(ushort)n))
        {
            var account=Account(talismans.Append(stone).ToArray());
            var next=SocketPlan(account,new LocalRuneEquipCommand(1,socket,stone.Slot,stone.Template.TemplateId));
            SameAt(stone,next.SpecialAssets.Items.Single(x=>x.InstanceId==stone.InstanceId),46,socket);
            // Socket camp mismatch is allowed, and rune skill need not match its talisman.
            account=account with {Selected=account.Selected! with {Gameplay=next}};
            var removed=SocketPlan(account,new LocalRuneUnequipCommand(2,socket));
            SameAt(stone,removed.SpecialAssets.Items.Single(x=>x.InstanceId==stone.InstanceId),46,80);
        }
        var old=Stone(320,10605202,3,72);var replacement=Stone(80,10605203,4,72);
        var swapped=SocketPlan(Account(talismans.Append(old).Append(replacement).ToArray()),new LocalRuneEquipCommand(3,320,80,replacement.Template.TemplateId));
        SameAt(old,swapped.SpecialAssets.Items.Single(x=>x.InstanceId==old.InstanceId),46,80);
        SameAt(replacement,swapped.SpecialAssets.Items.Single(x=>x.InstanceId==replacement.InstanceId),46,320);
        var moveSocket=SocketPlan(Account(talismans.Append(old).ToArray()),new LocalRuneEquipCommand(4,323,320,old.Template.TemplateId));
        SameAt(old,moveSocket.SpecialAssets.Items.Single(x=>x.InstanceId==old.InstanceId),46,323);
        // Older saves can have an occupied socket without its talisman.
        var without=Account(old);LocalSpecialAssetsRules.Validate(without.Selected!.Gameplay.SpecialAssets);
        var detached=SocketPlan(without,new LocalRuneUnequipCommand(5,320));SameAt(old,detached.SpecialAssets.Items.Single(),46,80);
        var source=Stone(80);var target=Stone(81,10605203,3);
        var bagAccount=Account(source,target);
        var reordered=LocalSpecialMoveRules.Plan(bagAccount,bagAccount.Selected!.Gameplay,
            new(6,46,80,source.Template.TemplateId,1,46,81,target.Template.TemplateId,1,uint.MaxValue,0,0)).Next;
        SameAt(source,reordered.SpecialAssets.Items.Single(x=>x.InstanceId==source.InstanceId),46,81);
        return Task.CompletedTask;
    }
    private static Task RemoveSocketedTalisman()
    {
        var worn=Item() with {Location=3,Slot=35};
        var other=Item(id:100400003,skill:10) with {Location=3,Slot=34};
        var neighbor=Stone(320);
        var stones=new[]{Stone(323),Stone(324,camp:2),Stone(325,camp:3)};
        var occupied=Stone(81);
        var replacement=Item(7,100400004,11);
        var account=Account([worn,other,neighbor,occupied,replacement,..stones]);
        var remove=new LocalAssetMove(1,3,35,worn.Template.TemplateId,1,46,0,0,0,uint.MaxValue,0,0);
        var reverse=new LocalAssetMove(2,46,ushort.MaxValue,0,0,3,35,worn.Template.TemplateId,1,uint.MaxValue,0,0);
        foreach(var request in new[]{remove,reverse,Equip(replacement,35,worn)})
        {
            var next=Plan(account,request).SpecialAssets.Items;
            Check.Equal(account.Selected!.Gameplay.SpecialAssets.Items.Length,next.Length);
            foreach(var (stone,slot) in stones.Zip(new ushort[]{80,82,83}))
                SameAt(stone,next.Single(r=>r.InstanceId==stone.InstanceId),46,slot);
            SameAt(neighbor,next.Single(r=>r.InstanceId==neighbor.InstanceId),46,320);
            SameAt(worn,next.Single(r=>r.InstanceId==worn.InstanceId),46,request.SourceTemplate==replacement.Template.TemplateId?(ushort)7:(ushort)0);
        }
        var almostFull=Enumerable.Range(80,238).Select(slot=>Stone((ushort)slot)).ToArray();
        var full=Account([worn,..stones,..almostFull]);
        Check.Throws<InvalidDataException>(()=>Plan(full,remove));
        var locked=Account(worn,stones[0],stones[1] with {Attributes=stones[1].Attributes with {Locked=true}});
        Check.Throws<InvalidDataException>(()=>Plan(locked,remove));
        var legacy=Account([other,neighbor,occupied,..stones]).Selected!.Gameplay;
        Check.True(LocalRuneAssetsRules.NeedsBagRepair(legacy));
        var recovered=LocalRuneAssetsRules.RepairBagLayout(legacy);
        foreach(var (stone,slot) in stones.Zip(new ushort[]{80,82,83}))
            SameAt(stone,recovered.SpecialAssets.Items.Single(r=>r.InstanceId==stone.InstanceId),46,slot);
        SameAt(neighbor,recovered.SpecialAssets.Items.Single(r=>r.InstanceId==neighbor.InstanceId),46,320);
        Check.True(ReferenceEquals(recovered,LocalRuneAssetsRules.RepairBagLayout(recovered)));
        var crowded=Account([..almostFull,..stones]).Selected!.Gameplay;
        Check.True(ReferenceEquals(crowded,LocalRuneAssetsRules.RepairBagLayout(crowded)));
        return Task.CompletedTask;
    }
    private static Task RuneStoneGuards()
    {
        var talisman=Item() with {Location=3,Slot=34};var stone=Stone();var request=new LocalRuneEquipCommand(1,320,stone.Slot,stone.Template.TemplateId);
        var account=Account(talisman,stone);
        foreach(var bad in new LocalRuneSocketCommand[]{request with {Socket=319},request with {Socket=329},request with {SourceSlot=329},
            request with {SourceSlot=320},request with {TemplateId=1},new LocalRuneUnequipCommand(2,320)})
            Check.Throws<InvalidDataException>(()=>SocketPlan(account,bad));
        Check.Throws<InvalidDataException>(()=>SocketPlan(Account(stone),request));
        foreach(var changed in new[]{stone with {Attributes=stone.Attributes with {Locked=true}},stone with {Attributes=stone.Attributes with {ExpiresAt=1}},
            stone with {Template=stone.Template with {RuneStone=stone.Template.RuneStone! with {Job=1},UsableJobs=2}},
            stone with {Template=stone.Template with {RuneStone=stone.Template.RuneStone! with {GrowTypes=4}}}})
            Check.Throws<InvalidDataException>(()=>SocketPlan(Account(talisman,changed),request));
        var tooLow=account.Selected! with {Level=94};Check.Throws<InvalidDataException>(()=>SocketPlan(account with {Selected=tooLow,Characters=[tooLow]},request));
        var duplicate=Stone(321,10605203);
        Check.Throws<InvalidDataException>(()=>SocketPlan(Account(talisman,stone,duplicate),request));
        _=SocketPlan(Account(talisman,stone,duplicate with {Slot=320}),request);
        var other=Item(id:100400003,skill:10) with {Location=3,Slot=35};
        _=SocketPlan(Account(talisman,other,stone,duplicate with {Slot=323}),request);
        var full=Enumerable.Range(80,240).Select(n=>Stone((ushort)n,(uint)(10610000+n))).Append(duplicate with {Slot=320}).ToArray();
        Check.Throws<InvalidDataException>(()=>SocketPlan(Account(full),new LocalRuneUnequipCommand(3,320)));
        Check.True(!LocalSpecialAssetsRules.FitsWornSlot(stone.Template,320));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(new([stone with {Location=3,Slot=320}])));
        var product=new LocalGiftSpecialProduct(stone.Template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
        var grant=LocalGiftSpecialRewards.Create(product,0,DateTimeOffset.UtcNow,123456);
        Check.Equal(1u,grant.Attributes.QualitySeed);Check.True(grant.RuneStone is {DetailId:var empty}&&empty==Guid.Empty);
        var saved=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]).MaterializeSpecialAssets(Guid.NewGuid,()=>throw new Exception("Rune must not allocate pet serial"));
        Check.True(LocalSpecialAssetsRules.DetailIdentity(saved.SpecialAssets.Items.Single())!=Guid.Empty);
        return Task.CompletedTask;
    }
    private static Task RuneStoneWire()
    {
        byte[] request=Convert.FromHexString("4001020091D1A100");var parsed=LocalRuneSocketPackets.ReadEquip(request);
        Check.Equal((ushort)320,parsed.Socket);Check.Equal((ushort)2,parsed.SourceSlot);Check.Equal(0x00A1D191u,parsed.TemplateId);
        Check.Equal((ushort)328,LocalRuneSocketPackets.ReadUnequip(Convert.FromHexString("4801")));
        Check.Bytes(Convert.FromHexString("01400100000000"),LocalRuneSocketPackets.Equipped(320));
        Check.Bytes(Convert.FromHexString("014801"),LocalRuneSocketPackets.Unequipped(328));Check.Bytes([0,0,0],LocalRuneSocketPackets.Rejected());
        foreach(int count in new[]{0,7,9})Check.Throws<ProtocolException>(()=>LocalRuneSocketPackets.ReadEquip(new byte[count]));
        foreach(int count in new[]{0,1,3})Check.Throws<ProtocolException>(()=>LocalRuneSocketPackets.ReadUnequip(new byte[count]));
        var stone=Stone(328);var wire=LocalRuneAssetsPackets.Bag([LocalSpecialAssetsModule.ItemView(stone)]);
        Check.Bytes([46,1,0],wire[..3]);Check.Bytes(Core(stone),wire[3..]);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(9)));
        Check.Throws<ProtocolException>(()=>LocalRuneAssetsPackets.Bag([LocalSpecialAssetsModule.ItemView(stone with {Slot=329})]));
        Check.Throws<ProtocolException>(()=>LocalRuneAssetsPackets.Bag([LocalSpecialAssetsModule.ItemView(Item() with {Slot=328})]));
        return Task.CompletedTask;
    }
    private sealed class GiftOnlyExecutor(LocalCommerceOutcome outcome):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("SyntheticRuneGift",outcome));
    }
    private static async Task RuneGiftProjection()
    {
        var stone=Stone();var account=Account(stone,Item() with {Location=3,Slot=34});var c=account.Selected!;
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,c.Id,c.Revision,[]);
        var outcome=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,account,assets){GiftSpecialGrants=[stone]};
        await using var owner=new GameSession(8,new GiftOnlyExecutor(outcome));var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,510,1,Convert.FromHexString("410000")),TransportKind.Game,PacketDirection.ClientToServer);
        await LocalCommerceModule.Routes().Single(x=>x.Key.Opcode==510).Value.HandleAsync(packet,context,default);
        Check.True(frames.Any(x=>x.Opcode==13&&x.Body[0]==46),"Fixed rune gifts must project their committed special inventory");
        Check.True(frames.Any(x=>x.Opcode==14&&BinaryPrimitives.ReadUInt16LittleEndian(x.Body.AsSpan(3))==34));
        frames.Clear();packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,27,2,Convert.FromHexString("00004100")),TransportKind.Game,PacketDirection.ClientToServer);
        await LocalRuneGiftModule.ProjectAsync(packet,context,new(65,false),outcome,default);
        Check.Equal(160,frames.Single(x=>x.Class==1).Body.Length);Check.True(frames.Any(x=>x.Opcode==13&&x.Body[0]==46));
        Check.True(frames.Any(x=>x.Opcode==14&&BinaryPrimitives.ReadUInt16LittleEndian(x.Body.AsSpan(3))==34));
        var restore=LocalAssetsModule.GameplayPackets(assets,character:c);
        int index=Array.FindIndex(restore,x=>x.Opcode==13&&x.Body[0]==46);
        Check.True(index>=0&&restore[index+1].Opcode==14&&BinaryPrimitives.ReadUInt16LittleEndian(restore[index+1].Body.AsSpan(3))==34);
    }
    private sealed class ReplayGuardStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new Exception("A stale replay cannot prepare a write");
    }
    private static async Task ReplayCharacterGuard()
    {
        var account=Account();var c=account.Selected! with {Id=2};account=account with {Selected=c,Characters=[c]};
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,c.Id,c.Revision,[]);
        var move=new LocalAssetMove(9,46,0,10605201,1,46,320,0,0,uint.MaxValue,0,0);
        foreach(SessionCommand command in new SessionCommand[]{new LocalRuneEquipCommand(9,320,0,10605201),new LocalSpecialAssetsMoveCommand(move)})
        {
            var replay=new LocalSpecialMoveReplay(move,assets.Revision,assets.AccountRevision,new(46,0,1,46,320))
                {RuneRequest=command as LocalRuneSocketCommand,Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=1};
            var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalSpecialMoveReplay),replay);
            var effect=await new LocalSpecialAssetsExecutor(new ReplayGuardStore(assets),new FoundationExecutor()).ExecuteAsync(command,new(account.OwnerGuid,new(true,0,null,modules)),default);
            Check.Equal(LocalSpecialAssetsStatus.Rejected,((LocalSpecialAssetsOutcome)effect.Outcome!).Result);
        }
    }
}
