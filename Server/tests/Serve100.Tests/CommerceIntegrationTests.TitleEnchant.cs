using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const uint TcpTitle=400330359,TcpTitleBead=490708488,TcpCardBead=490708489,TcpTitleCard=7106;
    private sealed class TitleTcpCatalog:ILocalItemTemplates,ILocalEquipmentCraftCatalog
    {
        private static readonly string Hash=new('A',64),TableHash=new('B',64);
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            TcpTitle=>new(id,LocalItemKind.Equipment,9,64,13,1,45,1,ushort.MaxValue,Hash){WornSlotIsNative=true},
            TcpTitleBead or TcpCardBead=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash),
            _=>null
        };
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id==TcpTitle?new(id,Hash,"[title name]",13,60,1,4):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>id switch
        {
            TcpTitleBead=>new(id,0,[0],["[title name]"],[TcpTitle],[],Hash,TableHash)
                {RandomTitle=new(10012,TableHash,[new(1,100,[new("[at swordman]",31,1)]),new(2,0,[new("[at swordman]",31,1)]),new(174,50,[new("[at swordman]",32,2)])])},
            TcpCardBead=>new(id,TcpTitleCard,[0],["[title name]"],[TcpTitle],[],Hash,Hash),
            _=>null
        };
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
            =>throw new InvalidDataException("Synthetic title fixture has no upgrade resource");
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)
            =>throw new InvalidDataException("Synthetic title fixture has no forge resource");
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(character.Town!=38||character.Area!=0||command.Method!=LocalEquipmentCraftMethod.Enchant)throw new InvalidDataException("Synthetic title scene is unavailable");}
    }
    private static async Task EquipmentTitleEnchantTcp()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        Sql(database,"UPDATE local_entry_characters SET gameplay_json=json_set(CONVERT(gameplay_json USING utf8mb4),'$.Initialized',CAST('true' AS JSON),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var catalog=new TitleTcpCatalog();var store=await database.OpenStoreAsync();LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var selected=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {selected.Commit();account=selected.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var granted=LocalAssetMutations.PlanChange(account,before,[],
            [new(catalog.Get(TcpTitle)!,1,new(123456,45)),new(catalog.Get(TcpTitleBead)!,3,new(0,0)),new(catalog.Get(TcpCardBead)!,3,new(0,0))],new());
        // This is a normal test-owned acquisition and initial wear, before any TCP owner exists.
        var worn=LocalItemRules.WithItems(granted,LocalItemRules.All(granted).Select(row=>row.Template.TemplateId==TcpTitle?row with {Location=3,Slot=13}:row));
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Worn=worn.Worn},worn,default))
        {write.Commit();account=write.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        string folder=Path.Combine(Program.Work,"title-enchant-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        LocalAssetsSnapshot saved;
        await using(var fixture=await Fixture.Create(folder,database,items:catalog,craft:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);
            before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var title=CraftItem(before,TcpTitle);var random=CraftItem(before,TcpTitleBead);var card=CraftItem(before,TcpCardBead);
            byte[] Request(ushort source)=>new PacketWriter().U8(0).U16(source).U8(3).U16(13).I32(0).Bytes();
            byte[] randomRequest=Request(random.Slot);
            await Send(socket,272,randomRequest,1900);await Projection(1900,true);
            saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(2U,CraftItem(saved,TcpTitleBead).Count);Check.Equal(title.InstanceId,CraftItem(saved,TcpTitle).InstanceId);
            await Send(socket,272,randomRequest,1900);await Projection(1900,true);
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            await Send(socket,272,Request(card.Slot),1901);await Projection(1901,false);
            var ordinary=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(2U,CraftItem(ordinary,TcpCardBead).Count);Check.Equal(2U,CraftItem(ordinary,TcpTitleBead).Count);
            await Send(socket,272,randomRequest,1902);await Projection(1902,true);
            saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(1U,CraftItem(saved,TcpTitleBead).Count);Check.Equal(2U,CraftItem(saved,TcpCardBead).Count);
            Check.Equal(title.InstanceId,CraftItem(saved,TcpTitle).InstanceId);await CashCartBarrier(socket,1903);
            async Task Projection(ushort sequence,bool randomTitle)
            {
                // The first read intentionally expects N13, so ACK-before-state fails.
                var bag=(await Expected(socket,0,13,sequence)).Body;
                var equipment=(await Expected(socket,0,14,sequence)).Body;
                var actor=(await Expected(socket,0,2,sequence)).Body;
                Check.Bytes([1,3,13,0],(await Expected(socket,1,272,sequence)).Body);
                var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var current=CraftItem(assets,TcpTitle);
                Check.Equal((byte)3,equipment[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(equipment.AsSpan(1));
                var row=Enumerable.Range(0,count).Select(index=>equipment.AsSpan(3+index*153,119).ToArray())
                    .Single(value=>BinaryPrimitives.ReadUInt16LittleEndian(value)==13);
                if(randomTitle)
                {
                    Check.True(current.Attributes.TitleEnchant is {TableId:10012,OptionId:1 or 174});
                    Check.Bytes(new byte[5],row.AsSpan(14,5).ToArray());Check.Equal(0U,current.Attributes.Enchantment);
                    Check.Equal((ushort)10012,BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(97)));
                    Check.Equal(current.Attributes.TitleEnchant!.OptionId,BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(99)));
                }
                else
                {
                    Check.True(current.Attributes.TitleEnchant is null);Check.Equal(TcpTitleCard,current.Attributes.Enchantment);
                    Check.Equal(TcpTitleCard,BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(14)));
                    Check.Bytes(new byte[4],row.AsSpan(97,4).ToArray());
                }
                Check.True(actor.AsSpan().IndexOf(LocalEquipmentPackets.ActorRow(LocalAssetsModule.EquipmentView(current)))>=0);
                Check.Equal(CraftItem(assets,TcpTitleBead).Count,BinaryPrimitives.ReadUInt32LittleEndian(CraftBagRow(bag,TcpTitleBead).AsSpan(6)));
            }
        }
        await using(var cold=await Fixture.Create(folder,database,items:catalog,craft:catalog))
        {
            using var socket=await cold.Open();await Enter(socket);
            var restored=await cold.Store.ReadAssetsAsync(cold.Account,default);
            Check.True(LocalItemRules.Same(CraftItem(saved,TcpTitle),CraftItem(restored,TcpTitle)));
            Check.Equal(1U,CraftItem(restored,TcpTitleBead).Count);Check.Equal(2U,CraftItem(restored,TcpCardBead).Count);
            Check.Equal(saved.Receipts.Count,restored.Receipts.Count);await CashCartBarrier(socket,1904);
        }
    }
}
