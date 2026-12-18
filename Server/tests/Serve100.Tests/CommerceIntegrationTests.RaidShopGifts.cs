using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task RaidRefundJar()
    {
        const string source="[stackable type]\n`[booster]` 0\n[refund purchase item]\n700003\n"
            +"[need material]\n700003 1\n[/need material]\n[booster info]\n[etc]\n1 700002 1000 3\n[/etc]\n[/booster info]\n";
        LocalGiftBoxDefinition Parse(string text)=>LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),text,
            (id,count,reason)=>new(id,count,GiftTemplate(id),reason));
        var definition=Parse(source);
        var (account,assets)=GiftState();
        var plan=LocalGiftBoxRules.Plan(account,assets,65,[],definition,GiftNow);
        Check.Equal(GiftBoxId,plan.Debits.Single().Expected!.Template.TemplateId);
        Check.Equal(3u,plan.Assets.Items.Single().Count);
        Check.Equal(GiftStackId,plan.Assets.Items.Single().Template.TemplateId);
        foreach(string invalid in new[]{source.Replace("700003 1","700002 1"),source.Replace("700003 1","700003 2"),
            source.Replace("700003 1","700003 1 700002 1"),source.Replace("[refund purchase item]","[refund purchase item]\n1\n[refund purchase item]")})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        return Task.CompletedTask;
    }

    internal static Task ActualRaidShopGifts()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var resources=new CommerceResourceTexts(pvf);
        var boxes=new HashSet<uint>();
        foreach(string menu in CommerceResourceTexts.Blocks(resources.Text("etc/additionalraidreward.etc"),"shop"))
        {
            uint shop=uint.Parse(CommerceResourceTexts.Section(menu,"item shop").Trim());
            if(resources.TryResolve("itemshop",shop) is not {} path)continue;
            foreach(string list in CommerceResourceTexts.Blocks(resources.Text(path),"item list"))
            foreach(string cell in list.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
            {
                if(!uint.TryParse(cell,out uint id)||resources.TryResolve("stackable",id) is not {} itemPath)continue;
                string type=new GiftResourceScript(resources.Text(itemPath)).Section("stackable type");
                if(type is "`[booster]` 0" or "`[booster selection]` 0")boxes.Add(id);
            }
        }
        Check.Equal(66,boxes.Count);
        var catalog=new LocalPvfGiftBoxCatalog(resources);
        catalog.Prepare(boxes);
        // The menu includes nested fragment selections and both sealed Sirocco equipment pools.
        foreach(var id in boxes.Concat(catalog.Definitions.Select(g=>g.Template.TemplateId)).Distinct().Order())
        {
            var gift=catalog.Get(id)??throw new InvalidDataException($"Raid shop gift {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.Equal((ushort)160,gift.RequestOpcode);
            var (account,before)=GiftState();
            var buyer=account.Selected! with {Level=100};
            account=account with {Selected=buyer,Characters=[buyer]};
            var grant=LocalGiftBoxRules.Grant(gift.Template,1,GiftNow);
            before=LocalAssetMutations.PlanChange(account,before with {Items=[]},[],[grant],new());
            var source=before.Items.Single() with {InstanceId=Guid.NewGuid()};
            before=before with {Items=[source]};
            if(gift.RandomUse)
            {
                var pool=gift.RandomPools.Single();
                Check.Equal(1,pool.DrawCount);
                ulong start=0;
                foreach(var entry in pool.Entries.Where(row=>row.Weight!=0))
                {
                    var plan=LocalGiftBoxRules.Plan(account,before,source.Slot,[],gift,GiftNow,random:_=>start);
                    Verify(plan,entry.Reward);
                    start+=entry.Weight;
                }
            }
            else
            {
                Check.Equal(1,gift.SelectionCount);
                foreach(var category in gift.Categories)
                foreach(var reward in category.Rewards)
                {
                    var plan=LocalGiftBoxRules.Plan(account,before,source.Slot,[new(reward.TemplateId,0)],gift,GiftNow,category.Index,category.SubIndex);
                    Verify(plan,reward);
                }
            }
            void Verify(LocalGiftBoxPlan plan,LocalGiftBoxReward expected)
            {
                Check.Equal(expected,plan.Rewards.Single());
                Check.Equal(source.InstanceId,plan.Debits.Single().InstanceId);
                Check.True(!LocalItemRules.All(plan.Assets).Any(row=>row.InstanceId==source.InstanceId));
                if(gift.SetEpicExchangeInstanceType)
                    Check.True(LocalItemRules.All(plan.Assets).Single().Attributes.EpicExchangeInstance);
                if(id==490012839||id is >=10306764 and <=10306771 or >=10308692 and <=10308695
                    or >=10316041 and <=10316044 or >=490021444 and <=490021447)
                {
                    Check.True(plan.Assets.Items.IsEmpty,$"Epic book fragment {expected.TemplateId} was placed in the ordinary bag");
                    Check.Equal((int)expected.Count,plan.Assets.EpicPieces[expected.TemplateId]);
                }
                else if(expected.SpecialProduct is not null)
                {
                    var special=plan.Character.Gameplay.SpecialAssets.Items.Where(row=>row.Template.TemplateId==expected.TemplateId).ToArray();
                    Check.Equal((int)expected.Count,special.Length);
                    Check.True(special.All(row=>row.Core153.Length==153));
                }
                else if(expected.Template is not null)
                    Check.Equal((long)expected.Count,LocalItemRules.All(plan.Assets)
                        .Where(row=>row.Template.TemplateId==expected.TemplateId).Sum(row=>(long)row.Count));
            }
        }
        return Task.CompletedTask;
    }

    private static async Task EpicBookGiftStorage()
    {
        var gift=GiftDefinition(1) with {Categories=[new([new(GiftStackId,40,GiftTemplate(GiftStackId)){EpicPiece=true}],[])]};
        var catalog=new GiftCatalog(gift);
        await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);
        var store=await path.OpenStoreAsync();
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new GiftTemplates(),
            new LocalEntryExecutor(store,new Characters()),clock:()=>GiftNow));
        await Enter(owner);
        var purchase=await Run(owner,new LocalCashBuyCommand(900,900001));
        Check.Equal(LocalCommerceStatus.CashBought,purchase.Result);
        var before=purchase.Assets!;
        var command=new LocalCashPackageOpenCommand(901,before.Items.Single().Slot){RequestOpcode=160,Selections=[new(GiftStackId,0)]};
        Sql(path,"CREATE TRIGGER refuse_piece BEFORE INSERT ON foundation_state FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test piece rollback'");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,command)).Result);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        Sql(path,"DROP TRIGGER refuse_piece");
        var opened=await Run(owner,command);
        Check.True(opened.Result==LocalCommerceStatus.PackageOpened,opened.Reason??opened.Status);
        var assets=opened.Assets!;
        Check.Equal(0,assets.Items.Length);
        Check.Equal(40,assets.EpicPieces[GiftStackId]);
        Check.Equal(before.AccountRevision+1,assets.AccountRevision);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);
        var restored=await (await path.OpenStoreAsync()).ReadAssetsAsync(Account(owner),default);
        Check.True(LocalItemRules.SameAssets(assets,restored));
        var projection=LocalAssetsModule.GameplayPackets(restored).Single(p=>p.Opcode==1140);
        Check.Bytes(Convert.FromHexString("000100000062AE0A0028000000"),projection.Body);
        var second=await Run(owner,new LocalCashBuyCommand(902,900001));
        var again=await Run(owner,command with {Sequence=903,Slot=second.Assets!.Items.Single().Slot});
        Check.Equal(LocalCommerceStatus.PackageOpened,again.Result);
        Check.Equal(80,again.Assets!.EpicPieces[GiftStackId]);
    }
}
