using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentCraftPreparationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment craft prepares only owned target and source before the owner for all five native requests",Handlers);
        yield return ("Equipment enchant refusal retains the exact source snapshot reread by the owner rather than stale published assets",RejectedSourceSnapshot);
        yield return ("Equipment forge sends incremental slots for continuous attempts and replays without charging twice",ForgeProjection);
        yield return ("Pet enchant C272 prepares the owned bead and dispatches a pet body command",PetEnchantRoute);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"CraftBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Executor(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public bool Prepared;public int Calls;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is ObserveFrameCommand)return ValueTask.FromResult(new CommandEffect("Boot",new Boot(f.Account,f.Assets)));
            Check.True(Prepared,"Crafting reached its owner without preparing newly acquired resources");Calls++;
            return ValueTask.FromResult(new CommandEffect("LocalEquipmentCraft",new LocalEquipmentCraftOutcome(f.Account,f.Assets,Reason:"Synthetic rejection"){BeforeAssets=f.Assets}));
        }
    }
    private sealed class PetExecutor(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public LocalPetEnchantCommand? Request;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is ObserveFrameCommand)return ValueTask.FromResult(new CommandEffect("Boot",new Boot(f.Account,f.Assets)));
            Request=command as LocalPetEnchantCommand;
            return ValueTask.FromResult(new CommandEffect("PetEnchant",new LocalPetEnchantOutcome(LocalPetEnchantStatus.Rejected,f.Account,f.Assets,"Synthetic rejection")));
        }
    }
    private static async Task PetEnchantRoute()
    {
        await using var f=await EquipmentCraftTests.Seed("pet-enchant-route");
        var executor=new PetExecutor(f);
        await using var owner=new GameSession(8,executor);await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var bead=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Bead);
        var frames=new List<WirePacket>();uint[] prepared=[];
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalEquipmentCraftModule.Routes(ids=>prepared=ids.ToArray()).Single(x=>x.Key.Opcode==272).Value;
        byte[] body=new PacketWriter().U8(0).U16(bead.Slot).U8(7).U16(12).I32(-1).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,272,4,body),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,context,default);
        Check.Equal(bead.Template.TemplateId,prepared.Single());
        Check.Equal(new LocalPetEnchantCommand(4,7,12,0,bead.Slot,-1),executor.Request);
        Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Body[0]);
    }
    private static async Task Handlers()
    {
        await using var f=await EquipmentCraftTests.Seed("preparation");var executor=new Executor(f);
        await using var owner=new GameSession(8,executor);await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var target=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Weapon);
        var source=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Bead);
        var frames=new List<WirePacket>();var records=new List<string>();var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,detail)=>
        {if(detail is not null)records.Add(detail);return ValueTask.CompletedTask;});
        bool fail=false;uint[] prepared=[];
        var routes=LocalEquipmentCraftModule.Routes(ids=>
        {prepared=ids.ToArray();if(fail)throw new InvalidDataException("Unsupported resource");executor.Prepared=true;}).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        foreach(ushort opcode in new ushort[]{80,430,272,205,1734})
        {
            executor.Prepared=false;prepared=[];frames.Clear();
            var w=new PacketWriter();
            if(opcode==80)w.U8(2).U8(target.Location).U16(target.Slot).U32(target.Template.TemplateId).U16(source.Slot).U16(65535).U32(0).U16(65535).U16(65535);
            else if(opcode==430)w.U8(target.Location).U16(target.Slot).U32(target.Template.TemplateId).U16(source.Slot).U32(0).U8(1);
            else if(opcode==272)w.U8(0).U16(source.Slot).U8(target.Location).U16(target.Slot).I32(-1);
            else if(opcode==205)w.U8(0).U16(target.Slot).U32(target.Template.TemplateId).U16(source.Slot).U32(source.Template.TemplateId).U8(3);
            else w.U8(target.Location).U16(target.Slot).U32(target.Template.TemplateId).U16(source.Slot);
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,w.Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
            await routes[opcode].HandleAsync(packet,context,default);
            Check.True(prepared.ToHashSet().SetEquals(new[]{target.Template.TemplateId,source.Template.TemplateId}));
            Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Body[0]);
            if(opcode==272)
            {
                using var record=JsonDocument.Parse(records[^1]);var detail=record.RootElement;
                Check.Equal(0,detail.GetProperty("SourceList").GetInt32());Check.Equal((int)source.Slot,detail.GetProperty("SourceSlot").GetInt32());
                Check.Equal(-1,detail.GetProperty("Selection").GetInt32());
                Check.Equal(source.Template.TemplateId,detail.GetProperty("SourceTemplateId").GetUInt32());
                Check.Equal(source.Template.ResourceHash,detail.GetProperty("SourceResourceHash").GetString());
                Check.Equal(f.Assets.Revision,detail.GetProperty("SourceSnapshotRevision").GetInt64());
            }
            int calls=executor.Calls;fail=true;executor.Prepared=false;frames.Clear();
            await routes[opcode].HandleAsync(packet,context,default);
            Check.Equal(calls,executor.Calls);Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Body[0]);fail=false;
        }
        Check.True(LocalItemRules.SameAssets(f.Assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
    }
    private static async Task ForgeProjection()
    {
        await using var f=await EquipmentCraftTests.Seed("forge-projection");
        var catalog=new EquipmentCraftTests.Catalog();catalog.Cost=catalog.Cost with {FailureWeight=0};
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,new EquipmentCraftTests.Templates(),new FoundationExecutor(),()=>99999);
        await using var owner=new GameSession(8,new ForgeExecutor(f,executor));await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Weapon);
        var material=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Material);
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalEquipmentCraftModule.Routes().Single(row=>row.Key.Opcode==430).Value;
        byte[] body=new PacketWriter().U8(0).U16(target.Slot).U32(target.Template.TemplateId).U16(material.Slot).U32(0).U8(0).Bytes();
        async Task Click(ushort sequence,byte level,uint remaining)
        {
            frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,430,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            Check.Equal(2,frames.Count);Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)430,frames[0].Opcode);
            Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)14,frames[1].Opcode);
            byte[] delta=frames[1].Body;Check.Equal((byte)0,delta[0]);
            var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var equipment=LocalItemRules.All(saved).Single(row=>row.InstanceId==target.InstanceId);
            Check.Equal(level,equipment.Attributes.Forge);
            Check.Equal(remaining,LocalItemRules.All(saved).Single(row=>row.InstanceId==material.InstanceId).Count);
        }
        await Click(620,1,18);var first=frames.Select(frame=>frame.Body.ToArray()).ToArray();int quotes=catalog.QuoteCalls;
        await Click(620,1,18);Check.Bytes(first[0],frames[0].Body);Check.Bytes(first[1],frames[1].Body);Check.Equal(quotes,catalog.QuoteCalls);
        await Click(621,2,16);Check.True(catalog.QuoteCalls>quotes);
    }
    private sealed class ForgeExecutor(QuestCinematicTests.Fixture fixture,ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("Boot",new Boot(fixture.Account,fixture.Assets)))
                :executor.ExecuteAsync(command,context,token);
    }
    private static async Task RejectedSourceSnapshot()
    {
        await using var f=await EquipmentCraftTests.Seed("rejected-source-evidence");
        var before=f.Assets;var source=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Bead);
        var target=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Weapon);
        // The owner must report the actual store read, not this independently stale
        // published inventory or a lookup performed after the refusal.
        var stale=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==source.InstanceId
            ?row with {Template=row.Template with {TemplateId=9999,ResourceHash=new string('B',64)}}:row));
        var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAssetsSnapshot),stale)}};
        var catalog=new EquipmentCraftTests.Catalog{Enchant=null!};
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,new EquipmentCraftTests.Templates(),new FoundationExecutor(),()=>0);
        var effect=await executor.ExecuteAsync(new LocalEquipmentCraftCommand(272,LocalEquipmentCraftMethod.Enchant,
            target.Location,target.Slot,0,SourceList:0,SourceSlot:source.Slot),context,default);
        var rejected=(LocalEquipmentCraftOutcome)effect.Outcome!;
        Check.Equal("Enchanting bead resource is unavailable",rejected.Reason);
        Check.True(effect.Prepared is null&&rejected.StateChanges.IsEmpty);
        Check.True(rejected.BeforeAssets is not null,"Craft refusal discarded the owner-reread source snapshot");
        var actual=LocalItemRules.All(rejected.BeforeAssets!).Single(x=>x.Slot==source.Slot&&x.Location==source.Location);
        Check.True(LocalItemRules.Same(source,actual));Check.True(LocalItemRules.SameAssets(before,rejected.BeforeAssets!));
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
}
