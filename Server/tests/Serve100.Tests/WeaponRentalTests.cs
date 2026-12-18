using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Host;

namespace Serve100.Tests;

internal static class WeaponRentalTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
    internal sealed class Catalog:ILocalWeaponRentalCatalog,ILocalItemTemplates
    {
        public uint MaximumPoints=>400;
        public uint GoldPerPoint=>100;
        public IReadOnlySet<uint> ExcludedDungeons=>ImmutableHashSet.Create(18u);
        public LocalItemTemplate Weapon=>new(123,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('A',64))
            {PvfGiftItem=true,RentalWeapon=true,RelativeLifetimeSeconds=86400,WeaponQualification=LocalWeaponQualification.None};
        public LocalWeaponRentalOffer Resolve(byte job,byte level,uint template)=>job==0&&template==123
            ?new(0,2,123,3,1,100,7,3,Weapon):throw new InvalidDataException("Wrong rental job or template");
        public LocalItemTemplate? Template(uint id)=>id==123?Weapon:null;
        public LocalItemTemplate? Get(uint id)=>Template(id);
    }
    private sealed class Repair:ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter c,uint npc){}
        public void RequireRepair(LocalCharacter c,uint source){if(source!=ushort.MaxValue)throw new InvalidDataException();}
        public LocalEquipmentRepairDefinition? FindRepair(uint id)=>id==123?new(123,new('A',64),12,100,45,0.001f){SupportsCrafted=true}:null;
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon rental native C993 C994 N976 complete synthetic widths and ACK vectors",Packets);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Weapon rental atomic point payment grant replay cold reload and expired worn retirement",Purchase);
        yield return("Weapon rental MySQL maintenance upgrades a stopped database once and rejects a missing marked balance",Migration);
        yield return("Weapon rental rejects unproved points grants stale owner and SQL rollback",Refusals);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Weapon rental actual PVF all job lists prepared intact with carrying metadata and native gear cores",Resources);}
    private static Task Resources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalWeaponRentalCatalog(pvf);Check.Equal(580,catalog.Prepare());
        Check.Equal(400u,catalog.MaximumPoints);Check.Equal(100000u,catalog.GoldPerPoint);
        var templates=new LocalPvfItemTemplates(pvf);templates.RegisterGiftTemplates(catalog.PreparedTemplates);
        // Startup scans already-owned rental IDs through the generic gift dependency catalog.
        var gifts=new LocalPvfGiftBoxCatalog(pvf);gifts.Prepare(catalog.PreparedTemplates.Select(t=>t.TemplateId));
        templates.RegisterGiftTemplates(gifts.Templates.Values);
        var ordinary=gifts.Templates.Values.First(t=>catalog.Template(t.TemplateId) is not null);
        Check.True(templates.Get(ordinary.TemplateId)!.RentalWeapon);
        Check.Equal(86400u,templates.Get(ordinary.TemplateId)!.RelativeLifetimeSeconds);
        Check.Throws<InvalidDataException>(()=>templates.RegisterGiftTemplates([ordinary with {ResourceHash=new('F',64)}]));
        var carry=new LocalPlayerMailPolicy(pvf,templates);carry.Prepare(templates.PreparedTemplateIds);
        foreach(var t in catalog.PreparedTemplates)
        {
            Check.True(t.RentalWeapon&&t.Kind==LocalItemKind.Weapon&&t.PvfGiftItem);
            Check.Equal(86400u,t.RelativeLifetimeSeconds);Check.True(t.WeaponQualification.Verified);
            Check.True(carry.ItemWeight(t.TemplateId)>=0);
        }
        Check.Equal(5u,catalog.Resolve(0,28,401000036).Points);
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(0,28,401000039));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(2,28,401000036));
        return Task.CompletedTask;
    }
    private static Task Packets()
    {
        var rent=LocalWeaponRentalPackets.Read(Convert.FromHexString("102030405060708090A0B0C0D07B00000000000000"));
        Check.Equal(123u,rent.Value);Check.Equal(0u,rent.Argument);
        Check.Bytes(Convert.FromHexString("102030405060708090A0B0C0D0"),rent.NativePrefix.ToArray());
        var charge=LocalWeaponRentalPackets.Read(Convert.FromHexString("FFEEDDCCBBAA998877665544330100000003000000"));
        Check.Equal(1u,charge.Value);Check.Equal(3u,charge.Argument);
        foreach(int n in new[]{0,1,7,8,9,13,16,20,22,34})Check.Throws<ProtocolException>(()=>LocalWeaponRentalPackets.Read(new byte[n]));
        Check.Bytes(Convert.FromHexString("03000000010000007B0000000022E06B"),LocalWeaponRentalPackets.State(3,[(123,1809850880)]));
        Check.Bytes(Convert.FromHexString("0100000000"),LocalWeaponRentalPackets.Accepted(993,3));
        Check.Bytes(Convert.FromHexString("01010000000100000003000000"),LocalWeaponRentalPackets.Accepted(994,3));
        return Task.CompletedTask;
    }
    private static async Task<LocalWeaponRentalOutcome> Run(LocalGmGameTests.Fixture f,LocalWeaponRentalCommand command)
        =>(LocalWeaponRentalOutcome)f.Apply(await new LocalWeaponRentalExecutor(f.AssetsStore,new Catalog(),new FoundationExecutor(),()=>Now)
            .ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task Seed(LocalGmGameTests.Fixture f)
        =>await f.Save(f.Account.Selected!,f.Assets with {Gold=1000});
    private static async Task Purchase()
    {
        await using var f=await LocalGmGameTests.NewMySql();await Seed(f);var initial=f.Assets;
        var charge=new LocalWeaponRentalCommand(994,1,5,"charge");var result=await Run(f,charge);
        Check.True(result.Result==LocalWeaponRentalStatus.Accepted,result.Reason??result.Status);
        Check.Equal(5u,f.Assets.RentalPoints);Check.Equal(500L,f.Assets.Gold);
        Check.Equal(LocalWeaponRentalStatus.Replay,(await Run(f,charge)).Result);await f.ColdUnchanged(f.Assets);
        var rent=new LocalWeaponRentalCommand(993,123,0x20000,"rent");result=await Run(f,rent);
        Check.True(result.Result==LocalWeaponRentalStatus.Accepted,result.Reason??result.Status);
        var row=LocalItemRules.All(f.Assets).Single();Check.True(row.InstanceId!=Guid.Empty);
        Check.Equal(2u,f.Assets.RentalPoints);Check.Equal(500L,f.Assets.Gold);
        Check.Equal((byte)7,row.Attributes.Reinforcement);Check.Equal((byte)3,row.Attributes.Forge);
        Check.Equal(LocalQualityBoxRules.TopSeed,row.Attributes.QualitySeed);
        Check.Equal(Now.AddDays(1).ToUnixTimeSeconds(),row.Attributes.ExpiresAt!.Value);
        Check.Equal(LocalWeaponRentalStatus.Replay,(await Run(f,rent)).Result);
        Check.Equal(LocalWeaponRentalStatus.Rejected,(await Run(f,rent with {RequestKey="again"})).Result);
        await f.ColdUnchanged(f.Assets);
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(i=>i with {Location=3,Slot=12}));
        await f.Save(f.Account.Selected! with {Weapon=worn.Equipped,Worn=worn.Worn},worn);
        Check.True(f.Assets.Equipped is not null);
        var denied=await new LocalWeaponRentalExecutor(f.AssetsStore,new Catalog(),new FoundationExecutor()).ExecuteAsync(new LocalDungeonEnterCommand(18,true,0),f.Context,default);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)denied.Outcome!).Result);
        var damaged=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(i=>i with {Attributes=i.Attributes with {Durability=20}}));
        var damagedCharacter=f.Account.Selected! with {Weapon=damaged.Equipped,Worn=damaged.Worn};
        var repaired=LocalEquipmentRepairRules.Plan(f.Account with {Selected=damagedCharacter},damaged,new(1,3,12,ushort.MaxValue,0,0),new Repair());
        var restored=LocalItemRules.All(repaired).Single();Check.Equal((ushort)45,restored.Attributes.Durability);
        Check.Equal(row.InstanceId,restored.InstanceId);Check.Equal(row.Attributes.ExpiresAt,restored.Attributes.ExpiresAt);
        Check.Equal(2u,repaired.RentalPoints);
        var expired=LocalInventoryExpiryRules.Plan(f.Account,f.Assets,new Catalog(),Now.AddDays(1));
        Check.Equal(0,LocalItemRules.All(expired).Length);Check.Equal(2u,expired.RentalPoints);
        Check.Equal(3,expired.Receipts.Count);await f.Save(f.Account.Selected! with {Weapon=expired.Equipped,Worn=expired.Worn},expired);
        await f.ColdUnchanged(f.Assets);
        Check.True(ReferenceEquals(f.Assets,LocalInventoryExpiryRules.Plan(f.Account,f.Assets,new Catalog(),Now.AddDays(2))));
        Check.Equal(0u,initial.RentalPoints);
        // A different character gets the same account points, never the first character's loan or receipts.
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=f.Account.Selected!.Gameplay};
        using(var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {write.Commit();f.Account=write.Proposed;}
        using(var write=await f.EntryStore.PrepareCreateAsync(f.Account,"RentalAlt",template,1,default))
        {write.Commit();f.Account=write.Proposed;}
        using(var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters[^1]},false,default))
        {write.Commit();f.Account=write.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.Equal(2u,f.Assets.RentalPoints);
        Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.Equal(0,f.Assets.Receipts.Count);
    }
    private static async Task Refusals()
    {
        await using var f=await LocalGmGameTests.NewMySql();await Seed(f);var before=f.Assets;
        var staleContext=new CommandContext(Guid.NewGuid(),f.Context.Snapshot);
        Check.Equal(LocalWeaponRentalStatus.LeaseLost,((LocalWeaponRentalOutcome)(await new LocalWeaponRentalExecutor(f.AssetsStore,new Catalog(),new FoundationExecutor())
            .ExecuteAsync(new LocalWeaponRentalCommand(994,1,1,"old-owner"),staleContext,default)).Outcome!).Result);
        foreach(var request in new[]{new LocalWeaponRentalCommand(994,1,0,"zero"),new(994,1,401,"overflow"),new(994,1,11,"gold"),
            new(994,2,1,"unknown"),new(993,123,1,"job"),new(993,123,0x20000,"points"),new(993,123,0x20001,"packed-job"),new(993,123,0x30000,"section")})
            Check.Equal(LocalWeaponRentalStatus.Rejected,(await Run(f,request)).Result);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,before with {RentalPoints=1},default);});
        var forged=LocalAssetMutations.PlanGrant(f.Account,before,LocalGiftBoxRules.Grant(new Catalog().Weapon,1,Now));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,forged,default);});
        await LocalGmGameTests.ExecuteMySql(f,"CREATE TRIGGER rental_fail BEFORE INSERT ON local_rental_balance FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rental rollback'");
        Check.Equal(LocalWeaponRentalStatus.PersistenceFailure,(await Run(f,new(994,1,3,"rollback"))).Result);await f.ColdUnchanged(before);
    }
    private static async Task Migration()
    {
        await using var db=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(db.Factory,["foundation","local-entry"],default);
        await MySqlCounterTests.ExecuteAsync(db.Factory,"""
            INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,213);
            DROP TABLE local_rental_balance;
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,format_version=1 WHERE singleton=1
            """,default);
        async Task Upgrade()=>await MySqlSchemaMigrations.PrepareAsync(db.Factory,["foundation","local-entry"],default,state.DatabaseId,activeCloudOnly:true);
        await Upgrade();await Upgrade();
        await using var conn=await db.Factory.OpenAsync(default);
        using var check=conn.CreateCommand();
        check.CommandText="SELECT cera FROM local_entry_accounts WHERE account='local'";
        Check.Equal(213L,Convert.ToInt64(await check.ExecuteScalarAsync()));
        check.CommandText="SELECT COUNT(*) FROM local_rental_balance";Check.Equal(0L,Convert.ToInt64(await check.ExecuteScalarAsync()));
        await MySqlCounterTests.ExecuteAsync(db.Factory,"DROP TABLE local_rental_balance",default);
        await Check.ThrowsAsync<InvalidDataException>(Upgrade);
    }
}
