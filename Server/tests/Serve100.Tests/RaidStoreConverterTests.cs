using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Protocol;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RaidStoreConverterTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid store converters consume the exact three inputs and restore the selected reward after reconnect",Transactions);
    }

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed record Ready(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"Ready";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town)];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"RaidConverterReady"}
                ?ValueTask.FromResult(new CommandEffect("Ready",new Ready(f.Account,f.Assets))):executor.ExecuteAsync(command,context,token);
    }

    private static async Task Transactions()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(pvf);
        var templates=new LocalPvfItemTemplates(pvf);
        foreach(uint id in new uint[]{490021300,490021213})
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql();
            var definition=catalog.FindRaidConverter(id)!;
            bool equipment=id==490021300;
            var group=equipment?(ushort)1:(ushort)3;
            var pool=definition.Outcomes[group];
            Check.Equal(3,pool.Length);
            Check.Equal(equipment?5:1,definition.Outcomes.Count);
            var path=pvf.ReadCommerceIndex("stackable").Entries[id];
            var device=LocalPvfGiftItemTemplates.Parse(id,false,pvf.ReadCommerceText(path),pvf.Probe(path).Sha256,shopProductSource:true);
            var now=DateTimeOffset.UtcNow;
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            grants.Add(LocalGiftBoxRules.Grant(device,1,now));
            if(equipment)foreach(var material in pool)grants.Add(LocalGiftBoxRules.Grant(material,1,now,77));
            else grants.Add(LocalGiftBoxRules.Grant(pool[0],4,now));
            var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutable(),new(),preferQuickSlots:false);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var bag=LocalItemRules.All(f.Assets);
            var source=bag.Single(row=>row.Template.TemplateId==id);
            var materialSlots=equipment?bag.Where(row=>definition.Inputs.Contains(row.Template.TemplateId)).Select(row=>row.Slot).ToImmutableArray()
                :Enumerable.Repeat(bag.Single(row=>row.Template.TemplateId==pool[0].TemplateId).Slot,3).ToImmutableArray();
            var command=new LocalEquipmentCraftCommand(10,LocalEquipmentCraftMethod.RaidItemConvert,0,source.Slot,id,Selection:group){ConverterSlots=materialSlots};
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command with {Selection=0},catalog,templates,0,123));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command with {ConverterSlots=[materialSlots[0],source.Slot,source.Slot]},catalog,templates,0,123));
            if(equipment)Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command with {ConverterSlots=[materialSlots[0],materialSlots[0],materialSlots[1]]},catalog,templates,0,123));
            await using var session=new GameSession(8,new Bootstrap(f,new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,templates,
                new FoundationExecutor(),draw:()=>0,towns:new Towns())));
            await f.Reconnect(session.Id);
            await session.SubmitAsync(new ObserveFrameCommand("RaidConverterReady"));
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask);
            ushort opcode=equipment?(ushort)1847:(ushort)1902;
            var handler=LocalEquipmentCraftModule.Routes().Single(row=>row.Key.Opcode==opcode).Value;
            var body=new byte[equipment?23:25];
            for(int i=0;i<3;i++)BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(13+2*i),materialSlots[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(equipment?19:23),source.Slot);
            if(equipment)BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(21),group);
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,10,body),TransportKind.Game,PacketDirection.ClientToServer);
            var response=await handler.HandleAsync(packet,context,default);
            Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(1,opcode)}),response.ToString());
            Check.Equal((byte)1,frames[1].Body[0]);
            ushort resultSlot=BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(1));
            Check.Equal(pool[0].TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(3)));
            string committed=await f.ReadFactsAsync();
            frames.Clear();
            await handler.HandleAsync(packet,context,default);
            Check.Equal((byte)0,frames[^1].Body[0]);
            Check.Equal(committed,await f.ReadFactsAsync());
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            await f.Reconnect(Guid.NewGuid());
            var cold=await f.ColdMySqlStoreAsync();
            var rows=LocalItemRules.All(await cold.ReadAssetsAsync(f.Account,default));
            Check.True(!rows.Any(row=>row.Template.TemplateId==id));
            var result=rows.Single(row=>row.Location==0&&row.Slot==resultSlot);
            Check.Equal(pool[0].TemplateId,result.Template.TemplateId);
            Check.Equal(equipment?1u:2u,result.Count);
            if(equipment)Check.True(result.Attributes.QualitySeed>0);
        }
    }
}
