using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentAssetsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in LocalTitleEnchantCoreTests.Cases())yield return test;
        yield return("Ordinary native equipment all slots swap preserve UID and reject wrong wearer legacy mapping and full bag",Rules);
        yield return("Ordinary native count1 empty bag to worn unequip preserves complete weapon and equipment facts and rejects invalid fields",ReverseRules);
        yield return("Ordinary native equipment conditional actor vector is independent and complete153 clears every slot",ActorVector);
        yield return("Mythology wear permits one swaps atomically and rejects a second while legacy unequip stays available",MythologyWear);
        yield return("Guild medal guardian gem C823 encodes four U16 sockets at Raw119 0x65..0x6c and enforces overwrite and duplicate group rules",MedalGuardianGem);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Ordinary native equipment MySQL wear swap rollback cold store and character switch retain complete rows",Storage);
        yield return("Ordinary native count1 reverse unequip MySQL disposal fault rollback and replacement owner preserve complete UID core and detail",ReverseStorage);
        yield return("Special shared transaction materializes complete identities serials and rolls allocator back",SpecialStorage);
        yield return("Shared town return clears only state with wallet profile receipt and rollback recovery",ReturnState);
        yield return("Ordinary native ring real TCP count1 wear reverse unequip replay rejection reload and character switch",Tcp);
        yield return("Guild medal guardian gem C823 MySQL route equips replays overwrites rejects duplicate group and survives cold read",MedalGuardianGemStorageAndRoute);
    }
    private static LocalItemTemplate Template(ushort slot=14,uint id=500,byte minimum=1,ushort jobs=1)
        =>new(id,LocalItemKind.Equipment,9,64,slot,1,45,minimum,jobs,new string('A',64)){WornSlotIsNative=true};
    private static LocalAssetMove Move(LocalItemAsset row,byte list,ushort slot,LocalItemAsset? target=null,ushort sequence=30)
        =>new(sequence,row.Location,row.Slot,row.Template.TemplateId,0,list,slot,target?.Template.TemplateId??0,0,uint.MaxValue,0,0);
    private static LocalItemAsset Item(LocalItemTemplate t,ushort slot,byte list=0)=>new(Guid.NewGuid(),t,1,list,slot,new(123,45),ImmutableArray.CreateRange(new byte[119]),[]);
    private static LocalAssetMove Reverse(LocalItemAsset worn,ushort bagSlot=10,ushort sequence=31)
        =>new(sequence,0,bagSlot,0,1,3,worn.Slot,worn.Template.TemplateId,0,uint.MaxValue,0,0);
    private static LocalAccountSnapshot Account()
    {var c=new LocalCharacter(1,0,"ARMOR",0,3,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,5,0,new string('A',64));return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);}
    private static Task MedalGuardianGem()
    {
        // Real captured C823 body: medal=100380058 (0x05FBAD9A), gemSlot=56 (0x0038), gem=90083 (0x00015FE3), socket=3.
        byte[] wire=[0x9A,0xAD,0xFB,0x05,0x38,0x00,0xE3,0x5F,0x01,0x00,0x03];
        var req=LocalMedalPackets.ReadEquipGem(wire);
        Check.Equal(100380058u,req.MedalTemplateId);Check.Equal((ushort)56,req.GemSlot);
        Check.Equal(90083u,req.GemTemplateId);Check.Equal((byte)3,req.SocketIndex);
        Check.True(LocalMedalPackets.EquipGemSucceeded().SequenceEqual(new byte[]{1}));
        Check.True(LocalMedalPackets.EquipGemRejected(0x114).SequenceEqual(new byte[]{0,0x14,0x01}));
        Check.Throws<ProtocolException>(()=>LocalMedalPackets.ReadEquipGem([0x9A,0xAD,0xFB,0x05,0x37,0x00,0xE3,0x5F,0x01,0x00,0x03]));
        Check.Throws<ProtocolException>(()=>LocalMedalPackets.ReadEquipGem([0x9A,0xAD,0xFB,0x05,0x38,0x00,0xE3,0x5F,0x01,0x00,0x04]));

        var medalTemplate=Template(32,100380058,1,1);
        static LocalItemTemplate GemTemplate(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64)){GuardianGem=true};
        var gem83=new LocalItemAsset(Guid.NewGuid(),GemTemplate(90083),2,LocalMedalInventory.Location,56,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var gem82=new LocalItemAsset(Guid.NewGuid(),GemTemplate(90082),1,LocalMedalInventory.Location,57,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var gem01=new LocalItemAsset(Guid.NewGuid(),GemTemplate(90001),1,LocalMedalInventory.Location,58,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var medal=Item(medalTemplate,32,3);
        var baseAccount=Account();
        var wornCharacter=baseAccount.Selected! with {Worn=[medal]};
        var account=baseAccount with {Selected=wornCharacter,Characters=[wornCharacter]};
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,wornCharacter.Id,0,[]) with {Items=[medal,gem83,gem82,gem01]};

        var plan1=LocalMedalGemRules.Plan(account,before,new(10,100380058,56,90083,3));
        LocalMedalGemRules.ValidatePlan(account,before,plan1);
        Check.Throws<InvalidDataException>(()=>LocalMedalGemRules.ValidatePlan(account,before,plan1 with {Character=wornCharacter}));
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan1.Character,plan1.Assets,socketedItems:[plan1.MedalInstanceId]);
        var medal1=plan1.Assets.Items.Single(x=>x.Location==3&&x.Slot==32);
        Check.Equal((ushort)(90083-89999),BinaryPrimitives.ReadUInt16LittleEndian(medal1.Raw119.AsSpan(0x65+6,2)));
        Check.True(LocalMedalGemRules.ReadSockets(medal1.Raw119).SequenceEqual(new uint[]{0,0,0,90083}));
        Check.Equal(1u,plan1.Assets.Items.Single(x=>x.Location==38&&x.Slot==56).Count);
        var wornPacket=LocalAssetsPackets.OrdinaryWornSet([LocalAssetsModule.ItemView(medal1)],true);
        Check.True(wornPacket.Length==3+14*153);

        // Same attribute group in a DIFFERENT socket must be rejected.
        var account1=account with {Selected=plan1.Character,Characters=[plan1.Character]};
        Check.Throws<InvalidDataException>(()=>LocalMedalGemRules.Plan(account1,plan1.Assets,new(11,100380058,57,90082,0)));

        // Overwriting the SAME socket with a same-group gem succeeds and deletes count-1 stack.
        var plan2=LocalMedalGemRules.Plan(account1,plan1.Assets,new(12,100380058,57,90082,3));
        LocalMedalGemRules.ValidatePlan(account1,plan1.Assets,plan2);
        var medal2=plan2.Assets.Items.Single(x=>x.Location==3&&x.Slot==32);
        Check.True(LocalMedalGemRules.ReadSockets(medal2.Raw119).SequenceEqual(new uint[]{0,0,0,90082}));
        Check.True(plan2.Assets.Items.All(x=>x.Location!=38||x.Slot!=57));

        // Different attribute group in socket 0 succeeds alongside socket 3.
        var account2=account1 with {Selected=plan2.Character,Characters=[plan2.Character]};
        var plan3=LocalMedalGemRules.Plan(account2,plan2.Assets,new(13,100380058,58,90001,0));
        LocalMedalGemRules.ValidatePlan(account2,plan2.Assets,plan3);
        var medal3=plan3.Assets.Items.Single(x=>x.Location==3&&x.Slot==32);
        Check.True(LocalMedalGemRules.ReadSockets(medal3.Raw119).SequenceEqual(new uint[]{90001,0,0,90082}));
        return Task.CompletedTask;
    }

    private static Task Rules()
    {
        var account=Account();var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]);
        foreach(ushort slot in LocalItemRules.OrdinaryWearSlots.Where(slot=>slot!=12))
        {
            // Slot 32 is a medal and uses native inventory list 38.
            byte bagList=slot==32?(byte)38:(byte)0;
            var a=Item(Template(slot),9,bagList);var b=Item(Template(slot,501),slot,3);
            var assets=before with {Items=[a,b]};var next=LocalAssetsRules.Plan(account,assets,Move(a,3,slot,b)).Next;
            Check.True(LocalItemRules.Same(a with {Location=3,Slot=slot},next.Items.Single(x=>x.InstanceId==a.InstanceId)));
            Check.True(LocalItemRules.Same(b with {Location=bagList,Slot=9},next.Items.Single(x=>x.InstanceId==b.InstanceId)));
            var actual=LocalAssetsRules.ProposedGameplayAccount(account,assets,account.Selected!,next);LocalAssetsRules.Validate(next,actual);
            Check.Equal(slot,actual.Selected!.Worn.Single().Slot);
        }
        var eligible=Item(Template(),9);var one=before with {Items=[eligible]};
        foreach(var t in new[]{Template(14,500,4),Template(14,500,1,2),Template(24),Template(12),Template() with {WornSlotIsNative=false}})
        {var row=eligible with {Template=t};Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before with {Items=[row]},Move(row,3,t.WornSlot)));}
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,one,Move(eligible,3,15)));
        var worn=eligible with {Location=3,Slot=14};var full=before with {Items=[worn,..Enumerable.Range(9,56).Select(s=>Item(Template(14,(uint)(600+s)),(ushort)s))]};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,full,Move(worn,0,ushort.MaxValue)));
        return Task.CompletedTask;
    }
    private static Task ReverseRules()
    {
        // Opaque fields and typed attributes belong to an existing instance;
        // this rule fixture does not model a grant of unsupported new details.
        byte[] raw=new byte[119];raw[50]=0xA5;raw[118]=0x5A;
        var emptyAccount=Account();var empty=new LocalAssetsSnapshot(emptyAccount.OwnerGuid,1,1,0,[]);
        foreach(ushort slot in LocalItemRules.OrdinaryWearSlots)
        foreach(bool mixed in new[]{false,true})
        {
            byte bagList=slot==32?(byte)38:(byte)0;
            ushort firstBagSlot=slot==32?(ushort)0:(ushort)9;
            var template=Template(slot,24002) with {Kind=slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,WornSlotIsNative=slot!=12};
            var worn=Item(template,slot,3) with {Attributes=new(123,44,4,5,0x83,12,42,1,4102444800),
                Raw119=ImmutableArray.CreateRange(raw),Detail=[0xAA,0xBB]};
            var before=LocalItemRules.WithItems(empty,mixed?[worn,Item(Template(14,501),11)]:[worn]);
            var character=emptyAccount.Selected! with {Weapon=before.Equipped,Worn=before.Worn};
            var account=emptyAccount with {Selected=character,Characters=[character]};
            var move=Reverse(worn) with {SourceList=bagList};var plan=LocalAssetsRules.Plan(account,before,move);
            Check.Equal(new LocalAssetMoveResult(bagList,10,1,3,slot),plan.Result);
            Check.True(LocalItemRules.Same(worn with {Location=bagList,Slot=10},LocalItemRules.All(plan.Next).Single(row=>row.InstanceId==worn.InstanceId)));
            Check.Equal(before.Revision+1,plan.Next.Revision);Check.Equal(before.AccountRevision,plan.Next.AccountRevision);
            Check.Equal(0,plan.Next.Worn.Length);Check.True(LocalItemRules.Same(worn,LocalItemRules.All(before).Single(row=>row.InstanceId==worn.InstanceId)));
            Check.True(LocalItemRules.SameQuantities(before,plan.Next));Check.Equal(before.Gold,plan.Next.Gold);Check.Equal(before.Coin,plan.Next.Coin);
            Check.Equal(before.Cera,plan.Next.Cera);Check.True(ReferenceEquals(before.Receipts,plan.Next.Receipts));
            var nextAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,character,plan.Next);LocalAssetsRules.Validate(plan.Next,nextAccount);
            Check.Equal(0,nextAccount.Selected!.Worn.Length);
            Check.Equal(0U,LocalAssetsRules.Plan(account,before,move with {Count=0}).Result.Count);
            var direct=LocalAssetsRules.Plan(account,before,Move(worn,bagList,ushort.MaxValue) with {Count=1});
            Check.True(LocalItemRules.Same(worn with {Location=bagList,Slot=firstBagSlot},LocalItemRules.All(direct.Next).Single(row=>row.InstanceId==worn.InstanceId)));
            foreach(var invalid in new[]{move with {SourceTemplate=24002},move with {SourceTemplate=uint.MaxValue},
                move with {DestinationTemplate=24003},move with {DestinationTemplate=uint.MaxValue},move with {DestinationStack=2},
                move with {Count=2},move with {SourceSlot=65},move with {SourceSlot=ushort.MaxValue},move with {ActorIndex=0},
                move with {State0=1},move with {State1=1},move with {SourceList=2}})
                Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,invalid));
            var lockedWorn=worn with {Attributes=worn.Attributes with {Locked=true}};
            var blocked=LocalItemRules.WithItems(empty,[lockedWorn]);var blockedCharacter=character with {Weapon=blocked.Equipped,Worn=blocked.Worn};
            var blockedAccount=account with {Selected=blockedCharacter,Characters=[blockedCharacter]};
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(blockedAccount,blocked,move));
            // Expiry forbids wearing, not removing: the worn instance must unequip.
            var expiredWorn=worn with {Attributes=worn.Attributes with {ExpiresAt=0}};
            var expired=LocalItemRules.WithItems(empty,[expiredWorn]);var expiredCharacter=character with {Weapon=expired.Equipped,Worn=expired.Worn};
            var expiredAccount=account with {Selected=expiredCharacter,Characters=[expiredCharacter]};
            Check.Equal(0,LocalAssetsRules.Plan(expiredAccount,expired,move).Next.Worn.Length);
            var bag=worn with {Location=bagList,Slot=11};var unrelated=LocalItemRules.WithItems(empty,[bag]);
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(emptyAccount,unrelated,move with {DestinationList=bagList,DestinationSlot=11}));
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(emptyAccount,empty,move));
        }
        return Task.CompletedTask;
    }
    private static Task MythologyWear()
    {
        var account=Account();var character=account.Selected! with {Level=100};account=account with {Selected=character,Characters=[character]};
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]);
        LocalItemAsset Mythic(ushort worn,uint id,ushort bag)
        {
            var state=new LocalMythologyState(new('B',64),3,1,2,3);
            return Item(Template(worn,id,100) with {MythologyHash=state.SourceHash,MythologyOptions=3},bag)
                with {Attributes=new(123,45){Mythology=state},Raw119=LocalMythologyRules.Raw(state)};
        }
        var coat=Mythic(14,700,9);var earring=Mythic(25,701,10);var replacement=Mythic(14,702,11);
        var before=empty with {Items=[coat,earring,replacement]};
        var worn=LocalAssetsRules.Plan(account,before,Move(coat,3,14)).Next;
        account=LocalAssetsRules.ProposedGameplayAccount(account,before,character,worn);character=account.Selected!;
        Check.Equal(1,worn.Worn.Length);
        foreach(uint count in new[]{0u,1u})
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,worn,Move(earring,3,25) with {Count=count}));
        // A swap that removes the old mythic in the same operation still leaves one equipped.
        var swap=LocalAssetsRules.Plan(account,worn,Move(replacement,3,14,coat)).Next;
        Check.Equal(replacement.InstanceId,swap.Worn.Single().InstanceId);
        LocalAssetsRules.ValidateGameplayPlan(account,worn,character,swap);
        // The storage proof must reject a caller that bypasses the move planner.
        var forged=LocalItemRules.WithItems(worn,LocalItemRules.All(worn).Select(row=>row.InstanceId==earring.InstanceId?row with {Location=3,Slot=25}:row));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,worn,character,forged));
        // Existing invalid saves remain readable, and removing gear can repair them.
        var legacyCharacter=character with {Worn=forged.Worn};var legacy=account with {Selected=legacyCharacter,Characters=[legacyCharacter]};
        LocalAssetsRules.Validate(forged,legacy);
        var removed=LocalAssetsRules.Plan(legacy,forged,Reverse(earring with {Location=3,Slot=25},10)).Next;
        Check.Equal(1,removed.Worn.Length);LocalAssetsRules.ValidateGameplayPlan(legacy,forged,legacyCharacter,removed);
        // Reverse exchanges must check the item that enters the worn source slot too.
        var ordinary=Item(Template(25,703),25,3);
        var reverseBefore=LocalItemRules.WithItems(worn,LocalItemRules.All(worn).Append(ordinary));
        var reverseCharacter=character with {Worn=reverseBefore.Worn};var reverseAccount=account with {Selected=reverseCharacter,Characters=[reverseCharacter]};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(reverseAccount,reverseBefore,Move(ordinary,0,earring.Slot,earring)));
        // Old snapshots have no variant metadata; matching prepared resource facts still
        // identify their rarity without rewriting the saved template or rolling attributes.
        LocalItemAsset Legacy(LocalItemAsset row)=>row with {Template=row.Template with {MythologyHash=null,MythologyOptions=0},
            Attributes=row.Attributes with {Mythology=null},Raw119=new byte[119].ToImmutableArray()};
        var oldCoat=Legacy(coat) with {Location=3,Slot=14};var oldEarring=Legacy(earring);
        var oldAssets=empty with {Items=[oldCoat,oldEarring]};var oldCharacter=character with {Worn=oldAssets.Worn,Revision=0};
        var oldAccount=account with {Selected=oldCharacter,Characters=[oldCharacter]};
        var templates=new MythologyTemplates([coat.Template,earring.Template]);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(oldAccount,oldAssets,Move(oldEarring,3,25),templates:templates));
        var oldForged=LocalItemRules.WithItems(oldAssets,[oldCoat,oldEarring with {Location=3,Slot=25}]);
        Check.Throws<InvalidDataException>(()=>LocalMythologyRules.ValidateNewWear(oldAssets,oldForged,templates));
        Check.True(LocalItemRules.Same(oldEarring,oldAssets.Items.Single(row=>row.InstanceId==oldEarring.InstanceId)));
        return Task.CompletedTask;
    }
    private sealed class MythologyTemplates(LocalItemTemplate[] templates):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>templates.SingleOrDefault(template=>template.TemplateId==id);}
    private static Task ActorVector()
    {
        byte[] raw=new byte[119];raw[18]=6;raw[0x27]=1;raw[0x3c]=2;raw[0x47]=1;
        Convert.FromHexString("01020304").CopyTo(raw,14);Convert.FromHexString("0A0B0C0D").CopyTo(raw,0x28);
        raw[0x30]=14;raw[0x32]=15;raw[0x34]=16;raw[0x36]=17;Convert.FromHexString("12131415").CopyTo(raw,0x38);
        Convert.FromHexString("161718191A1B1C1D").CopyTo(raw,0x3d);Convert.FromHexString("1E1F").CopyTo(raw,0x45);
        raw[0x48]=32;raw[0x4b]=33;raw[0x4e]=34;raw[0x51]=35;raw[0x52]=36;raw[0x53]=37;
        Convert.FromHexString("262728").CopyTo(raw,0x54);Convert.FromHexString("2A2B2C2D2E2F303132").CopyTo(raw,0x58);
        Convert.FromHexString("33343536").CopyTo(raw,0x61);Convert.FromHexString("3738393A3B3C3D3E").CopyTo(raw,0x65);
        raw[0x6d]=63;Convert.FromHexString("4041424344").CopyTo(raw,0x72);
        var row=new LocalEquipmentView(14,0x11223344,0x01234567,45,raw){Reinforcement=5,Forge=41,AmplificationType=0x83,AmplificationValue=0x0908};
        byte[] expected=Convert.FromHexString("0E4433221167452301052D00000000000102030406830809"
            +"010A0B0C0D0E0F10111213141502161718191A1B1C1D1E1F01202122232425262728"
            +"292A2B2C2D2E2F3031320400000033343536080000003738393A3B3C3D3E3F0500000040414243440000000000000000000000000400000000000000");
        Check.Equal(118,expected.Length);Check.Bytes(expected,LocalEquipmentPackets.ActorRow(row));
        Check.Equal(76,LocalEquipmentPackets.ActorRow(row with {Raw119=new byte[119]}).Length);
        // Slot9 linked appearance owns a bounded length block in summaries as well as actor rows.
        Check.Bytes(Convert.FromHexString("094433221100000000000403020102000000AABB0000000000"),
            LocalEquipmentPackets.Summary(row with {Slot=9,Raw119=new byte[119],LinkedTemplateId=0x01020304,LinkedRaw=[0xAA,0xBB]}));
        var malformed=(byte[])raw.Clone();malformed[0x27]=3;Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(row with {Raw119=malformed}));
        malformed=(byte[])raw.Clone();malformed[0x47]=4;Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(row with {Raw119=malformed}));
        var worn=LocalAssetsPackets.OrdinaryWornSet([new(14,500,123,45,new byte[119],true)]);
        Check.Equal(3+15*153,worn.Length);Check.Equal((ushort)15,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(1)));
        ushort[] projectedSlots=[12,13,14,15,16,17,18,19,20,21,22,23,24,25,32];
        for(int i=0;i<projectedSlots.Length;i++){ushort slot=projectedSlots[i];Check.Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(3+i*153)));
            Check.Equal(slot==14?500U:uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5+i*153)));}
        var offhandMedal=LocalAssetsPackets.OrdinaryWornSet([new(24,600,123,45,new byte[119],true),new(32,700,123,0,new byte[119],true)],compactMedal:true);
        Check.Equal(3+15*153,offhandMedal.Length);
        Check.Equal((ushort)15,BinaryPrimitives.ReadUInt16LittleEndian(offhandMedal.AsSpan(1)));
        return Task.CompletedTask;
    }
    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,LocalAccountSnapshot account)
        : IAsyncDisposable
    {
        internal MySqlStateStore Store { get; }=store;
        internal LocalAccountSnapshot Account { get; }=account;
        internal Task<MySqlConnection> OpenAsync()=>database.Factory.OpenAsync(default,dedicated:true);
        internal async Task<MySqlStateStore> ColdStoreAsync()
        {
            await database.Factory.ClearPoolAsync();
            return new MySqlStateStore(lease);
        }
        internal async Task ExecuteAsync(string sql)
        {
            await using var db=await OpenAsync();
            using var command=db.CreateCommand();
            command.CommandText=sql;
            await command.ExecuteNonQueryAsync();
        }
        internal async Task<long> ScalarAsync(string sql)
        {
            await using var db=await OpenAsync();
            using var command=db.CreateCommand();
            command.CommandText=sql;
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }
        public async ValueTask DisposeAsync()
        {
            try { await lease.DisposeAsync(); }
            finally { await database.DisposeAsync(); }
        }
    }
    private static async Task<Fixture> New()
    {
        var database=await MySqlTestDatabase.CreateAsync();
        MySqlWriteLease? lease=null;
        try
        {
            lease=await MySqlLocalEntryTests.Activate(database);
            var store=new MySqlStateStore(lease);
            await store.InitializeLocalEntryAsync(default);
            var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            for(int i=0;i<2;i++)
                account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"Armor"+(char)('A'+i),template,1,default));
            account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
                account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default));
            return new(database,lease,store,account);
        }
        catch
        {
            try { if(lease is not null)await lease.DisposeAsync(); }
            finally { await database.DisposeAsync(); }
            throw;
        }
    }
    private static async Task ExpectPrepareFault(Func<ValueTask<IPreparedLocalAssetsWrite>> prepare,string message)
    {
        try { using var unexpected=await prepare(); }
        catch(LocalEntryPersistenceException error)
        {
            Check.Equal("AssetsPrepare",error.Phase);
            Check.True(error.InnerException is MySqlException {Number:1644} fault && fault.Message==message);
            return;
        }
        throw new InvalidOperationException("Expected the MySQL trigger to reject the prepared write.");
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Write(MySqlStateStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalGameplayProfile? profile=null)
    {using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile??account.Selected.Gameplay},next,default);write.Commit();return(write.ProposedAccount,write.ProposedAssets);}
    private static async Task Storage()
    {
        await using var fixture=await New();var store=fixture.Store;var account=fixture.Account;
        var before=await store.ReadAssetsAsync(account,default);
        var result=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new(Template(),1,new(123,45)),new(Template(14,501),1,new(124,45))));
        account=result.Account;before=result.Assets;var first=before.Items[0];var second=before.Items[1];
        result=await Write(store,account,before,LocalAssetsRules.Plan(account,before,Move(first,3,14)).Next);account=result.Account;before=result.Assets;
        var plan=LocalAssetsRules.Plan(account,before,Move(second,3,14,first)).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,plan,default))Check.Equal(second.InstanceId,abandoned.ProposedAccount.Selected!.Worn.Single().InstanceId);
        Check.Equal(first.InstanceId,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Worn.Single().InstanceId);
        await fixture.ExecuteAsync("CREATE TRIGGER fail_wear BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='wear fault'");
        await ExpectPrepareFault(()=>store.PrepareAssetsAsync(account,before,plan,default),"wear fault");
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await fixture.ExecuteAsync("DROP TRIGGER fail_wear");
        result=await Write(store,account,before,plan);account=result.Account;
        var retired=account;store=await fixture.ColdStoreAsync();
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadLocalEntryAsync(retired.OwnerGuid,retired.Epoch,default));
        Check.Equal(second.InstanceId,account.Characters[0].Worn.Single().InstanceId);Check.Equal(0,account.Characters[1].Worn.Length);
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,default)){select.Commit();account=select.Proposed;}
        Check.Equal(0,(await store.ReadAssetsAsync(account,default)).Items.Length);
        using(var list=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        Check.True(LocalItemRules.SameAssets(result.Assets,await store.ReadAssetsAsync(account,default)));
        Check.True((await store.ReadOwnedItemTemplateIdsAsync(default)).SequenceEqual(new uint[]{500,501}));
    }
    private static async Task ReverseStorage()
    {
        await using var fixture=await New();var store=fixture.Store;var account=fixture.Account;
        var before=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Template(21,24002),1,new(123,45))));
        account=seeded.Account;Guid uid=seeded.Assets.Items.Single().InstanceId;
        byte[] raw=new byte[119];raw[50]=0xA5;raw[118]=0x5A;
        var attributes=new LocalItemAttributes(123,44,4,5,0x83,12,42,1,4102444800);
        // Prepare a preserved, fully populated existing row in this isolated
        // fixture. Production grants intentionally reject these special facts.
        await using(var db=await fixture.OpenAsync())using(var c=db.CreateCommand())
        {
            c.CommandText="UPDATE local_item_assets SET attributes_json=@attributes,raw119=@raw,detail=@detail WHERE instance_id=@uid";
            c.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(attributes));c.Parameters.AddWithValue("@raw",raw);
            c.Parameters.AddWithValue("@detail",new byte[]{0xAA,0xBB});c.Parameters.AddWithValue("@uid",Encoding.ASCII.GetBytes(uid.ToString("N")));
            Check.Equal(1,await c.ExecuteNonQueryAsync());
        }
        before=await store.ReadAssetsAsync(account,default);var row=before.Items.Single();
        var equipped=await Write(store,account,before,LocalAssetsRules.Plan(account,before,Move(row,3,21) with {Count=1}).Next);
        account=equipped.Account;before=equipped.Assets;row=before.Items.Single();var request=Reverse(row);
        var plan=LocalAssetsRules.Plan(account,before,request).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,plan,default))
            Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},abandoned.ProposedAssets.Items.Single()));
        await Unchanged();
        await fixture.ExecuteAsync("CREATE TRIGGER fail_reverse BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='reverse fault'");
        await ExpectPrepareFault(()=>store.PrepareAssetsAsync(account,before,plan,default),"reverse fault");
        await Unchanged();
        await fixture.ExecuteAsync("DROP TRIGGER fail_reverse");
        var zeroCountPlan=LocalAssetsRules.Plan(account,before,request with {Count=0}).Next;
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,request with {DestinationTemplate=24003}));
        await Unchanged();
        // A real zero-change prepare remains read-only and does not advance the lease revision.
        using(var unchanged=await store.PrepareAssetsAsync(account,before,before,default))
        {Check.Equal(before.Revision,unchanged.ProposedAssets.Revision);unchanged.Commit();}
        await Unchanged();
        using(var write=await store.PrepareAssetsAsync(account,before,plan,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(row.InstanceId,before.Items.Single().InstanceId);Check.Equal(row.Attributes,before.Items.Single().Attributes);
        Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},before.Items.Single()));
        Check.True(LocalItemRules.SameAssets(zeroCountPlan,before));Check.Equal(0,account.Selected!.Worn.Length);
        var retired=account;store=await fixture.ColdStoreAsync();
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadLocalEntryAsync(retired.OwnerGuid,retired.Epoch,default));
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        Check.Equal(0,account.Selected!.Worn.Length);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await using(var db=await fixture.OpenAsync())using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT instance_id,location,slot,`count`,attributes_json,raw119,detail FROM local_item_assets";
            await using var reader=await c.ExecuteReaderAsync();
            Check.True(await reader.ReadAsync());Check.Equal(uid.ToString("N"),Encoding.ASCII.GetString(reader.GetFieldValue<byte[]>(0)));
            Check.Equal(0L,reader.GetInt64(1));Check.Equal(10L,reader.GetInt64(2));Check.Equal(1L,reader.GetInt64(3));
            Check.Equal(attributes,JsonSerializer.Deserialize<LocalItemAttributes>(reader.GetFieldValue<byte[]>(4)));
            Check.Bytes(raw,reader.GetFieldValue<byte[]>(5));Check.Bytes([0xAA,0xBB],reader.GetFieldValue<byte[]>(6));Check.True(!await reader.ReadAsync());
        }
        async Task Unchanged()
        {
            var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal(before.Revision,saved.Selected!.Revision);Check.Equal(uid,saved.Selected.Worn.Single().InstanceId);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        }
    }
    private static LocalSpecialAssetGrant Pet()=>new(new(900,LocalSpecialItemKind.Pet,26,0,1,1,new string('A',64)),new(0,0),ImmutableArray.CreateRange(new byte[153]),
        Pet:new(Guid.Empty,0,"Pet",1,0,100,0,0,0,0,0));
    private static async Task SpecialStorage()
    {
        await using var fixture=await New();var store=fixture.Store;var account=fixture.Account;
        var before=await store.ReadAssetsAsync(account,default);
        var profile=LocalAssetMutations.PlanSpecialGrant(account.Selected!.Gameplay,Pet());
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile},before,default))
        {var row=abandoned.ProposedAccount.Selected!.Gameplay.SpecialAssets.Items.Single();Check.True(row.InstanceId!=Guid.Empty&&row.Pet!.DetailId!=Guid.Empty);Check.Equal(1U,row.Pet!.NativeSerial);}
        Check.Equal(1L,await fixture.ScalarAsync("SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'"));
        Check.Equal(0L,await fixture.ScalarAsync("SELECT COUNT(*) FROM local_asset_uid_registry"));
        var result=await Write(store,account,before,before,profile);account=result.Account;before=result.Assets;
        var pet=account.Selected!.Gameplay.SpecialAssets.Items.Single();Check.Equal(1U,pet.Pet!.NativeSerial);
        profile=LocalAssetMutations.PlanSpecialGrant(account.Selected.Gameplay,Pet());
        await fixture.ExecuteAsync("CREATE TRIGGER fail_special BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='special fault'");
        await ExpectPrepareFault(()=>store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile},before,default),"special fault");
        Check.Equal(2L,await fixture.ScalarAsync("SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'"));
        Check.Equal(2L,await fixture.ScalarAsync("SELECT COUNT(*) FROM local_asset_uid_registry"));
        await fixture.ExecuteAsync("DROP TRIGGER fail_special");
        result=await Write(store,account,before,before,profile);account=result.Account;
        Check.Equal(2U,account.Selected!.Gameplay.SpecialAssets.Items.Single(row=>row.InstanceId!=pet.InstanceId).Pet!.NativeSerial);
        store=await fixture.ColdStoreAsync();
        var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);Check.True(LocalSpecialAssetsRules.Same(pet,saved.Selected!.Gameplay.SpecialAssets.Items.Single(row=>row.InstanceId==pet.InstanceId)));
        Check.Equal(3L,await fixture.ScalarAsync("SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'"));
        Check.Equal(4L,await fixture.ScalarAsync("SELECT COUNT(*) FROM local_asset_uid_registry"));
        Check.True((await store.ReadOwnedItemTemplateIdsAsync(default)).SequenceEqual(new uint[]{900}));
        var stolen=saved.Selected.Gameplay with {SpecialAssets=saved.Selected.Gameplay.SpecialAssets with {Items=[pet with {InstanceId=Guid.NewGuid(),Pet=pet.Pet with {DetailId=Guid.NewGuid()}}]}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var failed=await store.PrepareGameplayChangeAsync(account,result.Assets,account.Selected! with {Gameplay=stolen},result.Assets,default);});
    }
    private static async Task ReturnState()
    {
        await using var fixture=await New();var store=fixture.Store;var account=fixture.Account;
        var before=await store.ReadAssetsAsync(account,default);
        var result=await Write(store,account,before,LocalAssetMutations.PlanChange(account,before,[],[],new(Coin:1-before.Coin)));account=result.Account;
        var entered=account.Selected! with {State=3,Revision=checked(account.Selected.Revision+1)};
        using(var position=await store.PrepareSaveAsync(account,account with {Selected=entered,Characters=account.Characters.Select(c=>c.Id==entered.Id?entered:c).ToImmutableArray()},false,default))
        {position.Commit();account=position.Proposed;}
        before=await store.ReadAssetsAsync(account,default);var receipt=new LocalRewardReceipt("return:run7:room1:death1","source:exact","result:exact");
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Coin:-1),receipt);
        var character=account.Selected! with {State=0,Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=100,Mp=80}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await store.PrepareGameplayChangeAsync(account,before,character with {State=2},next,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await store.PrepareGameplayChangeAsync(account,before,character with {X=451},next,default);});
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,character,next,default))Check.Equal((byte)0,abandoned.ProposedAccount.Selected!.State);
        Check.Equal((byte)3,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.State);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await fixture.ExecuteAsync("CREATE TRIGGER fail_return BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='return fault'");
        await ExpectPrepareFault(()=>store.PrepareGameplayChangeAsync(account,before,character,next,default),"return fault");
        Check.Equal((byte)3,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.State);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await fixture.ExecuteAsync("DROP TRIGGER fail_return");
        using(var write=await store.PrepareGameplayChangeAsync(account,before,character,next,default)){write.Commit();account=write.ProposedAccount;}
        store=await fixture.ColdStoreAsync();
        var restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);var actual=await store.ReadAssetsAsync(restored,default);
        Check.Equal((byte)0,restored.Selected!.State);Check.Equal(100U,restored.Selected.Gameplay.Progression.Hp);Check.Equal(0L,actual.Coin);
        Check.True(actual.Receipts.ContainsKey(receipt.Key));Check.Equal(character.X,restored.Selected.X);Check.Equal(character.Y,restored.Selected.Y);
    }
    private static byte[] Body(LocalAssetMove m)=>new PacketWriter(28).U8(m.SourceList).U16(m.SourceSlot).U32(m.SourceTemplate).U32(m.Count)
        .U8(m.DestinationList).U16(m.DestinationSlot).U32(m.DestinationTemplate).U32(m.DestinationStack).U32(m.ActorIndex).U8(m.State0).U8(m.State1).Bytes();
    private static async Task Tcp()
    {
        await using var fixture=await New();var store=fixture.Store;var account=fixture.Account;
        var assets=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,assets,LocalAssetsRules.PlanGrant(account,assets,new LocalAssetGrant(Template(21,24002),1,new(123,45))));
        string trace=Path.Combine(Program.Work,"native-equipment-"+Guid.NewGuid().ToString("N")+".frames.jsonl");
        Guid uid=seeded.Assets.Items.Single().InstanceId;var sink=new JsonLinesDiagnosticSink(trace);TcpServer? server=null;var sessions=new List<GameSession>();
        using var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
        await using var diagnostic=sink;
        await using var listener=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalAssetsModule.Routes(entry.Routes()),false),sink,NullLogger.Instance,
            ()=>{var owner=new GameSession(8,new ChannelEntryExecutor(new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()))));sessions.Add(owner);return owner;},entry);
        server=listener;await listener.StartAsync();
        using var socket=await Connect();await Enter(socket,0);var owner=sessions.Last();var before=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);var row=before.Items.Single();
        var equip=Move(row,3,21) with {Count=1};await LocalEntryTests.Send(socket,19,Body(equip),30);
        await CheckMove(socket,30,24002,Convert.FromHexString("0100090001000000031500"));long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        Check.Equal(uid,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Single().InstanceId);
        await LocalEntryTests.Send(socket,19,Body(equip),30);await CheckMove(socket,30,24002,Convert.FromHexString("0100090001000000031500"));
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        using var replacement=await Connect();await Enter(replacement,1);Check.Equal(0,sessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Length);
        using var restored=await Connect();await Enter(restored,0);owner=sessions.Last();Check.Equal(uid,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Single().InstanceId);
        before=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);row=before.Items.Single();
        var reverse=Reverse(row);var wrong=reverse with {DestinationTemplate=24003};
        await LocalEntryTests.Send(restored,19,Body(wrong),31);var rejected=await LocalEntryTests.ReadExpected(restored,1,19,31);
        Check.Bytes(Convert.FromHexString("000400000300000000"),rejected.Body);
        byte[] emptyBagSlot=new byte[156];
        Convert.FromHexString("0001000A00FFFFFFFF").CopyTo(emptyBagSlot,0);
        Check.Bytes(emptyBagSlot,(await LocalEntryTests.ReadExpected(restored,0,14,31)).Body);
        byte[] wornRing=new byte[156];
        Convert.FromHexString("0301001500C25D00007B000000").CopyTo(wornRing,0);
        Check.Bytes(wornRing,(await LocalEntryTests.ReadExpected(restored,0,14,31)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        // Independent synthetic request: empty list0/slot10, count1, worn
        // list3/ring21. Keep request and success expectations independent of builders.
        byte[] reverseBody=Convert.FromHexString("000A000000000001000000031500C25D000000000000FFFFFFFF0000");
        await LocalEntryTests.Send(restored,19,reverseBody,32);await CheckMove(restored,32,uint.MaxValue,Convert.FromHexString("01000A0001000000031500"));
        var moved=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},moved.Items.Single()));Check.Equal(uid,moved.Items.Single().InstanceId);
        revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await LocalEntryTests.Send(restored,19,reverseBody,32);await CheckMove(restored,32,uint.MaxValue,Convert.FromHexString("01000A0001000000031500"));
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(moved,await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        using var reloaded=await Connect();await Enter(reloaded,0);owner=sessions.Last();
        Check.Equal(0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Length);
        var cold=await fixture.ColdStoreAsync();
        Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},(await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)).Items.Single()));
        async Task<Socket> Connect(){var s=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await s.ConnectAsync(IPAddress.Loopback,server.GamePort);await LocalEntryTests.ReadLogin(s,server.GamePort);return s;}
        async Task Enter(Socket s,ushort index)
        {await LocalEntryTests.List(s);await LocalEntryTests.Send(s,4,[(byte)index,0],10);await Until(s,0,1378);await LocalEntryTests.Send(s,143,Convert.FromHexString("002400000001"),11);await Until(s,0,13);
            await LocalEntryTests.ReadExpected(s,0,14,11);await LocalEntryTests.ReadExpected(s,0,53,11);CommerceIntegrationTests.AssertMileageSnapshot((await LocalEntryTests.ReadExpected(s,0,413,11)).Body);await LocalEntryTests.ReadExpected(s,0,13,11);
            // Entry clears both native Weiyang containers before the town-load request.
            Check.Bytes([47,0,0],(await LocalEntryTests.ReadExpected(s,0,13,11)).Body);
            Check.Bytes([48,0,0],(await LocalEntryTests.ReadExpected(s,0,13,11)).Body);
            await LocalEntryTests.Send(s,120,[],12);await LocalEntryTests.ReadExpected(s,1,120,12);await LocalEntryTests.ReadExpected(s,0,2,12);}
        async Task CheckMove(Socket s,ushort sequence,uint template,byte[]? expectedAck=null)
        {var ack=await LocalEntryTests.ReadExpected(s,1,19,sequence);if(expectedAck is not null)Check.Bytes(expectedAck,ack.Body);
            var bag=await LocalEntryTests.ReadExpected(s,0,13,sequence);Check.Equal((byte)0,bag.Body[0]);
            Check.Equal((ushort)(template==uint.MaxValue?3:2),BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));
            if(template==uint.MaxValue)
            {
                // Native slot21 rings expose zero durability; the saved synthetic45 is preserved by the row equality checks.
                byte[] expected=new byte[153];Convert.FromHexString("0A00C25D00007B000000000000").CopyTo(expected,0);
                Check.Bytes(expected,bag.Body.AsSpan(5+2*153,153).ToArray());
            }
            var worn=await LocalEntryTests.ReadExpected(s,0,14,sequence);
            Check.Equal(3+15*153,worn.Body.Length);Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(worn.Body.AsSpan(5+9*153)));await LocalEntryTests.ReadExpected(s,0,2,sequence);}
        async Task<WirePacket> Until(Socket s,byte cls,ushort op){for(int i=0;i<25;i++){var p=await LocalEntryTests.Read(s);if(p.Class==cls&&p.Opcode==op)return p;}throw new IOException("Expected equipment frame absent");}
    }

    private sealed record SeedStateCommand(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record SeedStateOutcome(ImmutableArray<IModuleState> States) : IModuleOutcome
    {
        public string Status=>"Seeded";
        public ImmutableArray<IModuleState> StateChanges=>States;
    }
    private sealed class SeedStateExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SeedStateCommand seed?ValueTask.FromResult(new CommandEffect("Seed",new SeedStateOutcome(seed.States))):inner.ExecuteAsync(command,context,token);
    }

    private static async Task MedalGuardianGemStorageAndRoute()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await New();var store=fixture.Store;var account=fixture.Account;
        var before=await store.ReadAssetsAsync(account,token);

        var medalTemplate=Template(32,100380058,1,1);
        static LocalItemTemplate GemTemplate(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64)){GuardianGem=true};
        var seeded=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,
            new(medalTemplate,1,new(123,45)),
            new(GemTemplate(90083),2,new(0,0)),
            new(GemTemplate(90082),1,new(0,0)),
            new(GemTemplate(90001),1,new(0,0))));
        account=seeded.Account;before=seeded.Assets;
        var medalBag=before.Items.Single(x=>x.Template.TemplateId==100380058);
        var equipped=await Write(store,account,before,LocalAssetsRules.Plan(account,before,Move(medalBag,3,32)).Next);
        account=equipped.Account;before=equipped.Assets;

        var handler=LocalRevivalModule.Routes(LocalMedalGemModule.Routes()).Single(r=>r.Key.Opcode==LocalMedalPackets.EquipGemOpcode).Value;
        await using var session=new GameSession(4,new SeedStateExecutor(new LocalMedalGemExecutor(store,store,new FoundationExecutor())));
        // Rebind session owner to the actual GameSession.Id so LocalEntryRules.Owns succeeds.
        using(var login=await store.PrepareLoginAsync(session.Id,token))
        {
            login.Commit();
            var reowned=login.Proposed;
            using var select=await store.PrepareSaveAsync(reowned,reowned with {Phase=LocalEntryPhase.TownReady,Selected=reowned.Characters[0]},false,token);
            select.Commit();
            account=select.Proposed;
        }
        before=await store.ReadAssetsAsync(account,token);
        await session.SubmitAsync(new SeedStateCommand([account,before]),token);

        var sent=new List<WirePacket>();
        var ctx=new RouteContext(session,(frame,_)=>{sent.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        static WirePacket EquipPacket(ushort seq,uint medalId,ushort gemSlot,uint gemId,byte socket)
            =>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,LocalMedalPackets.EquipGemOpcode,seq,
                new PacketWriter(11).U32(medalId).U16(gemSlot).U32(gemId).U8(socket).Bytes()),TransportKind.Game,PacketDirection.ClientToServer);

        var stepTimeout=TimeSpan.FromSeconds(5);
        // 1. Equip gem 90083 (slot 56, count 2 -> 1) into socket 3.
        var res1=await handler.HandleAsync(EquipPacket(10,100380058,56,90083,3),ctx,token).AsTask().WaitAsync(stepTimeout,token);
        Check.Equal("LocalMedalGemEquipped",res1.Outcome);
        Check.True(sent.Count>=4);
        Check.Equal((ushort)13,sent[0].Opcode);
        Check.Equal((ushort)14,sent[1].Opcode);
        Check.Equal(LocalMedalPackets.EquipGemOpcode,sent[2].Opcode);
        Check.Bytes([1],sent[2].Body);
        Check.Equal((ushort)2,sent[3].Opcode);

        // 2. Immediate replay with same sequence returns success without consuming another gem.
        long rev1=session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        sent.Clear();
        var replay=await handler.HandleAsync(EquipPacket(10,100380058,56,90083,3),ctx,token).AsTask().WaitAsync(stepTimeout,token);
        Check.Equal("LocalMedalGemReplay",replay.Outcome);
        Check.Equal(1,sent.Count);Check.Bytes([1],sent[0].Body);
        Check.Equal(rev1,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);

        // 3. Same attribute group (90082) in a different socket (0) is rejected with DuplicateGemTypeError (0x114).
        sent.Clear();
        var dup=await handler.HandleAsync(EquipPacket(11,100380058,57,90082,0),ctx,token).AsTask().WaitAsync(stepTimeout,token);
        Check.Equal("LocalMedalGemRejected",dup.Outcome);
        Check.Equal(1,sent.Count);Check.Bytes([0,0x14,0x01],sent[0].Body);
        Check.Equal(rev1,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);

        // 4. Overwrite socket 3 with 90082 (deletes count-1 stack), then equip 90001 into socket 0.
        sent.Clear();
        var res2=await handler.HandleAsync(EquipPacket(12,100380058,57,90082,3),ctx,token).AsTask().WaitAsync(stepTimeout,token);
        Check.Equal("LocalMedalGemEquipped",res2.Outcome);
        sent.Clear();
        var res3=await handler.HandleAsync(EquipPacket(13,100380058,58,90001,0),ctx,token).AsTask().WaitAsync(stepTimeout,token);
        Check.Equal("LocalMedalGemEquipped",res3.Outcome);

        // 5. Cold store readback verifies persisted Raw119[0x65..0x6c] sockets and consumed stacks.
        var finalAccount=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await fixture.ColdStoreAsync();
        var loadedAccount=await cold.ReadLocalEntryAsync(finalAccount.OwnerGuid,finalAccount.Epoch,token);
        var loadedAssets=await cold.ReadAssetsAsync(loadedAccount,token);
        var savedMedal=loadedAssets.Items.Single(x=>x.Location==3&&x.Slot==32);
        Check.True(LocalMedalGemRules.ReadSockets(savedMedal.Raw119).SequenceEqual(new uint[]{90001,0,0,90082}));
        Check.Equal(1u,loadedAssets.Items.Single(x=>x.Location==38&&x.Slot==56).Count);
        Check.True(loadedAssets.Items.All(x=>x.Location!=38||x.Slot is not (57 or 58)));

        // 6. Stale assets snapshot from another character must not poison ReadAssetsAsync receipt candidate.
        var staleAssets=loadedAssets with {CharacterId=loadedAccount.Characters[1].Id};
        await session.SubmitAsync(new SeedStateCommand([loadedAccount,staleAssets]),token);
        sent.Clear();
        var afterSwitch=await handler.HandleAsync(EquipPacket(14,100380058,56,90083,3),ctx,token).AsTask().WaitAsync(stepTimeout,token);
        Check.Equal("LocalMedalGemEquipped",afterSwitch.Outcome);
        var reloadedAfter=await cold.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,token);
        Check.True(LocalMedalGemRules.ReadSockets(reloadedAfter.Items.Single(x=>x.Location==3&&x.Slot==32).Raw119).SequenceEqual(new uint[]{90001,0,0,90083}));
        Check.True(reloadedAfter.Items.All(x=>x.Location!=38||x.Slot!=56));
    }
}
