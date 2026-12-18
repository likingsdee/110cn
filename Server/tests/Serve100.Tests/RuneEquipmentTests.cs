using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneEquipmentTests
{
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Talisman rune sort20 grade level compaction preserves both pages locks complete instances and all equipped sockets",RuneSortRules);
        yield return("Rune bag native pages reserve80 talismans and240 runes with independent capacity and move boundaries",NativeBagPages);
        yield return("Existing talismans with duplicate camps repair their core and detail on inventory read",DuplicateCampRepair);
        yield return("Talisman equipment TCP19 keeps ordinary consumables usable after equip",Tcp);
        yield return("Talisman equipment19 routes all three worn slots and preserves complete instances through swaps and removal",Moves);
        yield return("Talisman equipment19 rejects wrong profession duplicate skills locked expired and invalid endpoints",Qualification);
        yield return("Talisman equipment native worn and actor projections preserve socket bytes and clear all three endpoints",Projection);
        yield return("Talisman equipment character switch clears worn-only prior character bag and all worn endpoints",CharacterSwitch);
        yield return("Rune stone1651 equips all nine sockets swaps complete instances and removes orphan socket runes",RuneStoneMoves);
        yield return("Removing a talisman returns only its socketed runes atomically",RemoveSocketedTalisman);
        yield return("Rune stone1651 wearer duplicate camp skill lock full bag and complete acquisition guards",RuneStoneGuards);
        yield return("Rune stone1651 and1652 independent native byte vectors and complete329-slot projection",RuneStoneWire);
        yield return("Rune stone generic510 and native27 gift Host paths project complete committed list46 rewards",RuneGiftProjection);
        yield return("Special native rune and19 move replay cannot cross selected character identity",ReplayCharacterGuard);
    }
    internal static LocalSpecialAsset Item(ushort slot=0,uint id=100400002,uint skill=9)
    {
        var template=new LocalSpecialTemplate(id,LocalSpecialItemKind.RuneTotem,34,0,95,1,Hash)
            {Rune=new(0,1,3,1,skill)};
        var raw=new byte[153];raw[114]=1;raw[115]=3;raw[116]=5;raw[117]=0x66;raw[118]=0x77;raw[147]=0xA5;
        return new(Guid.NewGuid(),template,46,slot,new(123456,0),raw.ToImmutableArray())
            {Rune=new(Guid.NewGuid()){First=1,Second=3,Third=5}};
    }
    internal static LocalAccountSnapshot Account(params LocalSpecialAsset[] items)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Rune",0,100,0,1,template.Stats,38,0,450,234,5,0,template.SourceHash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,SpecialAssets=new(items.ToImmutableArray()),
                Progression=LocalProgressionState.Empty with {GrowType=0x11,Hp=100,Mp=80}}};
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    internal static LocalAssetMove Equip(LocalSpecialAsset row,ushort slot=34,LocalSpecialAsset? target=null)
        =>new(1,row.Location,row.Slot,row.Template.TemplateId,1,3,slot,target?.Template.TemplateId??0,target is null?0u:1u,uint.MaxValue,0,0);
    private static LocalGameplayProfile Plan(LocalAccountSnapshot account,LocalAssetMove move)
        =>LocalSpecialMoveRules.Plan(account,account.Selected!.Gameplay,move).Next;
    private static void SameAt(LocalSpecialAsset original,LocalSpecialAsset actual,byte list,ushort slot)
    {
        Check.Equal(list,actual.Location);Check.Equal(slot,actual.Slot);
        Check.True(LocalSpecialAssetsRules.Same(original with {Location=list,Slot=slot},actual));
    }
    private static Task Moves()
    {
        var original=Item();
        foreach(ushort slot in new ushort[]{34,35,36})
        {
            var account=Account(original);var request=Equip(original,slot);
            Check.True(LocalSpecialMoveRules.IsSpecialRoute(request));
            var worn=Plan(account,request);SameAt(original,worn.SpecialAssets.Items.Single(),3,slot);
            account=account with {Selected=account.Selected! with {Gameplay=worn}};
            foreach(var remove in new[]{
                new LocalAssetMove(2,3,slot,original.Template.TemplateId,1,46,ushort.MaxValue,0,0,uint.MaxValue,0,0),
                new LocalAssetMove(3,46,0,0,0,3,slot,original.Template.TemplateId,1,uint.MaxValue,0,0)})
                SameAt(original,Plan(account,remove).SpecialAssets.Items.Single(),46,0);
        }
        var target=Item(79,100400003,10) with {Location=3,Slot=34};
        var swap=Plan(Account(original,target),Equip(original,34,target));
        SameAt(original,swap.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),3,34);
        SameAt(target,swap.SpecialAssets.Items.Single(x=>x.InstanceId==target.InstanceId),46,0);
        var wornOnly=Account(original with {Location=3,Slot=34},target with {Slot=35});
        var changeSlot=new LocalAssetMove(4,3,34,original.Template.TemplateId,1,3,35,target.Template.TemplateId,1,uint.MaxValue,0,0);
        var moved=Plan(wornOnly,changeSlot);
        SameAt(original,moved.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),3,35);
        SameAt(target,moved.SpecialAssets.Items.Single(x=>x.InstanceId==target.InstanceId),3,34);
        var bag=Item(79,100400004,11);
        var bagMove=new LocalAssetMove(5,46,0,original.Template.TemplateId,1,46,79,bag.Template.TemplateId,1,uint.MaxValue,0,0);
        var reordered=Plan(Account(original,bag),bagMove);
        SameAt(original,reordered.SpecialAssets.Items.Single(x=>x.InstanceId==original.InstanceId),46,79);
        return Task.CompletedTask;
    }
    private static Task Qualification()
    {
        var row=Item();var request=Equip(row);var account=Account(row);
        foreach(var character in new[]{account.Selected! with {Level=94},account.Selected! with {Job=1},
            account.Selected! with {Gameplay=account.Selected!.Gameplay with {Progression=account.Selected.Gameplay.Progression with {GrowType=2}}}})
            Check.Throws<InvalidDataException>(()=>Plan(account with {Selected=character,Characters=[character]},request));
        foreach(var invalid in new[]{request with {DestinationSlot=33},request with {DestinationSlot=37},
            request with {SourceSlot=320},request with {DestinationList=17},request with {Count=2},
            request with {SourceTemplate=row.Template.TemplateId+1},request with {DestinationTemplate=123},request with {ActorIndex=0}})
            Check.Throws<InvalidDataException>(()=>Plan(account,invalid));
        foreach(var attributes in new[]{row.Attributes with {Locked=true},row.Attributes with {ExpiresAt=1}})
            Check.Throws<InvalidDataException>(()=>Plan(Account(row with {Attributes=attributes}),request));
        var duplicate=Item(1,100400003) with {Location=3,Slot=35};
        Check.Throws<InvalidDataException>(()=>Plan(Account(row,duplicate),request));
        // Replacing a rarity of the same skill in the destination slot remains legal.
        duplicate=duplicate with {Slot=34};
        var replacement=Plan(Account(row,duplicate),Equip(row,34,duplicate));
        Check.Equal(1,replacement.SpecialAssets.Items.Count(x=>x.Location==3));
        var wrongBranch=Item(1,100400004,10);wrongBranch=wrongBranch with {Template=wrongBranch.Template with {Rune=wrongBranch.Template.Rune! with {GrowType=2}}};
        var reverse=new LocalAssetMove(8,3,34,row.Template.TemplateId,1,46,1,wrongBranch.Template.TemplateId,1,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>Plan(Account(row with {Location=3,Slot=34},wrongBranch),reverse));
        var full=Enumerable.Range(0,80).Select(n=>Item((ushort)n,(uint)(100401000+n),(uint)(n+20))).ToArray();
        var equipped=row with {Location=3,Slot=36};
        var remove=new LocalAssetMove(9,3,36,row.Template.TemplateId,1,46,ushort.MaxValue,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>Plan(Account(full.Append(equipped).ToArray()),remove));
        // A wearer whose profession changed must still be able to remove the saved instance.
        var changed=Account(equipped);changed=changed with {Selected=changed.Selected! with {Job=1,Level=1}};
        SameAt(row,Plan(changed,remove).SpecialAssets.Items.Single(),46,0);
        return Task.CompletedTask;
    }
    private static byte[] Core(LocalSpecialAsset row)
    {
        var expected=row.Core153.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(expected,row.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),row.Template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),row.Attributes.QualitySeed);
        return expected;
    }
    private static Task Projection()
    {
        var row=Item() with {Location=3,Slot=35};var account=Account(row);var c=account.Selected!;
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,c.Id,c.Revision,[]);
        var packets=LocalSpecialAssetsModule.BuildProjection(c,assets);
        var gameplay=LocalAssetsModule.GameplayPackets(assets,character:c);
        Check.True(gameplay.Any(x=>x.Opcode==13&&x.Body[0]==46));
        Check.True(gameplay.Any(x=>x.Opcode==14&&x.Body[0]==3&&x.Body.Length==3+3*153));
        var update=packets.Single(x=>x.Opcode==14&&x.Body[0]==3&&BinaryPrimitives.ReadUInt16LittleEndian(x.Body.AsSpan(3))==34);
        var expected=new byte[3+3*153];expected[0]=3;expected[1]=3;
        for(ushort slot=34;slot<=36;slot++)
        {
            int offset=3+(slot-34)*153;BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(offset),slot);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(offset+2),uint.MaxValue);
        }
        Core(row).CopyTo(expected,3+153);Check.Bytes(expected,update.Body);
        var projected=LocalEntryModule.View(c);
        var view=projected.Worn.Single(x=>x.Slot==35);var actor=LocalEquipmentPackets.ActorRow(view);
        Check.Bytes((byte[])[5,0,0,0,1,3,5,0x66,0x77,..new byte[12],4,0,0,0,0,0,0,0],actor[^29..]);
        foreach(byte slot in new byte[]{34,35,36})_ = LocalEquipmentPackets.ActorRow(view with {Slot=slot});
        foreach(byte slot in new byte[]{26,30,31,33,37})
            Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(view with {Slot=slot}));
        var all=Enumerable.Range(0,37).Where(slot=>slot is not (26 or 30 or 31 or 33))
            .Select(slot=>view with {Slot=(byte)slot}).ToArray();
        var pet=LocalSpecialAssetsModule.CreatureView(SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet));
        var full=projected with {Worn=all,Pet=pet,PetSkin=pet with {NativeSerial=2}};
        Check.Equal(33,all.Length);_ = LocalEntryPackets.Mode1(full,true);_ = LocalEntryPackets.Mode3(full);
        var cleared=LocalRuneAssetsPackets.Worn([]);Check.Equal(3+3*153,cleared.Length);
        for(int n=0;n<3;n++)Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(cleared.AsSpan(5+n*153)));
        return Task.CompletedTask;
    }
    private sealed class SwitchExecutor(LocalAccountSnapshot seed):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var account=context.Snapshot.Get<LocalAccountSnapshot>()??seed with {OwnerGuid=context.SessionId};
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>()??new(context.SessionId,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
            return ValueTask.FromResult(command is LocalSpecialAssetsReadCommand
                ?new CommandEffect("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Projected,account,assets))
                :new CommandEffect("RuneEquipmentBoot",new BootOutcome(command is ObserveFrameCommand {Name:"RuneSwitch"}
                    ?account with {Phase=LocalEntryPhase.TownLoading}:account,assets)));
        }
    }
    private sealed class SwitchHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new ObserveFrameCommand("RuneSwitch"),token);return new("LocalEntryTownLoading");}
    }
    private static async Task CharacterSwitch()
    {
        var seed=Account();var previous=Account(Item() with {Location=3,Slot=35}).Selected! with {Id=2,StorageSlot=1};
        seed=seed with {Characters=[seed.Selected!,previous],Phase=LocalEntryPhase.Selected};
        await using var owner=new GameSession(8,new LocalMailboxPresentationExecutor(new SwitchExecutor(seed)));
        await owner.SubmitAsync(new ObserveFrameCommand("RuneEquipmentBoot"));
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        var route=LocalSpecialAssetsModule.Routes([new(key,new SwitchHandler())]).Single(x=>x.Key==key).Value;
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,17,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await route.HandleAsync(request,context,default);
        Check.Bytes([46,0,0],frames.Single(x=>x.Opcode==13&&x.Body[0]==46).Body);
        var worn=frames.Single(x=>x.Opcode==14&&x.Body[0]==3&&BinaryPrimitives.ReadUInt16LittleEndian(x.Body.AsSpan(3))==34).Body;
        for(int n=0;n<3;n++)Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5+n*153)));
    }
}
