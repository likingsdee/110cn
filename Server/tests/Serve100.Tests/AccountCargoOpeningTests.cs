using MySqlConnector;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class CashAccountCargoTests
{
    private static async Task OpeningStorage()
    {
        LocalAccountCargoPackets.Read([]);Check.Throws<ProtocolException>(()=>LocalAccountCargoPackets.Read([0]));
        Check.Bytes([1],LocalAccountCargoPackets.Accepted());
        var definition=LocalAccountCargoUpgradeCatalog.Parse(UpgradeTable);Check.Equal((byte)60,definition.RequiredLevel);
        Check.Equal(31,definition.Stages.Length);Check.Equal(100000u,definition.Stages[0].Gold);
        Check.Throws<InvalidDataException>(()=>LocalAccountCargoUpgradeCatalog.Parse(UpgradeTable.Replace("1 10000000 -1 0 100000 -1","1 10000000 -1 1 100000 -1")));
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET gold=10000000");f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var catalog=new Catalog();var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new NoPhysicalItems(),new FoundationExecutor());
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Apply(ushort seq,bool open)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalAccountCargoUpgradeCommand(seq,open),context,default);
            using var prepared=effect.Prepared;var result=prepared?.Success??effect;if(prepared?.Commit() is {} failure)result=failure;
            var outcome=(LocalCommerceOutcome)result.Outcome!;if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}return outcome;
        }
        Check.Equal(LocalCommerceStatus.Rejected,(await Apply(1,true)).Result);
        await f.Save(f.Account.Selected! with {Level=60});
        Check.Equal(LocalCommerceStatus.AccountCargoUpgraded,(await Apply(2,true)).Result);Check.Equal((ushort)1,f.Assets.AccountCargoCapacity);Check.Equal(9900000L,f.Assets.Gold);
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Apply(2,true)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalCommerceStatus.Rejected,(await Apply(3,true)).Result);Check.Equal(9900000L,f.Assets.Gold);
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_open_upgrade BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NEW.cargo_capacity=8 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic upgrade rollback';
                END IF;
            END
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Apply(4,false)).Result);var restored=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        Check.Equal((ushort)1,restored.AccountCargoCapacity);Check.Equal(9900000L,restored.Gold);
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_open_upgrade");Check.Equal(LocalCommerceStatus.AccountCargoUpgraded,(await Apply(5,false)).Result);
        Check.Equal((ushort)8,f.Assets.AccountCargoCapacity);Check.Equal(7900000L,f.Assets.Gold);Check.Equal(LocalCommerceStatus.Rejected,(await Apply(6,false)).Result);
        // Synthetic native material stage and full ordinary material owner.
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=16");f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        Check.Equal(LocalCommerceStatus.Rejected,(await Apply(7,false)).Result);
        var material=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,new string('A',64));
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(material,8000,new(0,0))],new());
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        await f.Save(f.Account.Selected! with {Level=1});
        Check.Equal(LocalCommerceStatus.AccountCargoUpgraded,(await Apply(8,false)).Result);Check.Equal((ushort)24,f.Assets.AccountCargoCapacity);
        Check.Equal(4000u,LocalItemRules.All(f.Assets).Single().Count);
        Check.Equal(LocalCommerceStatus.AccountCargoUpgraded,(await Apply(9,false)).Result);Check.Equal((ushort)32,f.Assets.AccountCargoCapacity);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        Check.Equal(7900000L,f.Assets.Gold);
        ushort first=f.Account.Selected!.Id;await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();f.Account=list.Proposed;}
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"CargoOpenAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();f.Account=create.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id!=first)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.Equal((ushort)32,f.Assets.AccountCargoCapacity);Check.Equal(0L,f.Assets.Gold);
        Check.Equal(LocalCommerceStatus.Rejected,(await Apply(10,true)).Result);
    }
}
internal static partial class CommerceIntegrationTests
{
    internal static async Task AccountCargoOpeningTcp()
    {
        string folder=Path.Combine(Program.Work,"account-opening-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);Sql(path,"UPDATE local_entry_characters SET gold=3000000,level=60");
        await using var f=await Fixture.Create(folder,path,commerce:new CashAccountCargoTests.Catalog(),items:new CashAccountCargoTests.NoPhysicalItems());
        using var socket=await f.Open();
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);await Until(socket,0,13);await Expected(socket,0,14,11);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);await Expected(socket,0,13,11);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
        await Send(socket,305,[],20);Check.Bytes([1],(await Expected(socket,1,305,20)).Body);await Expected(socket,0,13,20);
        Check.Bytes(Convert.FromHexString("0C0100000000000000"),(await Expected(socket,0,13,20)).Body);
        await Send(socket,306,[],21);Check.Bytes([1],(await Expected(socket,1,306,21)).Body);await Expected(socket,0,13,21);
        Check.Bytes(Convert.FromHexString("0C0800000000000000"),(await Expected(socket,0,13,21)).Body);
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(900000L,saved.Gold);Check.Equal((ushort)8,saved.AccountCargoCapacity);
        await Send(socket,305,[],22);Check.Equal((byte)0,(await Expected(socket,1,305,22)).Body[0]);await Expected(socket,0,488,22);
        Check.Equal(900000L,(await f.Store.ReadAssetsAsync(f.Account,default)).Gold);
    }
}
