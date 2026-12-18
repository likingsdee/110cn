using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> MagicSealCases()
    {
        yield return("Magic seal provisional policy excludes zero weights and duplicate options within quality bounds",MagicSealSampling);
    }

    private sealed class MagicSealItems : ILocalItemTemplates,ILocalMagicSealCatalog
    {
        public LocalItemTemplate? Get(uint id)=>new Items().Get(id);
        public LocalMagicSealDefinition? GetMagicSeal(uint id)=>id==20?MagicSealDefinition():null;
    }
    private static LocalMagicSealDefinition MagicSealDefinition()=>new(20,Hash,150,
        [new(1,1,2,2,10,40,[new(1,[new(15,1),new(16,1),new(25,0)])])],
        [new(1,10000),new(2,600),new(3,0)],[new(0.4,0.5,1)]);
    private static GameSession MagicSealOwner(MySqlStateStore store)=>new(8,
        new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(equipment:true),new MagicSealItems(),new LocalEntryExecutor(store,new Characters())));

    private static async Task MagicSealStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());LocalItemAsset committed;long gold;
        await using(var owner=MagicSealOwner(store))
        {
            await Enter(owner);
            var purchase=await Run(owner,new LocalNpcBuyCommand(650,20,0,1,2));Check.Equal(LocalCommerceStatus.Bought,purchase.Result);
            var before=await store.ReadAssetsAsync(Account(owner),default);var source=LocalItemRules.All(before).Single();
            Check.Equal(400L,before.Gold);Check.True(source.Attributes.MagicSeal is null);
            var command=new LocalMagicSealCommand(651,source.Slot,ushort.MaxValue);
            // Abort the actual equipment UPDATE inside the shared wallet/equipment transaction.
            Sql(path,"CREATE TRIGGER reject_magic_seal BEFORE UPDATE ON local_weapon_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.attributes_json USING utf8mb4),'$.MagicSeal') IS NOT NULL THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='magic seal rollback'; END IF; END");
            var failure=await Run(owner,command);Check.Equal(LocalCommerceStatus.PersistenceFailure,failure.Result);
            Check.Equal(before.Revision,Account(owner).Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_magic_seal");
            var success=await Run(owner,command);Check.Equal(LocalCommerceStatus.MagicSealRemoved,success.Result);
            committed=LocalItemRules.All(success.Assets!).Single();gold=success.Assets!.Gold;
            Check.Equal(250L,gold);Check.Equal(before.Cera,success.Assets.Cera);Check.Equal(before.Coin,success.Assets.Coin);
            Check.True(LocalItemRules.Same(source,committed with {Attributes=committed.Attributes with {MagicSeal=null}}));
            var state=committed.Attributes.MagicSeal??throw new InvalidDataException("Committed magic-seal state is absent");Check.Equal(150u,state.GoldCost);
            Check.Equal(Hash,state.ResourceHash);Check.Equal(1,state.PolicyVersion);AssertMagicSealOptions(state);
            Check.True(LocalItemRules.SameAssets(success.Assets,await store.ReadAssetsAsync(Account(owner),default)));
            long revision=Account(owner).Selected!.Revision;
            var replay=await Run(owner,command);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
            Check.Equal(revision,Account(owner).Selected!.Revision);Check.True(LocalItemRules.SameAssets(success.Assets,replay.Assets!));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalMagicSealCommand(652,source.Slot,ushort.MaxValue))).Result);
            Check.Equal(revision,Account(owner).Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(success.Assets,await store.ReadAssetsAsync(Account(owner),default)));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        // Recreate both repository and owner; only the test-owned database crosses this boundary.
        var restartedStore=(await path.RestartStoreAsync());await restartedStore.InitializeLocalEntryAsync(default);
        await using var restarted=MagicSealOwner(restartedStore);await Enter(restarted);
        var restored=await restartedStore.ReadAssetsAsync(Account(restarted),default);
        Check.Equal(gold,restored.Gold);Check.True(LocalItemRules.Same(committed,LocalItemRules.All(restored).Single()));
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(restarted,new LocalMagicSealCommand(651,committed.Slot,ushort.MaxValue))).Result);
        Check.True(LocalItemRules.SameAssets(restored,await restartedStore.ReadAssetsAsync(Account(restarted),default)));
    }

    private static async Task MagicSealGuards()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());await using var owner=MagicSealOwner(store);await Enter(owner);
        var bought=await Run(owner,new LocalNpcBuyCommand(660,20,0,1,2));Check.Equal(LocalCommerceStatus.Bought,bought.Result);
        var before=await store.ReadAssetsAsync(Account(owner),default);var account=Account(owner);var source=LocalItemRules.All(before).Single();
        var request=new LocalMagicSealCommand(661,source.Slot,ushort.MaxValue);var catalog=new MagicSealItems();
        var next=LocalMagicSealRules.Plan(account,before,request,catalog,_=>0);
        LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected!,next);
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.Plan(account,before with {Gold=149},request,catalog));
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,request with {ScrollSlot=0})).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,request with {Slot=64})).Result);
        foreach(var attributes in new[]{source.Attributes with {Locked=true},source.Attributes with {Reinforcement=1},source.Attributes with {ExpiresAt=1}})
        {
            var invalid=LocalItemRules.WithItems(before,[source with {Attributes=attributes}]);
            Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.Plan(account,invalid,request,catalog));
        }
        var opaque=LocalItemRules.WithItems(before,[source with {Raw119=source.Raw119.SetItem(0x47,1)}]);
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.Plan(account,opaque,request,catalog));
        foreach(var invalid in new[]{next with {Gold=before.Gold},next with {Gold=next.Gold-1},next with {Cera=next.Cera+1},next with {Coin=next.Coin+1}})
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected!,invalid));
        var unsealed=LocalItemRules.All(next).Single();
        foreach(var invalidRow in new[]{unsealed with {Attributes=unsealed.Attributes with {QualitySeed=source.Attributes.QualitySeed==1?2u:1u}},
            unsealed with {Attributes=unsealed.Attributes with {Durability=(ushort)(source.Attributes.Durability-1)}},
            unsealed with {Slot=(ushort)(unsealed.Slot+1)},unsealed with {Raw119=unsealed.Raw119.SetItem(6,(byte)(unsealed.Raw119[6]^1))},
            unsealed with {Detail=[1]}})
        {
            var invalid=LocalItemRules.WithItems(next,[invalidRow]);
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected!,invalid));
        }
        var second=source with {InstanceId=Guid.NewGuid(),Slot=(ushort)(source.Slot+1)};
        var twoBefore=LocalItemRules.WithItems(before,[source,second]);
        var twoAfter=LocalItemRules.WithItems(next,[unsealed,second with {Attributes=unsealed.Attributes}]) with {Gold=before.Gold-300};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,twoBefore,account.Selected!,twoAfter));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,next,account.Selected!,before));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected! with {Level=2},next));
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
    }

    private static Task MagicSealSampling()
    {
        var definition=MagicSealDefinition();
        foreach(Func<int,int> draw in new Func<int,int>[]{_=>0,n=>n-1})
        {
            var result=LocalMagicSealRules.Roll(definition,draw);AssertMagicSealOptions(result);
            Check.Equal(draw(256),(int)result.Seed);
        }
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.Roll(definition,_=>-1));
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.Roll(definition,n=>n));
        var exhausted=definition with {Tiers=[definition.Tiers[0] with {Groups=[new(1,[new(15,1)])]}]};
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.Roll(exhausted,_=>0));
        return Task.CompletedTask;
    }
    private static async Task MagicSealTcp()
    {
        string folder=Path.Combine(Program.Work,"magic-seal-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);byte[] core;
        await using(var fixture=await Fixture.Create(folder,database,commerce:CommerceTests.FixtureCatalog(equipment:true),items:new MagicSealItems()))
        {
            using(var socket=await fixture.Open())
            {
                await Enter(socket);
                await Send(socket,21,Convert.FromHexString("1400000000000000020000000100000000"),670);
                Check.Equal((byte)1,(await Expected(socket,1,21,670)).Body[0]);
                var bag=(await Expected(socket,0,13,670)).Body;
                Check.Equal(3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));core=bag.AsSpan(5+2*153,119).ToArray();
                Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(core));Check.Equal(20u,BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)));
                var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                foreach(var malformed in new[]{new byte[3],new byte[5]})
                {
                    await Send(socket,393,malformed,671);Check.Bytes([0,0,0],(await Expected(socket,1,393,671)).Body);
                    await CashCartBarrier(socket,672);
                    Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                }
                await Send(socket,393,[9,0,255,255],673);
                var update=(await Expected(socket,0,14,673)).Body;
                Check.Equal(309,update.Length);Check.Bytes([0,2,0],update[..3]);
                Check.Equal(250u,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(9)));
                Check.Bytes([1],(await Expected(socket,1,393,673)).Body);
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var state=LocalItemRules.All(saved).Single().Attributes.MagicSeal!;
                AssertMagicSealOptions(state);var expected=(byte[])core.Clone();expected[0x47]=2;
                var options=state.Options.ToArray();
                for(int i=0;i<options.Length;i++){expected[0x48+i]=options[i].Id;expected[0x4B+i]=options[i].FirstRatio;expected[0x4E+i]=options[i].SecondRatio;}
                expected[0x51]=state.Seed;expected[0x52]=255;Check.Bytes(expected,update.AsSpan(156,119).ToArray());core=expected;
                await Send(socket,393,[9,0,255,255],673);Check.Bytes(update,(await Expected(socket,0,14,673)).Body);
                Check.Bytes([1],(await Expected(socket,1,393,673)).Body);
                Check.Equal(saved.Revision,fixture.Account.Selected!.Revision);
                await Send(socket,393,[9,0,255,255],674);Check.Bytes([0,0,0],(await Expected(socket,1,393,674)).Body);
                await CashCartBarrier(socket,675);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            }
            using var reconnect=await fixture.Open();var restoredBag=(await Enter(reconnect)).Body;
            Check.Bytes(core,restoredBag.AsSpan(5+2*153,119).ToArray());Check.Equal(250u,BinaryPrimitives.ReadUInt32LittleEndian(restoredBag.AsSpan(11)));
        }
    }
    private static async Task InventorySortThenMagicSealTcp()
    {
        string folder=Path.Combine(Program.Work,"inventory-sort-magic-seal-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        await using var fixture=await Fixture.Create(folder,database,commerce:CommerceTests.FixtureCatalog(equipment:true),items:new MagicSealItems());
        using var socket=await fixture.Open();await Enter(socket);
        await Send(socket,21,Convert.FromHexString("1400000000000000020000000100000000"),680);
        Check.Equal((byte)1,(await Expected(socket,1,21,680)).Body[0]);await Expected(socket,0,13,680);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        foreach(ushort sequence in new ushort[]{681,681,682})
        {
            await Send(socket,20,Convert.FromHexString("06000000100018012000"),sequence);
            await Expected(socket,0,13,sequence);
            Check.Bytes(Convert.FromHexString("010400000008001000"),(await Expected(socket,1,20,sequence)).Body);
            await CashCartBarrier(socket,683);
            Check.Equal(before.Revision,fixture.Account.Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        }
        await Send(socket,393,[9,0,255,255],684);
        await Expected(socket,0,14,684);Check.Bytes([1],(await Expected(socket,1,393,684)).Body);
        Check.True(LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single().Attributes.MagicSeal is not null);
        await Send(socket,26,Convert.FromHexString("00FFFF01000000010900"),685);
        Check.Equal((byte)1,(await Expected(socket,1,26,685)).Body[0]);await Expected(socket,0,13,685);
        await CashCartBarrier(socket,686);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.True(!LocalItemRules.All(after).Any(row=>row.InstanceId==LocalItemRules.All(before).Single().InstanceId));
        Check.Equal(250L,after.Gold);
        using var db=Open(database);
        using var audit=new MySqlCommand("""
            SELECT COUNT(*) FROM local_inventory_audit WHERE action='Disassemble' AND location=0 AND slot=9
                AND before_uid=UNHEX(@uid) AND before_count=1 AND after_count=0
            """,db);
        audit.Parameters.AddWithValue("@uid",LocalItemRules.All(before).Single().InstanceId.ToString("N"));
        Check.Equal(1L,Convert.ToInt64(audit.ExecuteScalar()));
    }
    private static void AssertMagicSealOptions(LocalMagicSealState state)
    {
        var options=state.Options.ToArray();Check.Equal(2,options.Length);Check.Equal(2,options.Select(o=>o.Id).Distinct().Count());
        Check.True(options.All(o=>o.Id is 15 or 16 && o.FirstRatio is >=22 and <=25 && o.SecondRatio is >=22 and <=25));
    }
}
