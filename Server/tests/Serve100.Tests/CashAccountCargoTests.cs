using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CashAccountCargoTests
{
    private const string Definition="[name]\n`account cargo display`\n[explain]\n`display`\n[flavor text]\n`display`\n[grade]\n1\n[rarity]\n2\n[stackable type]\n`[etc]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private const string UpgradeTable="[required level]\n60\n[upgrade info]\n"
        +"1 10000000 -1 0 100000 -1\n8 100000000 -1 0 2000000 -1\n16 150000000 -1 0 0 100534\n"
        +"24 200000000 3037 4000 0 -1\n32 250000000 3037 4000 0 -1\n40 300000000 -1 0 0 102045\n"
        +"48 350000000 -1 0 0 102108\n56 400000000 -1 0 0 102316\n64 400000000 -1 0 0 102659\n"
        +"72 400000000 -1 0 0 103665\n80 400000000 -1 0 0 103666\n88 400000000 -1 0 0 103667\n"
        +"96 400000000 -1 0 0 103668\n104 400000000 -1 0 0 103669\n112 400000000 -1 0 0 103670\n"
        +"120 400000000 -1 0 0 103671\n128 400000000 -1 0 0 104893\n136 400000000 -1 0 0 104894\n"
        +"144 400000000 -1 0 0 104895\n152 400000000 -1 0 0 104896\n160 400000000 -1 0 0 104897\n"
        +"168 400000000 -1 0 0 104898\n176 400000000 -1 0 0 104899\n184 400000000 -1 0 0 104900\n"
        +"192 400000000 -1 0 0 104901\n200 400000000 -1 0 0 104902\n208 400000000 -1 0 0 104903\n"
        +"216 400000000 -1 0 0 104904\n224 400000000 -1 0 0 104905\n232 400000000 -1 0 0 104906\n"
        +"240 400000000 -1 0 0 104907\n[/upgrade info]\n[account cargo end]\n";
    private static readonly uint[] Prices=[2000,2000,2000,2500,2500,3000,3000,4000,4000,5000,5000,6000,
        6000,7000,7000,8000,8000,9000,9000,10000,10000,11000,11000,12000,12000,13000,13000];
    private static string CatalogText=>"[item etc]\n"+string.Join("\n",LocalCashAccountCargoRules.Stages.Select((stage,i)=>
        $"{stage.Commodity} {stage.TemplateId} 1 0 0 {Prices[i]} `display` 0 0"))+"\n[/item etc]\n";
    private static Dictionary<uint,string> Definitions()=>LocalCashAccountCargoRules.Stages.ToDictionary(stage=>stage.TemplateId,_=>Definition);
    internal static ImmutableArray<LocalCashOffer> Offers=>LocalCashAccountCargoCatalog.Parse(CatalogText,Definitions(),UpgradeTable);
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("Account cargo native opening and resource upgrades atomic rollback reconnect",OpeningStorage);
        yield return("Account cargo MySQL next-stage CERA rollback replay cross-character shared capacity and maximum240",Storage);
        yield return ("Account cargo native305/306 TCP empty requests ACK before capacity",CommerceIntegrationTests.AccountCargoOpeningTcp);
        yield return("Account cargo real TCP64 immediate shared expansion projects list12 and cannot grant its display item",CommerceIntegrationTests.AccountCargoTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Account cargo27 services retain native six-field adjacency reject policy changes and project list12 absolute capacity",ResourcesAndWire);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF27 account-cargo services match native adjacent capacity table source fields and CERA prices",ActualResources);}

    private static Task ResourcesAndWire()
    {
        Check.Equal(27,Offers.Length);Check.Equal((ushort)16,Offers[0].TargetAccountCargoCapacity);
        Check.Equal((ushort)240,Offers[^1].TargetAccountCargoCapacity);
        foreach(string altered in new[]{CatalogText.Replace("2681921 1 0 0 2000","2681921 2 0 0 2000"),
            CatalogText.Replace("2681921 1 0 0 2000","2681921 1 1 0 2000"),CatalogText.Replace("2681921 1 0 0 2000","2681921 1 0 1 2000"),
            CatalogText.Replace("2000 `display` 0 0","2000 `display` 1 0"),CatalogText.Replace("2000 `display` 0 0","2000 `display` 0 1"),
            CatalogText.Replace("100534 2681921","100534 2682968"),CatalogText.Replace("2000 `display`","0 `display`"),
            CatalogText+"[discount list]\n100534 120\n[/discount list]\n",
            CatalogText+"[buy restrict item]\n9 100534 101 1 1\n[/buy restrict item]\n",
            CatalogText+"[buy only cera point]\n2681921\n[/buy only cera point]\n"})
            Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoCatalog.Parse(altered,Definitions(),UpgradeTable));
        Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoCatalog.Parse(CatalogText,Definitions(),UpgradeTable,"100534 1"));
        Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoCatalog.Parse(CatalogText,Definitions(),UpgradeTable,coupons:"[coupon]\n1 2 100534\n[/coupon]\n"));
        foreach(string altered in new[]{UpgradeTable.Replace("32 250000000 3037 4000 0 -1\n",""),
            UpgradeTable.Replace("40 300000000 -1 0 0 102045","40 300000000 -1 0 1 102045"),
            UpgradeTable.Replace("40 300000000 -1 0 0 102045","40 300000000 3037 1 0 102045"),
            UpgradeTable.Replace("40 300000000 -1 0 0 102045","40 300000000 -1 0 0 100534"),
            UpgradeTable.Replace("240 400000000","264 400000000"),UpgradeTable.Replace("400000000","2147483648"),
            UpgradeTable+"[unknown]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoCatalog.Parse(CatalogText,Definitions(),altered));
        foreach(string extra in new[]{"[usable period]\n7\n","[action type]\n`[unknown]`\n[/action type]\n","[required level]\n2\n"})
        {
            var definitions=Definitions();definitions[2681921]+=extra;
            Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoCatalog.Parse(CatalogText,definitions,UpgradeTable));
        }
        var bad=Definitions();bad[2681921]=Definition.Replace("`[trade]`","`[account]`");
        Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoCatalog.Parse(CatalogText,bad,UpgradeTable));
        Check.Bytes(Convert.FromHexString("0C1000000000000000"),LocalAssetsPackets.Cargo(12,16,[]));
        Check.Bytes(Convert.FromHexString("0CF000000000000000"),LocalAssetsPackets.Cargo(12,240,[]));
        return Task.CompletedTask;
    }

    internal sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalAccountCargoDefinition AccountCargo=>LocalAccountCargoUpgradeCatalog.Parse(UpgradeTable);
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>Offers.SingleOrDefault(offer=>offer.Commodity==commodity)
            ??throw new InvalidDataException("Unknown synthetic account cargo service");
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }
    internal sealed class NoPhysicalItems:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint template)=>throw new InvalidOperationException("Account cargo service must not acquire its display template");}

    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        // This synthetic bank has already passed the separate non-CERA opening/material stages.
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=32");f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:300000)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        foreach(var offer in Offers)
        {
            var stage=LocalCashAccountCargoRules.Stages.Single(stage=>stage.Commodity==offer.Commodity);
            var before=f.Assets with {AccountCargoCapacity=stage.PreviousCapacity};
            var next=LocalCashAccountCargoRules.PlanPurchase(f.Account,before,offer);
            Check.Equal(stage.Capacity,next.AccountCargoCapacity);Check.Equal(before.Cera-offer.Cera,next.Cera);
            Check.True(LocalItemRules.SameAssets(before,next with {Cera=before.Cera,AccountCargoCapacity=before.AccountCargoCapacity}));
            LocalCashAccountCargoRules.ValidateTransition(f.Account,before,f.Account.Selected!,next);
            foreach(var forged in new[]{next with {Cera=before.Cera},next with {Gold=before.Gold+1},next with {PersonalCargoCapacity=checked((ushort)(before.PersonalCargoCapacity+1))}})
                Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoRules.ValidateTransition(f.Account,before,f.Account.Selected!,forged));
            foreach(var altered in new[]{offer with {Count=2},offer with {TemplateId=0},offer with {TargetAccountCargoCapacity=0},
                offer with {TargetPersonalCargoCapacity=40},offer with {BonusItems=[new(10,1)]}})
                Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoRules.PlanPurchase(f.Account,before,altered));
            Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoRules.PlanPurchase(f.Account,before with {AccountCargoCapacity=stage.Capacity},offer));
        }
        foreach(ushort capacity in new ushort[]{0,1,16,24})
            Check.Throws<InvalidDataException>(()=>LocalCashAccountCargoRules.PlanPurchase(f.Account,f.Assets with {AccountCargoCapacity=capacity},Offers[1]));
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new NoPhysicalItems(),new FoundationExecutor());
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort sequence,uint commodity)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(sequence,commodity),context,default);
            using var prepared=effect.Prepared;var publication=prepared?.Success??effect;
            if(prepared?.Commit() is {} failure)publication=failure;
            var outcome=(LocalCommerceOutcome)publication.Outcome!;
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}
            return outcome;
        }
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(1,102108)).Result);
        long accountRevision=f.Assets.AccountRevision;
        var first=await Buy(2,102045);Check.Equal(LocalCommerceStatus.CashBought,first.Result);
        Check.Equal((ushort)40,f.Assets.AccountCargoCapacity);Check.Equal(298000L,f.Assets.Cera);Check.True(first.Grants.IsEmpty);
        Check.Equal(accountRevision+1,f.Assets.AccountRevision);
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(2,102045)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(LocalCommerceStatus.Rejected,(await Buy(3,102045)).Result);
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_account_capacity BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NEW.cargo_capacity=48 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic account cargo rollback';
                END IF;
            END
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(4,102108)).Result);
        var restored=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.Equal((ushort)40,restored.AccountCargoCapacity);
        Check.Equal(298000L,restored.Cera);Check.Equal(revision,restored.Revision);Check.Equal(accountRevision+1,restored.AccountRevision);
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_account_capacity");ushort firstCharacter=f.Account.Selected!.Id;
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;}
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"CargoAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();f.Account=create.Proposed;}
        await Select(f.Account.Characters.Single(character=>character.Id!=firstCharacter));replay=null;
        Check.Equal((byte)1,f.Account.Selected!.Level);Check.Equal((ushort)40,f.Assets.AccountCargoCapacity);Check.Equal(298000L,f.Assets.Cera);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2,102045)).Result);
        foreach(var offer in Offers.Skip(2))Check.Equal(LocalCommerceStatus.CashBought,(await Buy(checked((ushort)offer.TargetAccountCargoCapacity),offer.Commodity)).Result);
        long remaining=300000L-Prices.Skip(1).Sum(price=>(long)price);
        Check.Equal((ushort)240,f.Assets.AccountCargoCapacity);Check.Equal(remaining,f.Assets.Cera);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(999,104907)).Result);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        await Select(f.Account.Characters.Single(character=>character.Id==firstCharacter));
        Check.Equal((ushort)240,f.Assets.AccountCargoCapacity);Check.Equal(remaining,f.Assets.Cera);

        async Task Select(LocalCharacter character)
        {
            using(var selected=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=character},false,default))
            {selected.Commit();f.Account=selected.Proposed;}
            f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        }
    }

    private static Task ActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var definitions=LocalCashAccountCargoRules.Stages.ToDictionary(stage=>stage.TemplateId,
            stage=>provider.ReadText(index.Entries[stage.TemplateId],1024*1024));
        var offers=LocalCashAccountCargoCatalog.Parse(provider.ReadCommerceText("etc/(r)cerashop.etc"),definitions,
            provider.ReadText("etc/accountcargo.etc",1024*1024),provider.ReadText("etc/chn_cerashop_multibonus.etc",1024*1024),
            provider.ReadText("etc/chn_coupon.etc",1024*1024));
        var opening=LocalAccountCargoUpgradeCatalog.Parse(provider.ReadText("etc/accountcargo.etc",1024*1024));
        Check.Equal((byte)60,opening.RequiredLevel);Check.Equal((ushort)1,opening.Stages[0].Capacity);Check.Equal(100000u,opening.Stages[0].Gold);
        Check.Equal(2000000u,opening.Stages[1].Gold);Check.Equal(3037u,opening.Stages[3].Material);Check.Equal(4000u,opening.Stages[3].MaterialCount);
        Check.Equal(27,offers.Length);
        foreach(var pair in offers.Select((offer,i)=>(offer,i)))
        {Check.Equal(Prices[pair.i],pair.offer.Cera);Check.Equal(LocalCashAccountCargoRules.Stages[pair.i].Capacity,pair.offer.TargetAccountCargoCapacity);}
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task AccountCargoTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-account-cargo-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=100000,cargo_capacity=32");
        await using var f=await Fixture.Create(folder,path,commerce:new CashAccountCargoTests.Catalog(),items:new CashAccountCargoTests.NoPhysicalItems());
        using(var socket=await f.Open())
        {
            await EnterAccountCargo(socket);
            byte[] request=new PacketWriter().U8(0).U8(0).U8(1).U8(0).U8(0).U8(255).U8(0).U32(102045).U8(0).U8(0).U32(0).U16(0).Bytes();
            await Send(socket,64,request,55);var ack=await Expected(socket,1,64,55);Check.Bytes(LocalCommercePackets.CashBought(102045),ack.Body);
            await Expected(socket,0,53,55);AssertMileageSnapshot((await Expected(socket,0,413,55)).Body);var bag=await Expected(socket,0,13,55);Check.Equal((byte)0,bag.Body[0]);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));
            var cargo=await Expected(socket,0,13,55);Check.Bytes(Convert.FromHexString("0C2800000000000000"),cargo.Body);
            long revision=f.Account.Selected!.Revision;
            await Send(socket,64,request,55);Check.Bytes(ack.Body,(await Expected(socket,1,64,55)).Body);await Expected(socket,0,53,55);AssertMileageSnapshot((await Expected(socket,0,413,55)).Body);
            Check.Bytes(bag.Body,(await Expected(socket,0,13,55)).Body);Check.Bytes(cargo.Body,(await Expected(socket,0,13,55)).Body);Check.Equal(revision,f.Account.Selected!.Revision);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal((ushort)40,saved.AccountCargoCapacity);Check.Equal(98000L,saved.Cera);Check.Equal(0,LocalItemRules.All(saved).Length);
        }
        using var cold=await f.Open();await EnterAccountCargo(cold);var restored=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal((ushort)40,restored.AccountCargoCapacity);Check.Equal(98000L,restored.Cera);
    }
    private static async Task EnterAccountCargo(Socket socket)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);var bag=await Until(socket,0,13);Check.Equal((byte)0,bag.Body[0]);
        await Expected(socket,0,14,11);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);
        Check.Equal((byte)2,(await Expected(socket,0,13,11)).Body[0]);
        Check.Equal((byte)12,(await Expected(socket,0,13,11)).Body[0]);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
    }
}
