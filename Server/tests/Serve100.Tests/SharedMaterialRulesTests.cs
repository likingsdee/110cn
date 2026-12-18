using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SharedMaterialRulesTests
{
    // Independent native mapping, not derived from the production Templates list.
    private static readonly (uint Id,ushort Slot)[] NativeSlots=[(3033,363),(3034,364),(3035,365),(3036,366),(3037,367),(3262,368),
        (10100115,369),(10100116,370),(10099773,371),(10099774,372),(10099775,373),(10158124,374)];
    private static LocalItemTemplate Template(uint id,uint limit=uint.MaxValue)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,limit,0,1,1,new string('A',64));
    private static LocalItemAsset Item(uint id,ushort slot,uint count=1,byte list=0,Guid? identity=null)
        =>new(identity??Guid.NewGuid(),Template(id),count,list,slot,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Fixture(params LocalItemAsset[] items)
    {
        var character=new LocalCharacter(1,0,"SharedRules",0,1,1,9,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),2,LocalEntryPhase.TownReady,[character],character,AssetRevision:7);
        return(account,new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=items.ToImmutableArray(),AccountRevision=7,AccountCargoCapacity=2,BagExpansion=0});
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared material exact twelve native grants bypass full bag and carrying weight",()=>Run(ExactSlotsAndFullBag));
        yield return("Shared material unsupported templates nonordinary grants and wrong fixed slots reject",()=>Run(Reject));
        yield return("Shared material legacy metadata merges without rewriting facts and occupied fixed slots reject atomically",()=>Run(LegacyMetadata));
        yield return("Shared material proof requires account revision and exact durable grant receipt replay",()=>Run(RevisionAndReceipt));
        yield return("Shared material imports bag personal account sources preserving first UID complete history and zero-change replay",()=>Run(Import));
        yield return("Shared material import retains locked expiry opaque detail incompatible and overflowing legacy rows",()=>Run(Preserve));
        yield return("Shared material prepared import persists retired source identities and fences their reuse after restart",ImportPersistence);
        yield return("Shared material independent full native13 and14 frames use exact363 and374 ordinary119 rows",()=>Run(Wire));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private sealed class WeightPolicy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>uint.MaxValue;
        public long ItemWeight(uint template)=>template==200?1:100000;
    }
    private static void ExactSlotsAndFullBag()
    {
        var regular=Template(200,1);var full=Enumerable.Range(121,32).Select(slot=>Item(200,(ushort)slot) with {Template=regular}).ToArray();
        var (account,before)=Fixture(full);before=before with {CarryLimits=new(new WeightPolicy(),32)};
        LocalAssetsRules.Validate(before,account);Check.Equal(32L,LocalAssetCarryingRules.Weight(before));
        foreach(var (id,slot) in NativeSlots){Check.True(LocalSharedMaterialRules.TrySlot(id,out ushort actual));Check.Equal(slot,actual);}
        foreach(uint id in new uint[]{0,uint.MaxValue,3038,3042,3263,10158125})Check.True(!LocalSharedMaterialRules.TrySlot(id,out _));
        var plan=LocalAssetMutations.PlanGrant(account,before,NativeSlots.Select(p=>new LocalAssetGrant(Template(p.Id),3,new(0,0))).ToArray());
        Check.Equal(44,plan.Items.Length);Check.Equal(32L,LocalAssetCarryingRules.Weight(plan));
        Check.True(full.All(old=>plan.Items.Any(next=>LocalItemRules.Same(old,next))));
        foreach(var (id,slot) in NativeSlots)
        {
            var row=plan.Items.Single(r=>r.Template.TemplateId==id);Check.Equal(slot,row.Slot);Check.Equal(3u,row.Count);
            Check.True(row.InstanceId==Guid.Empty && LocalSharedMaterialRules.IsShared(row));LocalItemRules.Validate(row,plan,pending:true);
        }
        LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected!,plan);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(regular,1,new(0,0))));
    }
    private static void Reject()
    {
        var (account,before)=Fixture();var valid=Template(3033);
        foreach(var invalid in new[]{valid with {Kind=LocalItemKind.Equipment,StackLimit=1,WornSlot=14,MaximumDurability=45},
            valid with {MinimumLevel=0},valid with {StackLimit=0},valid with {ResourceHash=new string('A',63)}})
            Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(invalid,1,new(0,0))));
        foreach(var attributes in new[]{new LocalItemAttributes(0,0,Locked:true),new LocalItemAttributes(0,0,ExpiresAt:4102444800),
            new LocalItemAttributes(0,0,Binding:1),new LocalItemAttributes(1,0)})
            Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(valid,1,attributes)));
        var opaque=new byte[119];opaque[50]=0xa5;
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(valid,1,new(0,0),ImmutableArray.CreateRange(opaque))));
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(valid,1,new(0,0),Detail:[0xaa])));
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(valid,0,new(0,0))));
        foreach(ushort slot in new ushort[]{345,354,362,364,375})Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(Item(3033,slot),before));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(Item(3038,363),before));
        var normal=LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Template(3038),1,new(0,0))).Items.Single();
        Check.Equal((ushort)121,normal.Slot);Check.True(!LocalSharedMaterialRules.IsShared(normal));
        var filled=before with {Items=[Item(3033,363,uint.MaxValue)]};
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,filled,new LocalAssetGrant(valid,1,new(0,0))));Check.Equal(uint.MaxValue,filled.Items.Single().Count);
    }
    private static void LegacyMetadata()
    {
        foreach(var (id,slot) in NativeSlots)
        {
            var original=Item(id,slot,633);var current=original.Template with {WeaponQualification=LocalWeaponQualification.None};
            var (account,before)=Fixture(original);
            var planned=LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(current,30,new(0,0)));
            Check.Equal(663U,planned.Items.Single().Count);
            Check.True(LocalItemRules.Same(original,planned.Items.Single() with {Count=original.Count}));
            Check.True(LocalSharedMaterialRules.Stack(original,original with {Template=current}));
            Check.True(LocalSharedMaterialRules.Stack(original with {Template=current},original));
            foreach(var incompatible in new[]{current with {ResourceHash=new('B',64)},current with {StackLimit=1000},
                current with {UsableJobs=2},current with {WeaponQualification=new(true,[new(0,12)])}})
            {
                Check.True(!LocalSharedMaterialRules.Stack(original,original with {Template=incompatible}));
                Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(incompatible,30,new(0,0))));
            }
            var full=before with {Items=[original with {Count=uint.MaxValue-10}]};
            Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(account,full,[],[new(current,30,new(0,0))],new(Gold:7),new("overflow","input","result")));
            Check.Equal(uint.MaxValue-10,full.Items.Single().Count);Check.True(full.Receipts.IsEmpty);Check.Equal(0L,full.Gold);
            Check.True(LocalItemRules.Same(original,before.Items.Single()));
        }
    }
    private static void RevisionAndReceipt()
    {
        var source=Item(3033,363,2);var (account,before)=Fixture(source);
        var receipt=new LocalRewardReceipt("shared:rule:source","frozen-input","frozen-result");
        var planned=LocalAssetMutations.PlanChange(account,before,[],[new(source.Template,3,new(0,0))],new(),receipt);
        // Independent committed facts: retained UID, five absolute units, account+1,
        // character+1 and exactly three granted units in the permanent receipt.
        var actual=planned with {Revision=10,AccountRevision=8,Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(receipt.Key,
            receipt with {Revision=10,Grants=[new(source.InstanceId,3033,0,363,3)]})};
        Check.Equal(source.InstanceId,actual.Items.Single().InstanceId);Check.Equal(5u,actual.Items.Single().Count);
        Check.True(LocalAssetsRules.MatchesMaterialization(before,planned,actual));
        Check.True(!LocalAssetsRules.MatchesMaterialization(before,planned,actual with {AccountRevision=7}));
        Check.True(!LocalAssetsRules.MatchesMaterialization(before,planned,actual with {Items=[actual.Items.Single() with {Count=6}]}));
        var published=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,actual);LocalAssetsRules.Validate(actual,published);
        Check.Equal(8L,published.AssetRevision);Check.Equal(10L,published.Selected!.Revision);
        var replay=LocalAssetMutations.PlanChange(published,actual,[],[new(source.Template,3,new(0,0))],new(),receipt);
        Check.True(ReferenceEquals(actual,replay));Check.Equal(5u,replay.Items.Single().Count);Check.Equal(8L,replay.AccountRevision);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(published,actual,[],[],new(),receipt with {Input="another-source"}));
    }
    private static LocalItemAsset WithEncodedHeader(LocalItemAsset row)
    {
        var raw=new byte[119];BinaryPrimitives.WriteUInt16LittleEndian(raw,row.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),row.Template.TemplateId);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),row.Count);
        return row with {Raw119=ImmutableArray.CreateRange(raw)};
    }
    private static void Import()
    {
        var bag=WithEncodedHeader(Item(3033,121,4));var personal=WithEncodedHeader(Item(3033,0,5,2));var cargo=WithEncodedHeader(Item(3033,0,6,12));
        var (account,before)=Fixture(bag,personal,cargo);var imported=LocalSharedMaterialRules.Import(account,before);
        var target=imported.Assets.Items.Single();Check.Equal(bag.InstanceId,target.InstanceId);Check.Equal((ushort)363,target.Slot);Check.Equal(15u,target.Count);
        Check.True(LocalItemRules.Bytes(bag.Raw119,target.Raw119));Check.Equal(3,imported.Character.Gameplay.SharedMaterialImports.Count);
        foreach(var source in new[]{bag,personal,cargo})
        {
            var history=imported.Character.Gameplay.SharedMaterialImports[source.InstanceId];Check.True(LocalItemRules.Same(source,history.Source));Check.Equal(bag.InstanceId,history.Target);
        }
        LocalSharedMaterialRules.ValidateImports(account.Selected!,imported.Character,before,imported.Assets);
        LocalAssetsRules.ValidateGameplayPlan(account,before,imported.Character,imported.Assets);
        var afterAccount=account with {Selected=imported.Character,Characters=[imported.Character]};var replay=LocalSharedMaterialRules.Import(afterAccount,imported.Assets);
        Check.True(ReferenceEquals(imported.Assets,replay.Assets));Check.True(ReferenceEquals(imported.Character,replay.Character));
        var increased=LocalAssetMutations.PlanGrant(afterAccount,imported.Assets,new LocalAssetGrant(target.Template,2,new(0,0)));
        Check.Equal(bag.InstanceId,increased.Items.Single().InstanceId);Check.Equal(17u,increased.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>LocalSharedMaterialRules.Import(afterAccount,imported.Assets with {Items=imported.Assets.Items.Add(personal)}));
        var tampered=imported.Character with {Gameplay=imported.Character.Gameplay with {SharedMaterialImports=imported.Character.Gameplay.SharedMaterialImports.SetItem(personal.InstanceId,
            new(personal with {Count=4},bag.InstanceId))}};
        Check.Throws<InvalidDataException>(()=>LocalSharedMaterialRules.ValidateImports(account.Selected!,tampered,before,imported.Assets));
    }
    private static void Preserve()
    {
        var opaque=new byte[119];opaque[50]=0xa5;
        var locked=Item(3033,121,3) with {Attributes=new(0,0,Locked:true)};
        var expired=Item(3034,122,3) with {Attributes=new(0,0,ExpiresAt:1)};
        var future=Item(3034,123,3) with {Attributes=new(0,0,ExpiresAt:4102444800)};
        var core=Item(3035,0,3,2) with {Raw119=ImmutableArray.CreateRange(opaque)};
        var detail=Item(3036,0,3,12) with {Detail=[0xaa,0xbb]};
        var full=Item(3037,367,uint.MaxValue);var overflow=Item(3037,124,3);
        var incompatible=Item(3033,363,2) with {Raw119=ImmutableArray.CreateRange(opaque)};var blocked=Item(3033,125,3);
        var ordinary=Item(3038,126,4);var eligible=Item(10100115,127,2);
        var keep=new[]{locked,expired,future,core,detail,full,overflow,incompatible,blocked,ordinary};
        var (account,before)=Fixture(keep.Append(eligible).ToArray());var imported=LocalSharedMaterialRules.Import(account,before);
        Check.True(keep.All(old=>imported.Assets.Items.Any(row=>LocalItemRules.Same(old,row))));
        Check.Equal(1,imported.Character.Gameplay.SharedMaterialImports.Count);
        Check.True(LocalItemRules.Same(eligible with {Slot=369},imported.Assets.Items.Single(r=>r.InstanceId==eligible.InstanceId)));
        LocalSharedMaterialRules.ValidateImports(account.Selected!,imported.Character,before,imported.Assets);
        LocalAssetsRules.ValidateGameplayPlan(account,before,imported.Character,imported.Assets);
    }
    private static byte[] GoldenRow(string prefix,bool opaque=false)
    {
        var row=new byte[153];Convert.FromHexString(prefix).CopyTo(row,0);if(opaque){row[50]=0xa5;row[118]=0x5a;}return row;
    }
    private static async Task ImportPersistence()
    {
        string path=Path.Combine(Program.Work,"shared-material-import-"+Guid.NewGuid().ToString("N")+".db");var store=new SqliteStateStore(path);
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareCreateAsync(account,"ImportRules",new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        // Seed a historical opened cargo before the immutable snapshot is read;
        // importing materials must not also simulate a free capacity purchase.
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString()))
        {db.Open();using var seed=db.CreateCommand();seed.CommandText="UPDATE local_entry_accounts SET cargo_capacity=2 WHERE account='local'";seed.ExecuteNonQuery();}
        var before=await store.ReadAssetsAsync(account,default);
        var legacy=before with {Items=[WithEncodedHeader(Item(3033,121,3) with {InstanceId=Guid.Empty}),
            WithEncodedHeader(Item(3033,0,4,2) with {InstanceId=Guid.Empty}),WithEncodedHeader(Item(3033,0,5,12) with {InstanceId=Guid.Empty})]};
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,legacy,default)){write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var first=before.Items.Single(r=>r.Location==0);var imported=LocalSharedMaterialRules.Import(account,before);
        using(var write=await store.PrepareGameplayChangeAsync(account,before,imported.Character,imported.Assets,default)){write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(first.InstanceId,before.Items.Single().InstanceId);Check.Equal(12u,before.Items.Single().Count);Check.Equal(2L,account.AssetRevision);
        using(var write=await new SqliteStateStore(path).PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        before=await store.ReadAssetsAsync(account,default);Check.Equal(3,account.Selected!.Gameplay.SharedMaterialImports.Count);
        var again=LocalSharedMaterialRules.Import(account,before);Check.True(ReferenceEquals(before,again.Assets));
        using(var unchanged=await store.PrepareGameplayChangeAsync(account,before,again.Character,again.Assets,default))
        {unchanged.Commit();Check.Equal(before.Revision,unchanged.ProposedAssets.Revision);Check.Equal(2L,unchanged.ProposedAccount.AssetRevision);}
        var retired=account.Selected.Gameplay.SharedMaterialImports.Values.First(r=>r.Source.InstanceId!=r.Target).Source;
        // An otherwise valid new row cannot reclaim a UID recorded by a completed import.
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString()))
        {
            db.Open();using var insert=db.CreateCommand();insert.CommandText="""
                INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES($id,$uid,$template,$count,0,121,$attributes,$raw,$detail);
                """;
            insert.Parameters.AddWithValue("$id",account.Selected.Id);insert.Parameters.AddWithValue("$uid",retired.InstanceId.ToString("N"));
            insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(retired.Template));insert.Parameters.AddWithValue("$count",(long)retired.Count);
            insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(retired.Attributes));insert.Parameters.AddWithValue("$raw",retired.Raw119.ToArray());insert.Parameters.AddWithValue("$detail",retired.Detail.ToArray());insert.ExecuteNonQuery();
        }
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default));
    }
    private static void Wire()
    {
        var raw=new byte[119];raw[50]=0xa5;raw[118]=0x5a;
        var crystal=new LocalBagItemView(363,3033,0x01020304,0,raw);var soul=new LocalBagItemView(374,10158124,7,0,new byte[119]);
        byte[] crystalRow=GoldenRow("6B01D90B000004030201",true),soulRow=GoldenRow("76012C009B0007000000");
        byte[] fullBody=[..Convert.FromHexString("0000000400"),..GoldenRow("000000000000BC020000"),..GoldenRow("01000100000002000000"),..crystalRow,..soulRow];
        byte[] updateBody=[..Convert.FromHexString("000200"),..crystalRow,..soulRow];
        byte[] fullFrame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,0x1234,fullBody);
        byte[] updateFrame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,0x1234,updateBody);
        Check.Bytes(fullBody,LocalAssetsPackets.OrdinaryBag(700,2,[soul,crystal]));Check.Bytes(updateBody,LocalAssetsPackets.OrdinaryBagUpdate(null,[soul,crystal]));
        Check.Bytes(fullFrame,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,0x1234,LocalAssetsPackets.OrdinaryBag(700,2,[soul,crystal])));
        Check.Bytes(updateFrame,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,0x1234,LocalAssetsPackets.OrdinaryBagUpdate(null,[soul,crystal])));
        var complete=PacketCodec.Decode(fullFrame,TransportKind.Game,PacketDirection.ServerToClient);var changed=PacketCodec.Decode(updateFrame,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort)13,complete.Opcode);Check.Equal((ushort)14,changed.Opcode);Check.Equal(633,fullFrame.Length);Check.Equal(325,updateFrame.Length);
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[crystal with {Slot=364}]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagUpdate(null,[soul with {TemplateId=10158125}]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[crystal with {Equipment=true}]));
    }
}
