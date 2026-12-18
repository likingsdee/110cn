using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class OzmaExchangeTcpCatalog:ILocalItemTemplates,ILocalEquipmentCraftCatalog
    {
        internal const uint Source=400230176,Output=400350507;
        private readonly EpicExchangeTests.Catalog _legacy=new(38);
        internal bool Denied {get;set;}
        private readonly LocalEpicExchangeDefinition _ozma=new(ImmutableHashSet.Create(Source,Output),0,
            ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Material,2).Add(EquipmentCraftTests.Bead,1),Hash);
        public LocalItemTemplate? Get(uint id)=>id is Source or Output
            ?new EquipmentCraftTests.Templates().Get(EquipmentCraftTests.Armor)! with{TemplateId=id,MinimumLevel=100,OzmaFilmVariants=new(1,2,3)}
            :_legacy.Get(id);
        public LocalEpicExchangeDefinition? FindEpicExchange()=>_legacy.FindEpicExchange();
        public LocalEpicExchangeDefinition? FindEpicExchange(uint mode)=>mode switch{3=>FindEpicExchange(),5=>_ozma,_=>null};
        public ImmutableArray<byte> OzmaFilmOptions(uint id)=>id is Source or Output?[1,2,3]:[];
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>Get(id) is {Kind:LocalItemKind.Equipment} template
            ?new(id,template.ResourceHash,"[shoes]",17,template.MinimumLevel,106,4):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition item,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition item,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(Denied||character.Town!=38||character.Area!=0||command.Mode is not (3 or 5))throw new InvalidDataException("Synthetic exchange merchant is unavailable");}
    }

    private static async Task OzmaSoulExchangeTcp()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();string folder=await CraftSeed(database,"ozma-exchange-mode5");
        var catalog=new OzmaExchangeTcpCatalog();
        // Observed template IDs and mode5, with independently synthetic equipment
        // and payment metadata. This does not stand in for actual PVF admission.
        using(var db=Open(database))
        using(var sql=db.CreateCommand())
        {
            var raw=new byte[119];raw[114]=2;
            sql.CommandText="""
                UPDATE local_item_assets SET template_json=@template,attributes_json=@attributes,raw119=@raw
                WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')=7102;
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                SELECT account,character_id,@plainUid,template_json,1,0,30,@plainAttributes,raw119,detail
                FROM local_item_assets WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')=@source;
                UPDATE local_entry_characters SET level=100,revision=revision+1
                """;
            sql.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(catalog.Get(OzmaExchangeTcpCatalog.Source)));
            sql.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(987654,50)
                {EpicExchangeInstance=true,DisjointRestricted=true,BanTransportStone=true}));
            sql.Parameters.AddWithValue("@plainAttributes",JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(987654,50)));
            sql.Parameters.AddWithValue("@plainUid",System.Text.Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N")));
            sql.Parameters.AddWithValue("@source",OzmaExchangeTcpCatalog.Source);
            sql.Parameters.AddWithValue("@raw",raw);Check.Equal(3,sql.ExecuteNonQuery());
        }
        await using var fixture=await Fixture.Create(folder,database,items:catalog,craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);
        for(ushort sequence=2;sequence<=12;sequence++)await CashCartBarrier(socket,sequence);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var source=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==OzmaExchangeTcpCatalog.Source&&row.Attributes.EpicExchangeInstance);
        var plain=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==OzmaExchangeTcpCatalog.Source&&!row.Attributes.EpicExchangeInstance);
        Check.True(!plain.Attributes.DisjointRestricted&&!plain.Attributes.BanTransportStone);
        byte[] Body(uint mode,uint from,uint to,ushort slot)=>new PacketWriter(16).U32(slot).U32(from).U32(to).U32(mode).Bytes();
        byte[] request=Body(5,OzmaExchangeTcpCatalog.Source,OzmaExchangeTcpCatalog.Output,source.Slot);
        byte[] rejected=[0,0,0,5,0,0,0];
        await Send(socket,1561,Body(5,OzmaExchangeTcpCatalog.Source,OzmaExchangeTcpCatalog.Output,plain.Slot),13);
        Check.Bytes(rejected,(await Expected(socket,1,1561,13)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"CREATE TRIGGER reject_ozma_exchange BEFORE DELETE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Ozma exchange rollback'");
        try{await Send(socket,1561,request,14);Check.Bytes(rejected,(await Expected(socket,1,1561,14)).Body);}
        finally{Sql(database,"DROP TRIGGER reject_ozma_exchange");}
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,1561,request,14);Check.Bytes(rejected,(await Expected(socket,1,1561,14)).Body);
        await Send(socket,1561,request,15);byte[] first=await Projection(15,OzmaExchangeTcpCatalog.Output);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var output=CraftItem(saved,OzmaExchangeTcpCatalog.Output);
        Check.True(output.InstanceId!=source.InstanceId&&output.InstanceId!=Guid.Empty);Check.True(output.Raw119[114] is >=1 and <=3);
        Check.True(output.Attributes.EpicExchangeInstance&&output.Attributes.DisjointRestricted&&output.Attributes.BanTransportStone);
        Check.Equal(before.Gold,saved.Gold);Check.Equal(18u,CraftItem(saved,EquipmentCraftTests.Material).Count);Check.Equal(2u,CraftItem(saved,EquipmentCraftTests.Bead).Count);
        await Send(socket,1561,request,15);Check.Bytes(first,await Projection(15,OzmaExchangeTcpCatalog.Output));
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        catalog.Denied=true;await Send(socket,1561,request,15);Check.Bytes(rejected,(await Expected(socket,1,1561,15)).Body);catalog.Denied=false;
        uint[] refused=[0,1,2,3,4,6,255,uint.MaxValue];ushort next=16;
        foreach(uint mode in refused)
        {
            await Send(socket,1561,Body(mode,OzmaExchangeTcpCatalog.Output,OzmaExchangeTcpCatalog.Source,output.Slot),next);
            Check.Bytes(new PacketWriter(7).U8(0).U16(0).U32(mode).Bytes(),(await Expected(socket,1,1561,next++)).Body);
        }
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        var cold=await database.OpenStoreAsync();Check.True(LocalItemRules.SameAssets(saved,await cold.ReadAssetsAsync(fixture.Account,default)));
        await CashCartBarrier(socket,next++);
        byte[] reverse=Body(5,OzmaExchangeTcpCatalog.Output,OzmaExchangeTcpCatalog.Source,output.Slot);
        await Send(socket,1561,reverse,next);await Projection(next++,OzmaExchangeTcpCatalog.Source);
        var twice=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(16u,CraftItem(twice,EquipmentCraftTests.Material).Count);Check.Equal(1u,CraftItem(twice,EquipmentCraftTests.Bead).Count);
        await Send(socket,1561,request,15);Check.Bytes(rejected,(await Expected(socket,1,1561,15)).Body);
        await CashCartBarrier(socket,next);Check.True(LocalItemRules.SameAssets(twice,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Check.True(LocalItemRules.Same(plain,LocalItemRules.All(twice).Single(row=>row.InstanceId==plain.InstanceId)));
        async Task<byte[]> Projection(ushort sequence,uint id)
        {
            var bag=(await Expected(socket,0,13,sequence)).Body;
            int count=BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3));Check.Equal(5+153*count,bag.Length);
            var row=Enumerable.Range(0,count).Select(i=>bag.AsSpan(5+153*i,153).ToArray())
                .Single(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==id&&(row[119]&1)!=0);
            Check.True(row[114] is >=1 and <=3);Check.Equal((byte)1,row[109]);Check.Equal(1,row[123]&1);
            Check.Bytes([1,5,0,0,0],(await Expected(socket,1,1561,sequence)).Body);return bag;
        }
    }

    private static async Task SoulExchangeTcp()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();string folder=await CraftSeed(database,"soul-exchange");
        // Offline synthetic source acquisition; no existing player's row is touched.
        Sql(database,"UPDATE local_item_assets SET attributes_json=json_set(CONVERT(attributes_json USING utf8mb4),'$.EpicExchangeInstance',CAST('true' AS JSON),'$.DisjointRestricted',CAST('true' AS JSON),'$.BanTransportStone',CAST('true' AS JSON)) WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')=7102");
        var catalog=new EpicExchangeTests.Catalog(38);
        await using var fixture=await Fixture.Create(folder,database,items:catalog,craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);
        // The shared legacy entry fixture skips counters2..9. Establish the native
        // contiguous counter before exercising the production old-request guard.
        for(ushort sequence=2;sequence<=12;sequence++)await CashCartBarrier(socket,sequence);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var source=EpicExchangeTests.Item(before,EpicExchangeTests.Source);Check.True(source.Attributes.EpicExchangeInstance);
        byte[] request=new PacketWriter().U32(source.Slot).U32(source.Template.TemplateId).U32(EpicExchangeTests.Output).U32(3).Bytes();
        byte[] rejected=[0,0,0,3,0,0,0];
        var plan=LocalEquipmentCraftRules.Plan(fixture.Account,before,EpicExchangeTests.Request(before),catalog,catalog,123).Assets;
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await fixture.Store.PrepareGameplayChangeAsync(fixture.Account,before,fixture.Account.Selected!,plan,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await fixture.Store.PrepareEquipmentCraftAsync(fixture.Account,before,plan with {Gold=plan.Gold+1},catalog,catalog,default);});
        Sql(database,"CREATE TRIGGER reject_soul_exchange BEFORE DELETE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='soul exchange rollback'");
        await Send(socket,1561,request,13);Check.Bytes(rejected,(await Expected(socket,1,1561,13)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_soul_exchange");
        await Send(socket,1561,request,13);Check.Bytes(rejected,(await Expected(socket,1,1561,13)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,1561,request,14);byte[] first=await Projection(14);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var output=EpicExchangeTests.Item(saved,EpicExchangeTests.Output);
        Check.True(output.InstanceId!=Guid.Empty&&output.InstanceId!=source.InstanceId);Check.True(output.Attributes.EpicExchangeInstance&&output.Attributes.DisjointRestricted&&output.Attributes.BanTransportStone);
        Check.Equal(before.Gold,saved.Gold);Check.Equal(18u,EpicExchangeTests.Item(saved,EquipmentCraftTests.Material).Count);Check.Equal(2u,EpicExchangeTests.Item(saved,EquipmentCraftTests.Bead).Count);
        Check.True(LocalItemRules.All(saved).All(row=>row.InstanceId!=source.InstanceId));
        await Send(socket,1561,request,14);Check.Bytes(first,await Projection(14));
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        catalog.Denied=true;await Send(socket,1561,request,14);Check.Bytes(rejected,(await Expected(socket,1,1561,14)).Body);catalog.Denied=false;
        await Send(socket,1561,request,15);Check.Bytes(rejected,(await Expected(socket,1,1561,15)).Body);
        await Send(socket,1561,request[..12],16);Check.Bytes(rejected,(await Expected(socket,1,1561,16)).Body);
        var cold=await database.OpenStoreAsync();Check.True(LocalItemRules.SameAssets(saved,await cold.ReadAssetsAsync(fixture.Account,default)));
        await CashCartBarrier(socket,17);
        // A real new click can exchange the fresh marked output back, consuming a second cost.
        byte[] reverse=new PacketWriter().U32(output.Slot).U32(EpicExchangeTests.Output).U32(EpicExchangeTests.Source).U32(3).Bytes();
        await Send(socket,1561,reverse,18);await Expected(socket,0,13,18);Check.Bytes([1,3,0,0,0],(await Expected(socket,1,1561,18)).Body);
        var twice=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(16u,EpicExchangeTests.Item(twice,EquipmentCraftTests.Material).Count);Check.Equal(1u,EpicExchangeTests.Item(twice,EquipmentCraftTests.Bead).Count);
        Check.True(EpicExchangeTests.Item(twice,EpicExchangeTests.Source).Attributes.EpicExchangeInstance);
        await Send(socket,1561,request,14);Check.Bytes(rejected,(await Expected(socket,1,1561,14)).Body);
        await CashCartBarrier(socket,19);
        Check.True(LocalItemRules.SameAssets(twice,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        async Task<byte[]> Projection(ushort sequence)
        {
            var bag=(await Expected(socket,0,13,sequence)).Body;
            int count=BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3));
            var row=Enumerable.Range(0,count).Select(i=>bag.AsSpan(5+153*i,153).ToArray())
                .Single(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==EpicExchangeTests.Output);
            Check.Equal((byte)1,row[119]);Check.Equal((byte)1,row[109]);Check.Equal((byte)1,row[123]);
            Check.Bytes([1,3,0,0,0],(await Expected(socket,1,1561,sequence)).Body);return bag;
        }
    }
}
