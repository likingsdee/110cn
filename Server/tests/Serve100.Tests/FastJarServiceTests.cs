using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;

internal static class FastJarServiceTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==LocalFastJarService.Commodity?Offer():throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static LocalCashOffer Offer()=>new(LocalFastJarService.Commodity,LocalFastJarService.Template,1,LocalFastJarService.Price)
        {Premium=new(LocalFastJarService.PurchaseType,LocalPremiumRules.Duration,LocalFastJarService.SourceHash)};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fast jar service7 precise160 price source renewal expiration and no daily quota",Rules);
        yield return("Fast jar purchase atomic CERA service7 rollback stale owner and cold restore",Storage);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 fast jar100882 native slot7 seven days160 CERA and source",Actual);}
    private static Task Rules()
    {
        var offer=Offer();LocalPremiumRules.RequireOffer(offer);
        foreach(var invalid in new[]{offer with {Cera=200},offer with {Count=2},offer with {Gold=1},
            offer with {Premium=offer.Premium! with {Type=106}},offer with {Premium=offer.Premium! with {Seconds=60}},
            offer with {Premium=offer.Premium! with {ResourceHash=LocalCharacterServiceRules.AutoRepairHash}}})
            Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(invalid));
        var now=new DateTimeOffset(2026,10,18,12,0,0,TimeSpan.FromHours(8));
        var before=LocalAccountPremium.Empty with {Services=LocalServiceDeadlines.Empty.With(6,now.AddDays(2).ToUnixTimeSeconds())};
        var next=LocalPremiumRules.Extend(before,offer.Premium!,now);
        Check.Equal(before.Services.Slot6,next.Services.Slot6);Check.Equal(0L,next.Services.Slot1);
        Check.Equal(now.AddDays(7).ToUnixTimeSeconds(),next.Services.Slot7);
        Check.Equal(now.AddDays(14).ToUnixTimeSeconds(),LocalPremiumRules.Extend(next,offer.Premium!,now.AddDays(1)).Services.Slot7);
        Check.Equal(now.AddDays(15).ToUnixTimeSeconds(),LocalPremiumRules.Extend(next,offer.Premium!,now.AddDays(8)).Services.Slot7);
        var usage=new LocalServiceUsage(LocalProgressionRules.DayKey(now),Slot6:2);
        var packet=LocalCharacterServiceModule.Packet(next.Services,usage,now);
        Check.Equal((uint)next.Services.Slot7,BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(3+6+7*9)));
        Check.Equal((byte)0,packet[3+10+7*9]);Check.Equal((byte)2,packet[3+10+6*9]);
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(LocalCharacterServiceModule.Packet(next.Services,usage,now.AddDays(7)).AsSpan(3+6+7*9)));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("fast-jar-service");var c=new Catalog();var now=DateTimeOffset.UtcNow;
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:1000-f.Assets.Cera));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var purchase=new LocalPremiumPurchase([new(100882,0,255,255)],now);
        var planned=LocalPremiumRules.Plan(f.Account,f.Assets,purchase,c);string facts=f.Facts();
        using(var abort=await f.Store.PreparePremiumAsync(f.Account,f.Assets,planned,purchase,c,default)){}
        Check.Equal(facts,f.Facts());
        var forged=planned with {Premium=planned.Premium with {Services=planned.Premium.Services.With(6,now.AddDays(7).ToUnixTimeSeconds())}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePremiumAsync(f.Account,f.Assets,forged,purchase,c,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default);});
        f.Sql("CREATE TRIGGER reject_fast_jar BEFORE INSERT ON local_account_character_services WHEN NEW.slot=7 BEGIN SELECT RAISE(ABORT,'fast jar rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PreparePremiumAsync(f.Account,f.Assets,planned,purchase,c,default);write.Commit();});
        Check.Equal(facts,f.Facts());f.Sql("DROP TRIGGER reject_fast_jar");
        var oldAccount=f.Account;var oldAssets=f.Assets;
        using(var write=await f.Store.PreparePremiumAsync(f.Account,f.Assets,planned,purchase,c,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(840L,f.Assets.Cera);Check.Equal(oldAssets.Gold,f.Assets.Gold);
        Check.Equal(oldAccount.Premium.Services.Slot6,f.Account.Premium.Services.Slot6);
        Check.Equal(oldAccount.Selected!.Gameplay.CharacterServices,f.Account.Selected!.Gameplay.CharacterServices);
        Check.True(LocalItemRules.All(oldAssets).SequenceEqual(LocalItemRules.All(f.Assets)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PreparePremiumAsync(oldAccount,oldAssets,planned,purchase,c,default);});
        await f.Reconnect(Guid.NewGuid());Check.Equal(now.AddDays(7).ToUnixTimeSeconds(),f.Account.Premium.Services.Slot7);Check.Equal(840L,f.Assets.Cera);
        var renewal=new LocalPremiumPurchase([new(100882,0,255,255)],now.AddDays(1));
        var extended=LocalPremiumRules.Plan(f.Account,f.Assets,renewal,c);
        using(var write=await f.Store.PreparePremiumAsync(f.Account,f.Assets,extended,renewal,c,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(now.AddDays(14).ToUnixTimeSeconds(),f.Account.Premium.Services.Slot7);Check.Equal(680L,f.Assets.Cera);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var character=new LocalCharacter(1,0,"fastjar",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(character,100882);LocalPremiumRules.RequireOffer(offer);
        Check.Equal(Offer(),offer);Check.Equal(0u,LocalServerActivities.InactivePurchaseMileage(2,LocalServerActivities.Current.Where(id=>id!=266).ToImmutableArray()));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(character,100539));return Task.CompletedTask;
    }
}
