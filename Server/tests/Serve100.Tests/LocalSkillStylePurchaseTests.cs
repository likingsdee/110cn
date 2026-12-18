using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic balances prove equal budgets; actual PVF verifies the service identity.
internal static class LocalSkillStylePurchaseTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SkillStyle821 purchase preserves first page and grants equal independent SP TP budgets",GrantBudget);
        yield return("SkillStyle821 full consumable bag purchase grants service without item and refuses invalid cart",FullBag);
        yield return("SkillStyle821 110CN service preserves full bag and rejects unknown source proofs",()=>FullBag(LocalSkillStyles.Client110SourceHash));
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("SkillStyle821 mixed purchase rollback forged plan replay owner reconnect and switch",()=>Storage(false));
        yield return("SkillStyle821 and premium mixed cart keep both entitlements atomic through rollback replay and reconnect",()=>Storage(true));
        yield return("SkillStyle821 Host purchase unlock Mode0 and N19 then duplicate C64 error20 retains live switching",HostPurchase);
        yield return("SkillStyle821 110CN mixed purchase rollback replay cold read and switch",()=>Storage(false,true));
        yield return("SkillStyle821 110CN Host purchase publishes entitlement and both skill pages before live switching",()=>HostPurchase(true));
        yield return("SkillStyle821 110CN legacy source redemption consumes one without charging and atomically survives rollback cold read and retry",LegacyRedemption);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 skill style100494 service and all job advancement free baselines preserve equal budgets",Actual);
        yield return("Actual110 skill style100494 resolves as immediate service and never ordinary821 inventory",Actual110);
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is 10 or 20 or 30 or 40
            ?new LocalSkillDefinition(id,true,1,0,[10],[],[],[],[],id==10?[10,20,30]:id==30?[0]:[50],[],id==10?(byte)1:(byte)0,"SYNTHETIC-STYLE",id!=30)
                {TpCosts=id==30?[2,3]:[],QuestDiscount=id==20?new(400,[5,10]):null}:null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(10,1,0)];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow is 1 or 2;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>growType==0?[]:[new(40,1)];
    }
    private sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id switch {
        700010=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64)),
        821=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,LocalSkillStyles.Client110SourceHash){PvfGiftItem=true},
        _=>null};}
    private sealed class Shop(string skillStyleHash=LocalSkillStyles.SourceHash):ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id switch
        {100494=>new(100494,821,1,5800){SkillStyle=new(skillStyleHash)},77=>new(77,700010,3,7),
            LocalPremiumRules.Commodity=>new(LocalPremiumRules.Commodity,LocalPremiumRules.TemplateId,1,0)
                {Gold=LocalPremiumRules.Gold,Premium=new(22,LocalPremiumRules.Duration,LocalPremiumRules.SourceHash)},
            _=>throw new InvalidDataException("Unknown style product")};
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private sealed class Avatars:ILocalCashAvatarCatalog
    {public LocalCashAvatarOffer Resolve(LocalCharacter c,uint commodity,byte flag,byte ability,byte model)
        =>commodity==80&&flag==0&&ability==1&&model==3?new(80,new(701080,LocalSpecialItemKind.Avatar,0,1,1,ushort.MaxValue,new string('C',64)),0,1,3,13):throw new InvalidDataException();}
    private static LocalGameplayProfile Profile()=>new([new(10,3,9),new(20,2,1),new(30,2,2)],
        new(0,17,11,0,156,156,0,100,80),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(400,1)},true);
    private static LocalCharacter Character()=>new(1,0,"style",0,22,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=Profile()};
    private static Task GrantBudget()
    {
        var skills=new Skills();var character=Character();
        var locks=Enumerable.Range(0,512).Select(i=>(byte)(i%2)).ToImmutableArray();
        var original=LocalSkillBuilds.InitializeDuel(character.Gameplay with {CommandLocks=locks});
        character=character with {Gameplay=original};
        var granted=LocalSkillStyles.Grant(character,skills);
        Check.True(granted.Skills.SequenceEqual(original.Skills));Check.Equal(original.Progression,granted.Progression);
        Check.Equal(original.DuelSkills,granted.DuelSkills);Check.Bytes(locks.ToArray(),granted.CommandLocks!.Value.ToArray());
        Check.Equal((byte)0,granted.SkillStyles!.Active);Check.True(granted.SkillStyles.Other.CommandLocks is null);
        // Saved17 plus paid ranks of10 (20+30), discounted20 (45+40).
        // Saved11 TP plus paid ranks of30 (2+3). Do not count free rank10.
        Check.Equal((ushort)152,granted.SkillStyles.Other.Sp);Check.Equal((ushort)16,granted.SkillStyles.Other.Tp);
        Check.True(granted.SkillStyles.Other.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,1,0)}));
        var page1=LocalSkillStyles.Switch(granted,0);
        var learned=LocalSkillsRules.Train(0,22,page1,new(1,0,[new(20,1,false),new(30,1,false)]),skills);
        var changed=page1 with {Skills=learned.Skills,Progression=page1.Progression with {Sp=learned.Sp,Tp=learned.Tp}};
        Check.Equal((ushort)107,changed.Progression.Sp);Check.Equal((ushort)14,changed.Progression.Tp);
        var restored=LocalSkillStyles.Switch(changed,1);
        Check.True(restored.Skills.SequenceEqual(original.Skills));Check.Equal(original.Progression,restored.Progression);
        Check.Equal((ushort)107,restored.SkillStyles!.Other.Sp);Check.Equal((ushort)14,restored.SkillStyles.Other.Tp);
        Check.True(restored.SkillStyles.Other.Skills.Any(s=>s.Id==20&&s.Level==1));
        Check.Equal(original.DuelSkills,restored.DuelSkills);Check.Bytes(locks.ToArray(),restored.CommandLocks!.Value.ToArray());
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillStyles.Grant(character with {Gameplay=granted},skills));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillStyles.Grant(character with {Gameplay=original with {Skills=original.Skills.Add(new(999,1,3))}},skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidateTransition(original,granted));
        var advanced=character with {Gameplay=original with {Progression=original.Progression with {GrowType=1}}};
        Check.True(LocalSkillStyles.Grant(advanced,skills).SkillStyles!.Other.Skills.Any(s=>s.Id==40&&s.Level==1));
        return Task.CompletedTask;
    }
    private static Task FullBag()=>FullBag(LocalSkillStyles.SourceHash);
    private static Task FullBag(string skillStyleHash)
    {
        var templateSource=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=Character() with {Stats=templateSource.Stats,StoredResourceHash=templateSource.SourceHash,Town=39,Area=0,X=2000,Y=240};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Coin=LocalEntryRules.InitialRevivalCoins};
        var items=new Items();var shop=new Shop(skillStyleHash);var skills=new Skills();var template=items.Get(700010)!;
        var full=assets with {Cera=10000,Items=Enumerable.Range(65,56).Concat(Enumerable.Range(3,6)).Select(slot=>
            new LocalItemAsset(Guid.NewGuid(),template,100,0,(ushort)slot,new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray()};
        var funded=account with {Cera=10000};
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        ImmutableArray<LocalCashBuySelection> lines=[new(100494,0,255,255)];
        var plan=LocalCashCartRules.Plan(funded,full,lines,now,shop,items,null,skills:skills);
        Check.Equal(4200L,plan.Assets.Cera);Check.True(plan.Assets.Items.SequenceEqual(full.Items));
        Check.True(plan.Assets.Items.All(row=>row.Template.TemplateId!=821));Check.True(plan.Character.Gameplay.SkillStyles is not null);
        Check.Throws<LocalSkillRuleException>(()=>LocalCashCartRules.Plan(funded,full,[lines[0],lines[0]],now,shop,items,null,skills:skills));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(funded,full,lines,now,shop,items,null));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(funded with {Cera=5799},full with {Cera=5799},lines,now,shop,items,null,skills:skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.RequireOffer(shop.ResolveCash(account.Selected!,100494) with {Premium=new(22,604800,LocalSkillStyles.SourceHash)}));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.RequireOffer(shop.ResolveCash(account.Selected!,100494) with {SkillStyle=new(new string('F',64))}));
        Check.True(account.Selected!.Gameplay.SkillStyles is null);Check.Equal(10000L,full.Cera);
        return Task.CompletedTask;
    }
    private static async Task Storage(bool withPremium,bool client110=false)
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var skills=new Skills();var shop=new Shop(client110?LocalSkillStyles.Client110SourceHash:LocalSkillStyles.SourceHash);var items=new Items();var avatars=new Avatars();
        var store=(MySqlStateStore)f.EntryStore;
        await f.Save(f.Account.Selected! with {Gameplay=Profile()});
        using(var wallet=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:20000-f.Assets.Cera,Gold:3_000_000-f.Assets.Gold)),default))
        {wallet.Commit();f.Account=wallet.ProposedAccount;f.Assets=wallet.ProposedAssets;}
        var lines=ImmutableArray.Create(new LocalCashBuySelection(100494,0,255,255),new LocalCashBuySelection(77,0,255,255),new LocalCashBuySelection(80,0,1,3));
        if(withPremium)lines=lines.Add(new(LocalPremiumRules.Commodity,0,255,255));
        var now=DateTimeOffset.UtcNow;var initial=await f.ReadFactsAsync();var plan=LocalCashCartRules.Plan(f.Account,f.Assets,lines,now,shop,items,avatars,skills:skills);
        var proof=new LocalSkillStylePurchase(lines,now,plan.QualitySeeds);
        async Task Reject(LocalCharacter c,LocalAssetsSnapshot a)
        {bool refused=false;try{using var forged=await store.PrepareSkillStyleCartAsync(f.Account,f.Assets,c,a,proof,shop,items,avatars,skills,default);}catch(InvalidDataException){refused=true;}Check.True(refused);Check.Equal(initial,await f.ReadFactsAsync());}
        await Reject(plan.Character,plan.Assets with {Items=f.Assets.Items});
        if(withPremium)await Reject(plan.Character,plan.Assets with {Premium=f.Assets.Premium});
        await Reject(plan.Character with {Gameplay=plan.Character.Gameplay with {SkillStyles=plan.Character.Gameplay.SkillStyles! with {Other=new([],ushort.MaxValue,0)}}},plan.Assets);
        var executor=new LocalCommerceExecutor(store,shop,items,new FoundationExecutor(),avatars,()=>now,skills:skills);
        var buy=new LocalCashBuyCommand(821,lines.Select(l=>l.Commodity).ToImmutableArray()){Selections=lines};
        async Task<LocalCommerceOutcome> Buy(LocalCommerceReplay? replay=null)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(buy,context,default);using var prepared=effect.Prepared;
            var outcome=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}return outcome;
        }
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_style BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='style rollback'");
        try
        {Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy()).Result);Check.Equal(initial,await f.ReadFactsAsync());Check.Equal(20000L,(await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_style");}
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        var result=await Buy();Check.Equal(LocalCommerceStatus.CashBought,result.Result);Check.True(result.RefreshSkillStyles);Check.Equal(withPremium,result.PremiumChanged);
        Check.Equal(14180L,f.Assets.Cera);Check.Equal(3_000_000L-(withPremium?LocalPremiumRules.Gold:0),f.Assets.Gold);Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==700010).Count);
        Check.Equal(1,f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(r=>r.Template.TemplateId==701080));Check.Equal((ushort)152,f.Account.Selected.Gameplay.SkillStyles!.Other.Sp);
        Check.True(Profile().Skills.SequenceEqual(f.Account.Selected.Gameplay.Skills));Check.Equal(Profile().Progression,f.Account.Selected.Gameplay.Progression);
        Guid itemUid=f.Assets.Items.Single(row=>row.Template.TemplateId==700010).InstanceId;
        Guid avatarUid=f.Account.Selected.Gameplay.SpecialAssets.Items.Single(row=>row.Template.TemplateId==701080).InstanceId;
        Check.True(itemUid!=Guid.Empty);Check.True(avatarUid!=Guid.Empty);
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(result.Replay)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy()).Result);Check.Equal(revision,f.Assets.Revision);
        var oldAccount=f.Account;await f.Reconnect(Guid.NewGuid());
        Check.Equal(withPremium?now.ToUnixTimeSeconds()+LocalPremiumRules.Duration:0,f.Account.Premium.ConquerorExpiresAt);
        Check.Equal(f.Account.Premium,f.Assets.Premium);Check.Equal((ushort)152,f.Account.Selected!.Gameplay.SkillStyles!.Other.Sp);
        Check.Equal(itemUid,f.Assets.Items.Single(row=>row.Template.TemplateId==700010).InstanceId);
        Check.Equal(avatarUid,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(row=>row.Template.TemplateId==701080).InstanceId);
        bool fenced=false;try{using var stale=await store.PrepareSkillStyleCartAsync(oldAccount,f.Assets,plan.Character,plan.Assets,proof,shop,items,avatars,skills,default);}catch(Exception ex)when(ex is LocalEntryLeaseException or InvalidDataException or LocalSkillRuleException){fenced=true;}Check.True(fenced);
        var skillExecutor=new LocalSkillsExecutor(store,skills,new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        async Task<LocalGameplayOutcome> Switch(byte current)
        {var effect=await skillExecutor.ExecuteAsync(new LocalSkillStyleSwitchCommand(current),f.Context(),default);using var p=effect.Prepared;var o=(LocalGameplayOutcome)(p?.Commit()??p?.Success??effect).Outcome!;if(o.Apply){f.Account=o.Account;f.Assets=o.Assets!;}return o;}
        Check.Equal(LocalGameplayStatus.SkillStyleSwitched,(await Switch(0)).Result);Check.Equal((byte)1,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal(LocalGameplayStatus.Rejected,(await Switch(0)).Result);await f.Reconnect(Guid.NewGuid());Check.Equal((byte)1,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal(LocalGameplayStatus.SkillStyleSwitched,(await Switch(1)).Result);Check.Equal((ushort)17,f.Account.Selected!.Gameplay.Progression.Sp);
    }
    private sealed record PurchaseBootstrap:SessionCommand;
    private sealed record PurchaseSnapshot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticSkillPurchase";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,
        new LocalDisguiseState(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,new(44,65,0,1,LocalDisguiseRules.Book,0),
            Assets.Revision,Assets.AccountRevision,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),Account.Selected.Town,Account.Selected.Area,
            2,5002,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+600)];}
    private sealed class PurchaseOwner(QuestCinematicTests.Fixture fixture,MySqlStateStore store,bool client110=false):ICommandExecutor
    {
        private readonly LocalCommerceExecutor _executor=new(store,new Shop(client110?LocalSkillStyles.Client110SourceHash:LocalSkillStyles.SourceHash),new Items(),
            new LocalSkillsExecutor(store,new Skills(),new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor()),skills:new Skills());
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is PurchaseBootstrap?ValueTask.FromResult(new CommandEffect("SyntheticSkillPurchase",new PurchaseSnapshot(fixture.Account,fixture.Assets))):_executor.ExecuteAsync(command,context,token);
    }
    private static Task HostPurchase()=>HostPurchase(false);
    private static async Task HostPurchase(bool client110)
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await f.Save(f.Account.Selected! with {Gameplay=Profile()});
        var store=(MySqlStateStore)f.EntryStore;
        using(var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:10000-f.Assets.Cera)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await using var owner=new GameSession(8,new PurchaseOwner(f,store,client110));await f.Reconnect(owner.Id);await owner.SubmitAsync(new PurchaseBootstrap());
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true,ChannelId=19,Client110Bridge=client110};
        var handlers=client110
            ?Client110MallGiftModule.CreateBridgeParts(new Shop(LocalSkillStyles.Client110SourceHash),null,null,null,()=>DateTimeOffset.UtcNow).Commands
            :LocalCommerceModule.Routes().Concat(LocalSkillsModule.Routes([])).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        if(client110)handlers[260]=Client110AssetsSkillsModule.CommandRoutes().Single(r=>r.Key.Opcode==260).Value;
        async Task Call(ushort opcode,ushort sequence,byte[] body)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handlers[opcode].HandleAsync(packet,context,deadline.Token);
        }
        await Call(64,50,CommerceTests.CashCartBody(100494));
        Check.Equal((ushort)64,frames[0].Opcode);Check.Equal((byte)1,frames[0].Body[0]);
        var notices=frames.Where(frame=>frame.Opcode==2).ToArray();Check.Equal(2,notices.Length);
        if(client110)
        {
            Check.Equal((byte)0,notices[0].Body[0]);Check.Equal((byte)0,notices[0].Body[^20]);
            Check.Equal((byte)1,notices[1].Body[0]);
        }
        else
        {
            Check.Equal((byte)1,notices[0].Body[0]);Check.Equal((byte)0,notices[0].Body[144]);
            Check.Equal((byte)0,notices[1].Body[0]);Check.Equal((byte)0,notices[1].Body[^6]);
        }
        // Purchase refresh must retain the CHANNELINFO identity and an already active disguise.
        foreach(var notice in notices){Check.Equal(client110?(byte)1:(byte)0,notice.Body[3]);Check.Equal((byte)19,notice.Body[4]);}
        if(!client110)Check.Equal(((byte)2,5002u),DisguiseTests.ReadSceneDisguise(notices[1].Body));
        int mode0=frames.FindIndex(frame=>frame.Opcode==2&&frame.Body[0]==0),tree=frames.FindIndex(frame=>frame.Opcode==19);
        Check.True(mode0>0&&tree>mode0);
        // Independent protobuf vector: A17/11 with10r3(slot9),20r2(slot1),30r2(slot2); B152/16 with10r1(slot0).
        Check.Bytes(Convert.FromHexString("2F0000000813121C0811100B1A060809100A18031A060801101418021A060802101E1802120D08980110101A060800100A1801"),frames[tree].Body);
        Check.Equal(4200L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SkillStyles is not null);
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.All(row=>row.Template.TemplateId!=821));
        string purchased=await f.ReadFactsAsync();long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await Call(64,51,CommerceTests.CashCartBody(100494));
        var rejected=frames.Single();Check.Equal((ushort)64,rejected.Opcode);
        Check.Bytes(Convert.FromHexString("00140000FFFFFFFF8E880100000000000000000000000000"),rejected.Body);
        Check.Equal(purchased,await f.ReadFactsAsync());Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.Equal(4200L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);Check.True(owner.Snapshot.Active);
        await Call(260,52,[0,0,0,0,0]);
        Check.True(frames.FindIndex(frame=>frame.Opcode==19)>=0);
        Check.Equal((ushort)260,frames[^1].Opcode);Check.Bytes([1,1],frames[^1].Body);
        Check.Equal((byte)1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal(4200L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);Check.True(owner.Snapshot.Active);
    }
    private static Task Actual110()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var offer=catalog.ResolveCash(Character(),LocalSkillStyles.Commodity);LocalSkillStyles.RequireOffer(offer);
        Check.Equal(new LocalSkillStyleOffer(LocalSkillStyles.Client110SourceHash),offer.SkillStyle!);
        Check.True(!catalog.TemplateIds.Contains(LocalSkillStyles.TemplateId));
        Check.True(catalog.Client110CashTemplates.All(row=>row.TemplateId!=LocalSkillStyles.TemplateId));
        var items=new LocalPvfItemTemplates(resources);items.Prepare([LocalSkillStyles.TemplateId]);
        Check.Equal(LocalSkillStyles.Client110SourceHash,items.Get(LocalSkillStyles.TemplateId)!.ResourceHash);
        return Task.CompletedTask;
    }
    private static async Task LegacyRedemption()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await f.Save(f.Account.Selected! with {Gameplay=Profile()});
        var store=(MySqlStateStore)f.EntryStore;var items=new Items();var skills=new Skills();var shop=new Shop(LocalSkillStyles.Client110SourceHash);
        using(var grant=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(821)!,2,new(0,0))],new()),default))
        {grant.Commit();f.Account=grant.ProposedAccount;f.Assets=grant.ProposedAssets;}
        var source=f.Assets.Items.Single(row=>row.Template.TemplateId==821);
        var proof=new LocalSkillStylePurchase([],DateTimeOffset.UtcNow,[]){LegacySource=new(source,new string('A',64))};
        var plan=LocalSkillStyles.PlanLegacyRedemption(f.Account,f.Assets,proof,shop,items,skills);
        Check.Equal(f.Assets.Cera,plan.Assets.Cera);Check.Equal(f.Assets.Gold,plan.Assets.Gold);
        Check.Equal(1u,plan.Assets.Items.Single(row=>row.InstanceId==source.InstanceId).Count);
        Check.Equal((ushort)152,plan.Character.Gameplay.SkillStyles!.Other.Sp);
        Check.True(Profile().Skills.SequenceEqual(plan.Character.Gameplay.Skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.PlanLegacyRedemption(f.Account,f.Assets,
            proof with {LegacySource=proof.LegacySource! with {Item=source with {InstanceId=Guid.NewGuid()}}},shop,items,skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.PlanLegacyRedemption(f.Account,f.Assets,
            proof with {Lines=[new(100494,0,255,255)]},shop,items,skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidatePurchase(f.Account,f.Assets,plan.Character,
            plan.Assets with {Cera=plan.Assets.Cera+1},proof,shop,items,null,skills));
        string initial=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_style_redemption BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='style redemption rollback'");
        try
        {
            await AvatarCompoundTests.ExpectPrepareFault(()=>store.PrepareSkillStyleCartAsync(f.Account,f.Assets,plan.Character,plan.Assets,
                proof,shop,items,null,skills,default),"style redemption rollback");
            Check.Equal(initial,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_style_redemption");}
        using(var write=await store.PrepareSkillStyleCartAsync(f.Account,f.Assets,plan.Character,plan.Assets,proof,shop,items,null,skills,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        long cera=f.Assets.Cera;var old=f.Account;
        Check.True(f.Assets.Receipts.ContainsKey("skill-style:legacy821:"+source.InstanceId.ToString("N")));
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(cera,f.Assets.Cera);Check.Equal(1u,f.Assets.Items.Single(row=>row.InstanceId==source.InstanceId).Count);
        Check.Equal((ushort)152,f.Account.Selected!.Gameplay.SkillStyles!.Other.Sp);
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.PlanLegacyRedemption(f.Account,f.Assets,
            proof with {LegacySource=proof.LegacySource! with {Item=f.Assets.Items.Single(row=>row.InstanceId==source.InstanceId)}},shop,items,skills));
        Check.True(old.OwnerGuid!=f.Account.OwnerGuid);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();var offer=catalog.ResolveCash(Character(),100494);LocalSkillStyles.RequireOffer(offer);
        Check.True(!catalog.TemplateIds.Contains(821));Check.Equal(5800u,offer.Cera);Check.Equal(0u,offer.CharacterRestriction);
        var skills=new LocalSkillCatalog(resources);skills.Prepare(Enumerable.Range(0,16).Select(i=>(byte)i));
        int checkedPages=0;
        for(byte job=0;job<16;job++)
        for(byte branch=0;branch<=5;branch++)
        {
            if(branch!=0&&!skills.SupportsBranch(job,branch))continue;
            for(byte stage=0;stage<=3;stage++)
            {
                byte grow=(byte)(branch+(stage<<4));
                var free=new LocalGameplayProfile(skills.Initial(job),new(0,1234,37,0,156,156,0,100,80),LocalQuestState.Empty,true);
                free=LocalSkillsRules.Advance(job,100,free,grow,skills);
                var character=Character() with {Job=job,Level=100,Gameplay=free};
                var granted=LocalSkillStyles.Grant(character,skills);
                Check.Equal((ushort)1234,granted.SkillStyles!.Other.Sp);Check.Equal((ushort)37,granted.SkillStyles.Other.Tp);
                Check.Equal(free.Progression,granted.Progression);Check.True(free.Skills.SequenceEqual(granted.Skills));
                Check.True(granted.SkillStyles.Other.Skills.Select(s=>(s.Id,s.Level)).OrderBy(s=>s.Id)
                    .SequenceEqual(free.Skills.Select(s=>(s.Id,s.Level)).OrderBy(s=>s.Id)));
                Check.True(granted.SkillStyles.Other.CommandLocks is null);checkedPages++;
            }
        }
        Check.True(checkedPages>=216);
        return Task.CompletedTask;
    }
}
