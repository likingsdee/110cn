using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCrystalPremiumTests
{
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Crystal97 purchase exact quote atomic rollback renewal expiry and cold restore",Purchase);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 Crystal103061 seven-day gold quote and premium source",Actual);}
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private sealed class Shop:ILocalCommerceCatalog
    {
        internal static LocalCashOffer Offer=>new(103061,10000389,1,0)
            {Gold=1_500_000,Premium=new(97,604800,LocalPremiumRules.CrystalSourceHash)};
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==103061?Offer:throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static async Task Purchase()
    {
        await using var f=await LocalGmGameTests.NewMySql();var shop=new Shop();
        await f.Save(f.Account.Selected! with {Level=22},
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:10_000_000-f.Assets.Gold)));
        LocalPremiumRules.RequireOffer(Shop.Offer);
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Shop.Offer with {Gold=1}));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Shop.Offer with {Premium=new(97,259200,LocalPremiumRules.CrystalSourceHash)}));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Shop.Offer with {TemplateId=10000387}));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.Validate(new(){CrystalExpiresAt=-1}));
        var request=new LocalPremiumPurchase([new(103061,0,255,255)],Now);
        var next=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);string initial=await Facts(f);
        using(var rollback=await f.AssetsStore.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default)){}
        Check.Equal(initial,await Facts(f));Check.Equal(0L,(await LocalGmGameTests.ColdAccount(f)).Premium.CrystalExpiresAt);
        await LocalGmGameTests.ExecuteMySql(f,"""
            CREATE TRIGGER reject_crystal BEFORE INSERT ON local_account_premium FOR EACH ROW
            BEGIN
                IF NEW.premium_type=97 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='crystal rollback'; END IF;
            END
            """);
        bool rejected=false;
        try {using var fail=await f.AssetsStore.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default);}
        catch(LocalEntryPersistenceException error)
        {
            Check.True(error.InnerException is MySqlException {Number:1644,SqlState:"45000"} sql
                && sql.Message.Contains("crystal rollback",StringComparison.Ordinal));
            rejected=true;
        }
        Check.True(rejected);
        await LocalGmGameTests.ExecuteMySql(f,"DROP TRIGGER reject_crystal");Check.Equal(initial,await Facts(f));
        using(var paid=await f.AssetsStore.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default))
        {paid.Commit();f.Account=paid.ProposedAccount;f.Assets=paid.ProposedAssets;}
        Check.Equal(8_500_000L,f.Assets.Gold);Check.Equal(Now.ToUnixTimeSeconds()+604800,f.Account.Premium.CrystalExpiresAt);
        Check.Equal(0L,f.Account.Premium.ConquerorExpiresAt);Check.Equal(0L,f.Account.Premium.SkillMasterExpiresAt);
        Check.Equal(604800UL,LocalPremiumRules.Remaining(f.Account.Premium,97,Now));
        Check.Equal(0UL,LocalPremiumRules.Remaining(f.Account.Premium,97,Now.AddDays(7)));
        Check.Equal(0UL,LocalPremiumRules.Remaining(f.Account.Premium,97,Now.AddDays(8)));
        // Read the committed entitlement through a fresh store and owner.
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var restarted=await ColdStore(f);await restarted.InitializeLocalEntryAsync(default);
        var restoredOwner=Guid.NewGuid();
        using(var login=await restarted.PrepareLoginAsync(restoredOwner,default))
        {login.Commit();Check.Equal(f.Account.Premium,login.Proposed.Premium);}
        await restarted.ReleaseOwnerAsync(restoredOwner,default);
        await Reconnect(f);
        next=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);
        Check.Equal(Now.ToUnixTimeSeconds()+1209600,next.Premium.CrystalExpiresAt);
        using(var renewal=await f.AssetsStore.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default))
        {renewal.Commit();f.Account=renewal.ProposedAccount;f.Assets=renewal.ProposedAssets;}
        Check.Equal(7_000_000L,f.Assets.Gold);await Reconnect(f);
        Check.Equal(Now.ToUnixTimeSeconds()+1209600,f.Account.Premium.CrystalExpiresAt);
        var reopened=LocalPremiumRules.Extend(f.Account.Premium,Shop.Offer.Premium!,Now.AddDays(20));
        Check.Equal(Now.AddDays(27).ToUnixTimeSeconds(),reopened.CrystalExpiresAt);
        Check.Bytes(Convert.FromHexString("020061803A090000000000"),LocalPremiumPackets.Status(97,604800));
        Check.Bytes(Convert.FromHexString("0200610000000000000000"),LocalPremiumPackets.Status(97,0));
        var view=new LocalCharacterView(1,"crystal",0,22,0,1,new byte[92],true);
        var selection=LocalEntryPackets.Select(view,crystalRemaining:604800);
        Check.Equal((byte)1,selection[17]);Check.Bytes(Convert.FromHexString("61803A090000000000"),selection.AsSpan(18,9).ToArray());
        selection=LocalEntryPackets.Select(view,conquerorRemaining:1,skillMasterRemaining:2,crystalRemaining:3);
        Check.Equal((byte)3,selection[17]);
        Check.Bytes(Convert.FromHexString("1601000000000000001B0200000000000000610300000000000000"),selection.AsSpan(18,27).ToArray());
    }
    private static async Task<string> Facts(LocalGmGameTests.Fixture f)
    {
        await using var db=await f.OpenMySqlAsync();
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT c.revision,c.level,c.stats_json,c.gameplay_json,c.gold,c.coin,r.receipts_json,
                a.owner,a.epoch,a.asset_revision,a.cera,
                (SELECT expires_at FROM local_account_premium WHERE account=a.account AND premium_type=97)
            FROM local_entry_characters c
            JOIN local_character_receipts r ON r.character_id=c.id
            JOIN local_entry_accounts a ON a.account=c.account
            WHERE c.id=@id
            """;
        command.Parameters.AddWithValue("@id",f.Account.Selected!.Id);
        await using var reader=await command.ExecuteReaderAsync();
        Check.True(await reader.ReadAsync());
        var values=new object[reader.FieldCount];
        reader.GetValues(values);
        return JsonSerializer.Serialize(values);
    }
    private static async Task<MySqlStateStore> ColdStore(LocalGmGameTests.Fixture f)
    {
        await f.Database!.Factory.ClearPoolAsync();
        return new MySqlStateStore(f.Lease!);
    }
    private static async Task Reconnect(LocalGmGameTests.Fixture f)
    {
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var cold=await ColdStore(f);
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();f.Account=login.Proposed;}
        using(var select=await cold.PrepareSaveAsync(f.Account,
            f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var character=new LocalCharacter(1,0,"crystal",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(character,103061);LocalPremiumRules.RequireOffer(offer);
        Check.Equal(10000389u,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(1_500_000u,offer.Gold);
        Check.Equal(0u,offer.Cera);Check.Equal(Shop.Offer.Premium,offer.Premium);Check.True(!catalog.TemplateIds.Contains(10000389));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(character,102232));
        return Task.CompletedTask;
    }
}
