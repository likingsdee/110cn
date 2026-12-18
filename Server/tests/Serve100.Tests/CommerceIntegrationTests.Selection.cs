using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static IEnumerable<(string,Func<Task>)> EquipmentSelectionCases()
    {
        yield return("Selection real TCP1854 paid candidate then1855 native worn core announcement replay refusal and cold restoration",EquipmentSelectionTcp);
    }
    private static async Task EquipmentSelectionTcp()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        // Place the independent synthetic character before a TCP owner exists.
        Sql(database,"UPDATE local_entry_characters SET level=100,gameplay_json=json_set(CONVERT(gameplay_json USING utf8mb4),'$.Initialized',CAST('true' AS JSON),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var items=EquipmentSelectionTests.Items;var catalog=new EquipmentSelectionTests.Catalog();
        var definition=catalog.Definitions[EquipmentSelectionTests.Pants];var lane=definition.Lanes[0];
        // A deterministic highest-grade pool exercises the private result notice
        // without adding a test-only RNG hook to the shared TCP fixture.
        catalog.Definitions[EquipmentSelectionTests.Pants]=definition with {Lanes=[lane with
            {Options=lane.Options.Select(option=>option with {Weight=option.AbilityId==97?1000000:0}).ToImmutableArray()}]};
        var store=await database.OpenStoreAsync();LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var selected=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {selected.Commit();account=selected.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var grants=EquipmentSelectionTests.WearSlots.Select(slot=>new LocalAssetGrant(items.Get(900000u+slot)!,1,new(123456,45)))
            .Append(new(items.Get(EquipmentSelectionTests.Material)!,100,new(0,0))).ToImmutableArray();
        var granted=LocalAssetMutations.PlanChange(account,before,[],grants,new());
        var worn=LocalItemRules.WithItems(granted,LocalItemRules.All(granted).Select(row=>row.Template.Kind==LocalItemKind.Stackable
            ?row:row with {Location=3,Slot=row.Template.WornSlot}));
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Weapon=worn.Equipped,Worn=worn.Worn},worn,default))
        {write.Commit();account=write.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();

        string folder=Path.Combine(Program.Work,"equipment-selection-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        byte[] randomRequest=new PacketWriter().U8(3).U16(16).U32(EquipmentSelectionTests.Pants).I32(0).Bytes();
        byte[] applyRequest=new PacketWriter().U16(16).U32(EquipmentSelectionTests.Pants).Bytes();
        LocalAssetsSnapshot saved;Guid sourceIdentity;
        await using(var fixture=await Fixture.Create(folder,database,items:items,craft:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);
            before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var original=EquipmentSelectionTests.Item(before,EquipmentSelectionTests.Pants);sourceIdentity=original.InstanceId;
            await Send(socket,1854,randomRequest,1900);
            var candidateDelta=SelectionDeltaRows((await Expected(socket,0,14,1900)).Body);
            Check.Equal(2,candidateDelta.Count);Check.Equal(400u,BinaryPrimitives.ReadUInt32LittleEndian(candidateDelta[0].AsSpan(6)));
            var material=EquipmentSelectionTests.Item(before,EquipmentSelectionTests.Material);
            Check.Equal(98u,BinaryPrimitives.ReadUInt32LittleEndian(candidateDelta[material.Slot].AsSpan(6)));
            Check.Bytes(new byte[]{1,97,0,0,0,0,0,0,0},(await Expected(socket,1,1854,1900)).Body);
            var paid=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.True(LocalItemRules.Same(original,EquipmentSelectionTests.Item(paid,EquipmentSelectionTests.Pants)));
            Check.Equal(400L,paid.Gold);Check.Equal(1,paid.Receipts.Count);

            await Send(socket,1855,applyRequest,1901);await AppliedProjection(1901,true);
            saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var owner=fixture.Sessions.Last();
            var committed=owner.Snapshot.Get<LocalEquipmentCraftReplay>()!.Outcome;
            await AssertPrivateSelection(committed,owner,applyRequest);
            var active=EquipmentSelectionTests.Item(saved,EquipmentSelectionTests.Pants);
            Check.Equal(sourceIdentity,active.InstanceId);Check.Equal((byte)97,active.Attributes.Selection!.First);
            Check.Bytes(original.Raw119.ToArray(),active.Raw119.ToArray());Check.Equal(119,active.Raw119.Length);
            Check.Equal(400L,saved.Gold);Check.Equal(98u,EquipmentSelectionTests.Item(saved,EquipmentSelectionTests.Material).Count);
            Check.Equal(2,saved.Receipts.Count);

            // The same request must recover the committed projection without
            // replaying the notice or adding another payment/application.
            await Send(socket,1855,applyRequest,1901);await AppliedProjection(1901,false);
            await CashCartBarrier(socket,1902);
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            byte[] malformed=new PacketWriter().U8(3).U16(16).U32(EquipmentSelectionTests.Pants).I32(3).Bytes();
            await Send(socket,1854,malformed,1903);Check.Bytes([0,0,0],(await Expected(socket,1,1854,1903)).Body);
            byte[] wrongPart=new PacketWriter().U8(3).U16(14).U32(900014).I32(0).Bytes();
            await Send(socket,1854,wrongPart,1904);Check.Bytes([0,0,0],(await Expected(socket,1,1854,1904)).Body);
            await CashCartBarrier(socket,1905);
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));

            async Task AppliedProjection(ushort sequence,bool expectNotice)
            {
                var wallet=SelectionDeltaRows((await Expected(socket,0,14,sequence)).Body);
                Check.Equal(1,wallet.Count);Check.Equal(400u,BinaryPrimitives.ReadUInt32LittleEndian(wallet[0].AsSpan(6)));
                AssertSelectionWorn153((await Expected(socket,0,14,sequence)).Body);
                Check.Bytes([1],(await Expected(socket,1,1855,sequence)).Body);
                await Expected(socket,0,2,sequence);
                if(expectNotice)
                {
                    string local=SelectionNotice((await Expected(socket,0,488,sequence)).Body);
                    Check.Equal("装备圣者遴选属性已适用，当前属性已达到最高档位。",local);
                }
            }
        }
        await using(var cold=await Fixture.Create(folder,database,items:items,craft:catalog))
        {
            using var socket=await cold.Open();await Enter(socket);
            var restored=await cold.Store.ReadAssetsAsync(cold.Account,default);var row=EquipmentSelectionTests.Item(restored,EquipmentSelectionTests.Pants);
            Check.Equal(sourceIdentity,row.InstanceId);Check.Equal((byte)97,row.Attributes.Selection!.First);
            Check.True(LocalItemRules.Same(EquipmentSelectionTests.Item(saved,EquipmentSelectionTests.Pants),row));
            Check.Equal(400L,restored.Gold);Check.Equal(98u,EquipmentSelectionTests.Item(restored,EquipmentSelectionTests.Material).Count);
            await Send(socket,1855,applyRequest,1906);Check.Bytes([0,0,0],(await Expected(socket,1,1855,1906)).Body);
            await CashCartBarrier(socket,1907);
            Check.True(LocalItemRules.SameAssets(restored,await cold.Store.ReadAssetsAsync(cold.Account,default)));
        }
    }
    // Exercise the Host recipient queues with an eligible, independently owned online character.
    private sealed class CommittedSelection(LocalEquipmentCraftOutcome outcome):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("LocalEquipmentCraft",outcome with {Apply=false}));
    }
    private static async Task AssertPrivateSelection(LocalEquipmentCraftOutcome committed,GameSession observer,byte[] body)
    {
        await using var actor=new GameSession(8,new CommittedSelection(committed));
        int localNotices=0,observerFrames=0;
        var peer=new RouteContext(observer,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {TrySendBatch=(frames,current)=>{if(current())observerFrames+=frames.Count;return true;}};
        var context=new RouteContext(actor,(raw,_)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            if(frame.Class==0 && frame.Opcode==488)localNotices++;
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>[peer]};
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1855,1910,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        await LocalEquipmentCraftModule.Routes().Single(route=>route.Key.Opcode==1855).Value.HandleAsync(packet,context,default);
        Check.Equal(0,observerFrames);Check.Equal(1,localNotices);
    }
    private static Dictionary<ushort,byte[]> SelectionDeltaRows(byte[] body)
    {
        Check.Equal((byte)0,body[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));
        Check.Equal(3+153*count,body.Length);
        return Enumerable.Range(0,count).Select(index=>body.AsSpan(3+153*index,119).ToArray())
            .ToDictionary(row=>BinaryPrimitives.ReadUInt16LittleEndian(row));
    }
    private static void AssertSelectionWorn153(byte[] body)
    {
        Check.Equal(156,body.Length);Check.Equal((byte)3,body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        Check.Equal((ushort)16,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
        Check.Equal(EquipmentSelectionTests.Pants,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)));
        Check.Bytes(new byte[]{97,0,0,0},body.AsSpan(147,4).ToArray());
    }
    private static string SelectionNotice(byte[] body)
    {
        var reader=new PacketReader(body);Check.Equal((byte)0,reader.U8());
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string text=Encoding.GetEncoding(936).GetString(reader.Block(512));reader.End();return text;
    }
}
