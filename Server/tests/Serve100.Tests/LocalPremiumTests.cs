using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPremiumTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity switch
        {
            LocalPremiumRules.Commodity=>new(commodity,LocalPremiumRules.TemplateId,1,0){Gold=LocalPremiumRules.Gold,
                Premium=new(22,LocalPremiumRules.Duration,LocalPremiumRules.SourceHash)},
            77=>new(77,10,3,7),
            88=>new(88,10,3,7){OriginalCommodity=77,RequiredCouponTemplates=[new Items().Get(701081)!]},
            79=>new(79,701079,1,0){NativeFreePointOnly=true,AccountRestriction=70079,AccountLimit=1},
            _=>throw new InvalidDataException("Unknown premium cart product")
        };
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {10=>new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64)),
            701079=>new(701079,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('B',64)){PvfGiftItem=true},
            701081=>new(701081,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('D',64)){PvfGiftItem=true},_=>null};
    }
    private sealed class Avatars:ILocalCashAvatarCatalog
    {
        public LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel)
            =>commodity==80&&avatarFlag==0&&abilityId==1&&purchaseModel==3
                ?new(80,new(701080,LocalSpecialItemKind.Avatar,0,1,1,ushort.MaxValue,new string('C',64)),0,1,3,13)
                :throw new InvalidDataException("Unknown avatar quote");
    }
    private static LocalCashBuyCommand BuyCommand(ushort seq)=>new(seq,LocalPremiumRules.Commodity)
        {Selections=[new(LocalPremiumRules.Commodity,0,255,255)]};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Premium22 independent native N66 active expiry vectors and current level boundary",Wire);
        yield return("Premium22 owner route sends purchase expiry retry reconnect and character projections once",Projection);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Premium22 MySQL Gold debit renewal rollback owner fence replay and cold account deadline",Storage);
        yield return("Premium22 ordinary wear expiry preserves identity and rejects fresh overlevel wear",Wear);
        yield return("Premium22 repeated mixed ordinary avatar and free carts debit grant renew and roll back as one transaction",MixedCart);
        yield return("Premium22 dedicated writer rejects missing extra and altered mixed-cart grants before commit",CartProof);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 premium105770 proves type22 seven-day Gold service without inventory grant",Actual);}
    private static Task Wire()
    {
        Check.True(LocalPremiumPackets.Status(22,604800).AsSpan().SequenceEqual(Convert.FromHexString("020016803A090000000000")));
        Check.True(LocalPremiumPackets.Status(22,0).AsSpan().SequenceEqual(Convert.FromHexString("0200160000000000000000")));
        Check.Bytes(Convert.FromHexString("0200540100000000000000"),LocalPremiumPackets.Status(84,1));
        Check.Throws<ProtocolException>(()=>LocalPremiumPackets.Status(85,1));
        var view=new LocalCharacterView(1,"contract",0,20,0,123,new byte[92],true);
        byte[] empty=LocalEntryPackets.Select(view),active=LocalEntryPackets.Select(view,conquerorRemaining:604800);
        Check.Equal((byte)0,empty[17]);Check.Equal((byte)1,active[17]);Check.Equal(empty.Length+9,active.Length);
        Check.Bytes(Convert.FromHexString("16803A090000000000"),active.AsSpan(18,9).ToArray());
        Check.Bytes(empty.AsSpan(18).ToArray(),active.AsSpan(27).ToArray());
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        Check.Equal(0UL,LocalPremiumRules.Remaining(new(now.ToUnixTimeSeconds()),now));
        Check.Equal(1UL,LocalPremiumRules.Remaining(new(now.ToUnixTimeSeconds()+1),now));
        var c=new LocalCharacter(1,0,"contract",0,20,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var a=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c){Premium=new(now.ToUnixTimeSeconds()+1)};
        Check.True(LocalPremiumRules.AllowsLevel(a,30,true,now));Check.True(!LocalPremiumRules.AllowsLevel(a,31,true,now));
        Check.True(!LocalPremiumRules.AllowsLevel(a,30,false,now));Check.True(!LocalPremiumRules.AllowsLevel(a,30,true,now,false));
        Check.True(!LocalPremiumRules.AllowsLevel(a,30,true,now.AddSeconds(1)));
        // 契约道具登记表：名称->(premium 类型, 天数)，只认 PVF 登记过的契约名。
        Check.True(LocalContractRegistry.Parse("成长之契约(3天)",out var growth));
        Check.Equal(LocalPremiumRules.Growth,growth.PremiumType);Check.Equal(3,growth.Days);
        Check.True(LocalContractRegistry.Parse("霸王之契约(30天)",out var conqueror));
        Check.Equal(LocalPremiumRules.Conqueror,conqueror.PremiumType);Check.Equal(30,conqueror.Days);
        Check.True(!LocalContractRegistry.Parse("普通道具",out _));
        Check.True(!LocalContractRegistry.Parse("成长之契约(0天)",out _));
        // 魔王契约槽位 1/2/5：Offer 必须与钉死的 chn_characpremium 参数完全一致才延期。
        var devilOffer=new LocalPremiumOffer(LocalDoubleJarService.PurchaseType,LocalPremiumRules.Duration,LocalDoubleJarService.SourceHash);
        var extended=LocalDoubleJarService.Extend(LocalAccountPremium.Empty,devilOffer,now);
        Check.Equal(now.ToUnixTimeSeconds()+LocalPremiumRules.Duration,extended.Services.Get(LocalDoubleJarService.Slot));
        Check.Throws<InvalidDataException>(()=>LocalDoubleJarService.Extend(LocalAccountPremium.Empty,devilOffer with {Seconds=1},now));
        Check.Throws<InvalidDataException>(()=>LocalQuestHelperService.Extend(LocalAccountPremium.Empty,new LocalPremiumOffer(LocalQuestHelperService.PurchaseType,LocalPremiumRules.Duration,"stale"),now));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var store=(MySqlStateStore)f.EntryStore;
        var catalog=new Catalog();
        using(var wallet=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:10_000_000-f.Assets.Gold)),default))
        {wallet.Commit();f.Account=wallet.ProposedAccount;f.Assets=wallet.ProposedAssets;}
        var now=DateTimeOffset.UtcNow;var executor=new LocalCommerceExecutor(store,catalog,new Items(),new FoundationExecutor(),clock:()=>now);
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort seq)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(BuyCommand(seq),context,default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        string initial=await f.ReadFactsAsync();var before=f.Assets;long initialRevision=f.Account.AssetRevision;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_premium BEFORE INSERT ON local_account_premium FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='premium rollback'");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(2201)).Result);Check.Equal(initial,await f.ReadFactsAsync());
        Check.Equal(0L,(await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.ConquerorExpiresAt);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_premium");
        var result=await Buy(2202);Check.Equal(LocalCommerceStatus.CashBought,result.Result);Check.True(result.PremiumChanged);
        Check.Equal(8_000_000L,f.Assets.Gold);Check.Equal(initialRevision+1,f.Account.AssetRevision);
        Check.Equal(now.ToUnixTimeSeconds()+604800,f.Account.Premium.ConquerorExpiresAt);
        Check.True(LocalItemRules.All(before).SequenceEqual(LocalItemRules.All(f.Assets)));Check.True(result.Grants.IsEmpty);
        string paid=await f.ReadFactsAsync();long deadline=f.Account.Premium.ConquerorExpiresAt;
        Check.Equal(LocalCommerceStatus.Replayed,(await Buy(2202)).Result);Check.Equal(paid,await f.ReadFactsAsync());Check.Equal(deadline,f.Account.Premium.ConquerorExpiresAt);
        now=now.AddHours(1);Check.Equal(LocalCommerceStatus.CashBought,(await Buy(2203)).Result);
        Check.Equal(deadline+604800,f.Account.Premium.ConquerorExpiresAt);Check.Equal(6_000_000L,f.Assets.Gold);
        var staleAccount=f.Account;var staleAssets=f.Assets;await f.Reconnect(Guid.NewGuid());replay=null;
        Check.Equal(deadline+604800,f.Account.Premium.ConquerorExpiresAt);Check.Equal(f.Account.Premium,f.Assets.Premium);
        try{using var stale=await store.PreparePremiumAsync(staleAccount,staleAssets,
            LocalPremiumRules.Plan(staleAccount,staleAssets,new(BuyCommand(2204).Lines,now),catalog),new(BuyCommand(2204).Lines,now),catalog,default);
            throw new InvalidOperationException("Old owner accepted");}catch(LocalEntryLeaseException){ }
        // Ordinary gameplay cannot forge an account service, even with a correct Gold delta.
        try{using var forged=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            f.Assets with {Premium=new(f.Account.Premium.ConquerorExpiresAt+1)},default);throw new InvalidOperationException("Forged premium accepted");}
        catch(InvalidDataException){ }
        now=DateTimeOffset.FromUnixTimeSeconds(f.Account.Premium.ConquerorExpiresAt+3600);
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(2205)).Result);Check.Equal(now.ToUnixTimeSeconds()+604800,f.Account.Premium.ConquerorExpiresAt);
        var over=f.Assets with {Gold=1};var fake=f.Account;
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.Plan(fake,over,new(BuyCommand(2206).Lines,now),catalog));
    }
    private static async Task Wear()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var store=(MySqlStateStore)f.EntryStore;
        byte required=checked((byte)(f.Account.Selected!.Level+10));
        var template=new LocalItemTemplate(720022,LocalItemKind.Equipment,9,64,14,1,45,required,ushort.MaxValue,new string('A',64)){WornSlotIsNative=true};
        var grant=new LocalAssetGrant(template,1,new(1,45));
        using(var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected,
            LocalAssetMutations.PlanGrant(f.Account,f.Assets,grant),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var row=f.Assets.Items.Single(r=>r.Template.TemplateId==template.TemplateId);
        LocalAssetMove move=new(1,0,row.Slot,template.TemplateId,0,3,14,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        await f.ExecuteMySqlAsync("INSERT INTO local_account_premium VALUES('local',22,"+(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600)+")");
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,move,allowPremium:false));
        var plan=LocalAssetsRules.Plan(f.Account,f.Assets,move);
        using(var write=await store.PrepareAssetsAsync(f.Account,f.Assets,plan.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ExecuteMySqlAsync("UPDATE local_account_premium SET expires_at=1");await f.Reconnect(Guid.NewGuid());
        Check.Equal(row.InstanceId,f.Assets.Items.Single(r=>r.Location==3).InstanceId);
        LocalAssetsRules.Validate(f.Assets,f.Account);
        var unwear=move with {SourceList=3,SourceSlot=14,DestinationList=0,DestinationSlot=row.Slot};
        var off=LocalAssetsRules.Plan(f.Account,f.Assets,unwear);
        using(var write=await store.PrepareAssetsAsync(f.Account,f.Assets,off.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        var forged=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(r=>r.InstanceId==row.InstanceId?r with {Location=3,Slot=14}:r));
        try{using var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,forged,default);
            throw new InvalidOperationException("Generic writer accepted new expired-contract wear");}catch(InvalidDataException){ }
    }
    private static async Task MixedCart()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var store=(MySqlStateStore)f.EntryStore;
        using(var wallet=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:8_000_000-f.Assets.Gold,Cera:50-f.Assets.Cera)),default))
        {wallet.Commit();f.Account=wallet.ProposedAccount;f.Assets=wallet.ProposedAssets;}
        var now=DateTimeOffset.UtcNow;var executor=new LocalCommerceExecutor(store,new Catalog(),new Items(),new FoundationExecutor(),new Avatars(),()=>now);
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort seq,params LocalCashBuySelection[] rows)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var command=new LocalCashBuyCommand(seq,rows.Select(r=>r.Commodity).ToImmutableArray()){Selections=rows.ToImmutableArray()};
            var effect=await executor.ExecuteAsync(command,context,default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        var p=new LocalCashBuySelection(LocalPremiumRules.Commodity,0,255,255);
        LocalCashBuySelection[] cart=[p,p,new(77,0,255,255),new(80,0,1,3)];
        string initial=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_premium_cart BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mixed cart rollback'");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(2250,cart)).Result);Check.Equal(initial,await f.ReadFactsAsync());
        Check.Equal(0L,(await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.ConquerorExpiresAt);
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_premium_cart");
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(2251,cart)).Result);
        Check.Equal(4_000_000L,f.Assets.Gold);Check.Equal(30L,f.Assets.Cera);
        Check.Equal(now.ToUnixTimeSeconds()+2*604800,f.Account.Premium.ConquerorExpiresAt);
        Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==10).Count);
        var avatar=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Template.TemplateId==701080);Check.True(avatar.InstanceId!=Guid.Empty);
        string paid=await f.ReadFactsAsync();long deadline=f.Account.Premium.ConquerorExpiresAt;
        Check.Equal(LocalCommerceStatus.Replayed,(await Buy(2251,cart)).Result);Check.Equal(paid,await f.ReadFactsAsync());
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2252,p,new(999999,0,255,255))).Result);Check.Equal(paid,await f.ReadFactsAsync());
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2253,p,p,p,new(77,0,255,255))).Result);Check.Equal(paid,await f.ReadFactsAsync());
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(2254,p,new(79,0,255,255))).Result);
        Check.Equal(2_000_000L,f.Assets.Gold);Check.Equal(30L,f.Assets.Cera);
        Check.Equal(deadline+604800,f.Account.Premium.ConquerorExpiresAt);Check.Equal(1u,f.Assets.CashPurchases[70079].Count);
        await f.Reconnect(Guid.NewGuid());replay=null;
        Check.Equal(deadline+604800,f.Account.Premium.ConquerorExpiresAt);Check.Equal(2_000_000L,f.Assets.Gold);
        Check.Equal(avatar.InstanceId,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Template.TemplateId==701080).InstanceId);
        paid=await f.ReadFactsAsync();Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2255,p,new(79,0,255,255))).Result);Check.Equal(paid,await f.ReadFactsAsync());
    }
    private static async Task CartProof()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var store=(MySqlStateStore)f.EntryStore;
        using(var wallet=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(new Items().Get(701081)!,2,DateTimeOffset.UtcNow)],
                new(Gold:8_000_000-f.Assets.Gold,Cera:50-f.Assets.Cera)),default))
        {wallet.Commit();f.Account=wallet.ProposedAccount;f.Assets=wallet.ProposedAssets;}
        var catalog=new Catalog();var items=new Items();var avatars=new Avatars();var now=DateTimeOffset.UtcNow;
        ImmutableArray<LocalCashBuySelection> lines=[new(LocalPremiumRules.Commodity,0,255,255),new(77,0,255,255),new(80,0,1,3)];
        var plan=LocalCashCartRules.Plan(f.Account,f.Assets,lines,now,catalog,items,avatars);
        var proof=new LocalPremiumPurchase(lines,now){QualitySeeds=plan.QualitySeeds};string original=await f.ReadFactsAsync();
        async Task Reject(LocalCharacter character,LocalAssetsSnapshot assets,LocalPremiumPurchase? input=null)
        {
            bool rejected=false;
            try {using var write=await store.PreparePremiumCartAsync(f.Account,f.Assets,character,assets,input??proof,catalog,items,avatars,default);}
            catch(InvalidDataException){rejected=true;}
            Check.True(rejected);Check.Equal(original,await f.ReadFactsAsync());
        }
        await Reject(plan.Character,plan.Assets with {Items=f.Assets.Items});
        var extra=plan.Assets.Items.Select(row=>row.Template.TemplateId==10?row with {Count=row.Count+1}:row).ToImmutableArray();
        await Reject(plan.Character,plan.Assets with {Items=extra});
        await Reject(f.Account.Selected!,plan.Assets);
        var special=plan.Character.Gameplay.SpecialAssets;
        var forged=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=special with
            {Items=special.Items.Select(row=>row.InstanceId==Guid.Empty?row with {Attributes=row.Attributes with {QualitySeed=row.Attributes.QualitySeed+1}}:row).ToImmutableArray()}}};
        await Reject(forged,plan.Assets);
        await Reject(plan.Character,plan.Assets,proof with {QualitySeeds=[]});
        var coupon=f.Assets.Items.Single(row=>row.Template.TemplateId==701081);
        ImmutableArray<LocalCashBuySelection> couponLines=[lines[0],new(88,0,255,255){CouponTemplate=701081,CouponSlot=coupon.Slot}];
        var couponPlan=LocalCashCartRules.Plan(f.Account,f.Assets,couponLines,now,catalog,items,avatars);
        var couponProof=new LocalPremiumPurchase(couponLines,now){QualitySeeds=couponPlan.QualitySeeds};
        var notConsumed=couponPlan.Assets with {Items=couponPlan.Assets.Items.Select(row=>row.InstanceId==coupon.InstanceId?coupon:row).ToImmutableArray()};
        await Reject(couponPlan.Character,notConsumed,couponProof);
        var solo=LocalPremiumRules.Plan(f.Account,f.Assets,new([lines[0]],now),catalog);
        await Reject(f.Account.Selected!,solo with {Items=solo.Items.Select(row=>row.InstanceId==coupon.InstanceId?row with {Count=3}:row).ToImmutableArray()},new([lines[0]],now));
        using var valid=await store.PreparePremiumCartAsync(f.Account,f.Assets,plan.Character,plan.Assets,proof,catalog,items,avatars,default);
        valid.Commit();Check.Equal(3u,valid.ProposedAssets.Items.Single(row=>row.Template.TemplateId==10).Count);
        Check.Equal(1,valid.ProposedAccount.Selected!.Gameplay.SpecialAssets.Items.Count(row=>row.Template.TemplateId==701080));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        string premium=resources.ReadCommerceText("etc/premiumlist_new.etc");
        LocalPremiumCatalog.RequireOverequipList(premium);
        Check.Throws<InvalidDataException>(()=>LocalPremiumCatalog.RequireOverequipList(premium.Replace("`[skin avatar]`","`[flag]`",StringComparison.Ordinal)));
        var c=new LocalCharacter(1,0,"contract",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(c,LocalPremiumRules.Commodity);LocalPremiumRules.RequireOffer(offer);
        Check.True(!catalog.TemplateIds.Contains(offer.TemplateId));
        foreach(uint unknown in new uint[]{100043,105772})Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(c,unknown));
        return Task.CompletedTask;
    }
    private sealed record SetProjection(LocalAccountSnapshot Account,LocalChannelKind Kind=LocalChannelKind.Town):SessionCommand;
    private sealed record ProjectionOutcome(LocalAccountSnapshot Account,LocalChannelKind Kind):IModuleOutcome
    {
        public string Status=>"Projection fixture";
        public ImmutableArray<IModuleState> StateChanges=>[Account,new LocalChannelState(Kind)];
    }
    private sealed class ProjectionExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var set=(SetProjection)command;
            return ValueTask.FromResult(new CommandEffect("projection",new ProjectionOutcome(set.Account with {OwnerGuid=context.SessionId},set.Kind)));
        }
    }
    private sealed class ProjectionHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("accepted"));
    }
    private static async Task Projection()
    {
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var c=new LocalCharacter(1,0,"projection",0,20,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,1715);
        var handler=LocalPremiumModule.Routes([new(key,new ProjectionHandler())],()=>now).Single().Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1715,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();bool fail=false;
        ValueTask Send(byte[] bytes,CancellationToken token)
        {if(fail)throw new IOException("Synthetic complete send failure");frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        await using var session=new GameSession(8,new ProjectionExecutor());
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);
        await session.SubmitAsync(new SetProjection(account));await handler.HandleAsync(packet,context,default);Check.Equal(0,frames.Count);
        account=account with {Premium=new(now.ToUnixTimeSeconds()+60)};
        await session.SubmitAsync(new SetProjection(account));await handler.HandleAsync(packet,context,default);
        Check.Equal(1,frames.Count);Check.Equal((ushort)66,frames[^1].Opcode);Check.Bytes(Convert.FromHexString("0200163C00000000000000"),frames[^1].Body);
        now=now.AddSeconds(1);await handler.HandleAsync(packet,context,default);Check.Equal(1,frames.Count);
        now=now.AddSeconds(59);fail=true;
        try{await handler.HandleAsync(packet,context,default);throw new InvalidOperationException("Send failure hidden");}catch(IOException){ }
        fail=false;await handler.HandleAsync(packet,context,default);Check.Equal(2,frames.Count);Check.Bytes(Convert.FromHexString("0200160000000000000000"),frames[^1].Body);
        await handler.HandleAsync(packet,context,default);Check.Equal(2,frames.Count);
        account=account with {Premium=new(now.ToUnixTimeSeconds()+120)};
        await session.SubmitAsync(new SetProjection(account));await handler.HandleAsync(packet,context,default);Check.Equal(3,frames.Count);
        await session.SubmitAsync(new SetProjection(account,LocalChannelKind.FreeDuel));await handler.HandleAsync(packet,context,default);
        Check.Equal(4,frames.Count);Check.Bytes(Convert.FromHexString("0200160000000000000000"),frames[^1].Body);
        var second=c with {Id=2};account=account with {Selected=second,Characters=[c,second]};
        await session.SubmitAsync(new SetProjection(account));await handler.HandleAsync(packet,context,default);Check.Equal(5,frames.Count);
        await using var reconnect=new GameSession(8,new ProjectionExecutor());await reconnect.SubmitAsync(new SetProjection(account));
        await handler.HandleAsync(packet,new RouteContext(reconnect,Send,(_,_)=>ValueTask.CompletedTask),default);Check.Equal(6,frames.Count);
        Check.Equal(120UL,LocalPremiumRules.Remaining(account.Premium,now));
    }
}
