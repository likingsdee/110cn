using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangTownUseTests
{
    private static readonly DateTimeOffset Now=new(2026,11,13,7,0,0,TimeSpan.Zero);
    private static LocalItemTemplate Potion=>PotionTests.Template(10);
    private static LocalItemTemplate Fatigue=>PotionTests.Template(7005);
    private static LocalItemTemplate Box=>PotionTests.Template(7004);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang town scene includes Seria0 without widening jade moves and rejects loading recovery or foreign channels",SceneGuards);
        yield return("Weiyang NPC2 shop15 proof uses temporary position preserves saved Seria and rejects foreign owner epoch",PurchaseProofs);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Weiyang MySQL Seria purchase in1260 preserves Selected saved town UID and rejects1261 with saved Seria",Purchase);
        yield return("Weiyang MySQL ordinary gift then recovery and Seria-only fatigue items share real Selected owner",GiftAndUse);
        yield return("Weiyang MySQL ordinary town-use scene cannot authorize jade mutation without dedicated proof",TownUseCannotMutateJade);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Weiyang actual PVF town126 Seria0 directly places NPC2 with shop15",ActualResources);
    }

    private static LocalAccountSnapshot Account()
    {
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",10000).Add("mp_max",8000).Add("inventory_limit",60000));
        var c=new LocalCharacter(1,0,"未央场景",0,100,0,0,stats,38,1,500,330,5,0,new('A',64))
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000,Mp=500,Fatigue=20},
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3149,1).Add(8718,1)}}};
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.Selected,[c],c);
    }
    private static LocalChannelState Channel(ushort area=0)=>new(LocalChannelKind.SpecialLobby,true,new(126,area,500,330,5)){SpecialChannelId=69};
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState? channel=null,
        params IModuleState[] extra)=>new(account.OwnerGuid,new(true,0,null,
            new IModuleState[]{account,assets,channel??Channel()}.Concat(extra).ToImmutableDictionary(s=>s.GetType())));

    private static Task SceneGuards()
    {
        var a=Account();var assets=new LocalAssetsSnapshot(a.OwnerGuid,a.Epoch,a.Selected!.Id,a.Selected.Revision,[]);
        var saved=LocalTownRules.Point(a.Selected);
        foreach(ushort area in new ushort[]{0,1,2})
        {
            var context=Context(a,assets,Channel(area));
            var scene=LocalChannelTownScene.CaptureTown(context,a);
            Check.True(scene is not null);scene!.RequireTown(a);
            Check.True(LocalChannelTownScene.ReadyTown(a,scene));
            Check.Equal(area==0,scene.IsSeriaRoom);
            Check.Equal($"channel69:126:{area}:selection0",scene.TownIdentity);
            Check.Equal((ushort)126,scene.TownCharacter(a).Town);Check.Equal(area,scene.TownCharacter(a).Area);
            Check.Equal(saved,LocalTownRules.Point(a.Selected));Check.Equal(LocalEntryPhase.Selected,a.Phase);
            if(area==0)Check.Throws<InvalidDataException>(()=>LocalWeiyangAssetScene.Capture(context,a));
            else Check.True(LocalWeiyangAssetScene.Capture(context,a) is not null);
        }
        var channel=Channel();
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},
            channel with {SpecialChannelId=67},channel with {Kind=LocalChannelKind.Town},
            channel with {Position=new(38,1,500,330,5)},channel with {Position=new(126,3,500,330,5)}})
            Check.True(LocalChannelTownScene.CaptureTown(Context(a,assets,invalid),a) is null);
        foreach(var phase in new[]{LocalDungeonPhase.Loading,LocalDungeonPhase.Ready,LocalDungeonPhase.Selecting})
        {
            var run=new LocalDungeonState(a.OwnerGuid,a.Epoch,a.Selected.Id,phase,246,[],null,0);
            Check.True(LocalChannelTownScene.CaptureTown(Context(a,assets,channel,run),a) is null);
        }
        var recovery=new LocalTownRecovery(a.OwnerGuid,a.Epoch,a.Selected.Id,Guid.NewGuid()){WeiyangChannel=true};
        Check.True(LocalChannelTownScene.CaptureTown(Context(a,assets,channel,recovery),a) is null);
        Check.True(LocalChannelTownScene.CaptureTown(Context(a,assets) with {SessionId=Guid.NewGuid()},a) is null);
        Check.True(LocalChannelTownScene.CaptureTown(Context(a,assets),a with {Phase=LocalEntryPhase.TownLoading}) is null);
        var scene0=LocalChannelTownScene.CaptureTown(Context(a,assets),a)!;
        Check.True(!LocalChannelTownScene.ReadyTown(a,scene0 with {Owner=Guid.NewGuid()}));
        Check.True(!LocalChannelTownScene.ReadyTown(a,scene0 with {Epoch=a.Epoch+1}));
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalCommerceCatalog,ILocalItemTemplates,ILocalFatigueItemCatalog
    {
        private readonly LocalNpcOffer _offer=new(10,5,false){Purchase=new(Potion,[],null,1)};
        public LocalItemTemplate? Get(uint id)=>id switch{10=>Potion,7004=>Box,7005=>Fatigue,_=>null};
        public void RequireNpc(LocalCharacter character,uint npc)
        {
            if(character.Town!=126||character.Area!=0||npc!=2)
                throw new InvalidDataException("Synthetic native placement requires NPC2 in actual1260");
        }
        public void RequireSale(LocalCharacter character,uint npc,uint shop)
        {RequireNpc(character,npc);if(shop!=15)throw new InvalidDataException("NPC2 owns shop15 only");}
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
        {RequireSale(character,npc,shop);return template==10?_offer:throw new InvalidDataException("Unknown product");}
        public ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
        {RequireNpc(character,npc);return [_offer];}
        public LocalGiftBoxDefinition? FindGiftBox(uint id)=>id!=7004?null:new(Box,-1,
            [new([new(10,2,Potion),new(7005,1,Fatigue)],[])]);
        public LocalFatigueItemDefinition? GetFatigueItem(uint id)=>id==7005?new(Fatigue,30,100,0,null,["seria room"]):null;
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("No cash offer");
        public uint SalePrice(uint template)=>throw new InvalidDataException("No sale");
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException("No disassembly");
    }
    private sealed class Towns:ILocalTownRoutes
    {
        // Keep the production catalog's ordinary home identity. Channel proof,
        // rather than the saved home coordinates, supplies the Seria place.
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)
            =>town==38&&area==1||town==126&&area<=2;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static Task PurchaseProofs()
    {
        var a=Account();var before=new LocalAssetsSnapshot(a.OwnerGuid,a.Epoch,a.Selected!.Id,a.Selected.Revision,[]){Gold=500};
        var scene=LocalChannelTownScene.CaptureTown(Context(a,before),a)!;var catalog=new Catalog();
        var proof=new LocalNpcPurchaseProof(new(31,10,2,2,15),Now,0){TownScene=scene};
        var plan=LocalNpcPurchaseRules.Plan(a,before,proof,catalog);
        Check.Equal(490L,plan.Assets.Gold);Check.Equal(2u,LocalItemRules.All(plan.Assets).Single().Count);
        Check.Equal(LocalTownRules.Point(a.Selected),LocalTownRules.Point(plan.Character));
        LocalNpcPurchaseRules.Validate(a,before,plan.Character,plan.Assets,proof,catalog);
        foreach(var invalid in new[]{scene with {Owner=Guid.NewGuid()},scene with {Epoch=scene.Epoch+1},
            scene with {CharacterId=2},scene with {Position=scene.Position with {Area=1}}})
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(a,before,proof with {TownScene=invalid},catalog));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(a,before,proof with {TownScene=null},catalog));
        Check.Equal(500L,before.Gold);Check.True(before.Items.IsEmpty);Check.Equal(LocalEntryPhase.Selected,a.Phase);
        return Task.CompletedTask;
    }

    private sealed class Fixture:IAsyncDisposable
    {
        public required QuestCinematicTests.Fixture F;
        public readonly Catalog Catalog=new();
        public LocalChannelState Channel=WeiyangTownUseTests.Channel();
        public LocalCommerceReplay? Replay;
        public CommandContext Context()
        {
            var c=F.Context();var modules=c.Snapshot.Modules!.SetItem(typeof(LocalChannelState),Channel);
            if(Replay is not null)modules=modules.SetItem(typeof(LocalCommerceReplay),Replay);
            return c with {Snapshot=c.Snapshot with {Modules=modules}};
        }
        public LocalCommerceExecutor Commerce=>new(F.AssetsStore,Catalog,Catalog,new FoundationExecutor(),clock:()=>Now);
        public async Task<LocalCommerceOutcome> Trade(SessionCommand command,LocalCommerceStatus expected)
        {
            var effect=await Commerce.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalCommerceOutcome)committed.Outcome!;
            Check.True(result.Result==expected,$"Expected {expected}, got {result.Result}: {result.Reason}");
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalCommerceReplay replay:Replay=replay;break;}
            return result;
        }
        public static async Task<Fixture> Create(bool gift=false)
        {
            var f=await QuestCinematicTests.Fixture.CreateMySql();
            try
            {
                var c=f.Account.Selected!;
                await f.Save(c with {Level=100,Stats=c.Stats with {Values=c.Stats.Values.SetItem("hp_max",10000).SetItem("mp_max",8000)},
                    Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
                        {Hp=1000,Mp=500,Fatigue=20,FatigueDay=LocalProgressionRules.DayKey(Now)}}});
                await f.Position(38,1,500,330);
                var grants=gift?ImmutableArray.Create(LocalGiftBoxRules.Grant(Box,1,Now)):ImmutableArray<LocalAssetGrant>.Empty;
                var planned=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new(Gold:500),preferQuickSlots:false);
                using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
                f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
                return new(){F=f};
            }
            catch{await f.DisposeAsync();throw;}
        }
        public ValueTask DisposeAsync()=>F.DisposeAsync();
    }

    private static async Task Purchase()
    {
        await using var f=await Fixture.Create();var saved=LocalTownRules.Point(f.F.Account.Selected!);
        var request=new LocalNpcBuyCommand(31,10,2,2,15);
        await f.Trade(request,LocalCommerceStatus.Bought);
        var product=LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==10);
        Check.True(product.InstanceId!=Guid.Empty);Check.Equal(2u,product.Count);Check.Equal(490L,f.F.Assets.Gold);
        await f.Trade(request,LocalCommerceStatus.Replayed);
        Check.Equal(490L,f.F.Assets.Gold);Check.Equal(2u,LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==10).Count);
        f.Channel=Channel(1);var before=f.F.Assets;
        await f.Trade(request with {Seq=32},LocalCommerceStatus.Rejected);
        Check.True(LocalItemRules.SameAssets(before,f.F.Assets));Check.Equal(before.Revision,f.F.Assets.Revision);
        Check.Equal(LocalEntryPhase.Selected,f.F.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.F.Account.Selected!));
        var cold=await f.F.EntryStore.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,cold.Phase);Check.Equal(saved,LocalTownRules.Point(cold.Selected!));
        var assets=await f.F.AssetsStore.ReadAssetsAsync(cold,default);
        Check.Equal(product.InstanceId,LocalItemRules.All(assets).Single(r=>r.Template.TemplateId==10).InstanceId);Check.Equal(490L,assets.Gold);
        f.Channel=Channel();var scene=LocalChannelTownScene.CaptureTown(f.Context(),f.F.Account)!;
        var proof=new LocalNpcPurchaseProof(request with {Seq=33,Count=1},Now,0){TownScene=scene};
        var plan=LocalNpcPurchaseRules.Plan(f.F.Account,f.F.Assets,proof,f.Catalog);
        foreach(var stale in new[]{scene with {Owner=Guid.NewGuid()},scene with {Epoch=scene.Epoch+1}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {
                using var write=await f.F.AssetsStore.PrepareNpcPurchaseAsync(f.F.Account,f.F.Assets,plan.Character,plan.Assets,
                    proof with {TownScene=stale},f.Catalog,default);
            });
        Check.True(LocalItemRules.SameAssets(assets,await f.F.AssetsStore.ReadAssetsAsync(f.F.Account,default)));
    }

    private static async Task GiftAndUse()
    {
        await using var f=await Fixture.Create(gift:true);var saved=LocalTownRules.Point(f.F.Account.Selected!);
        ushort box=LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==7004).Slot;
        await f.Trade(new LocalCashPackageOpenCommand(41,box),LocalCommerceStatus.PackageOpened);
        Check.True(LocalItemRules.All(f.F.Assets).All(r=>r.Template.TemplateId!=7004));
        var potion=LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==10);
        Check.Equal(2u,potion.Count);
        var use=new LocalPotionUseCommand(42,potion.Slot,0,1,10);
        var executor=new LocalPotionExecutor(f.F.AssetsStore,new PotionTests.Catalog(),new FoundationExecutor(),()=>Now.ToUnixTimeMilliseconds());
        var effect=await executor.ExecuteAsync(use,f.Context(),default);using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null,(effect.Outcome as LocalPotionOutcome)?.Reason??"Potion was not prepared");
            Check.True(prepared!.Commit() is null);var result=(LocalPotionOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalPotionStatus.Used,result.Result);f.F.Account=result.Account;f.F.Assets=result.Assets!;
        }
        Check.True(f.F.Account.Selected!.Gameplay.Progression.Hp>1000);
        Check.Equal(1u,LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==10).Count);
        var fatigue=LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==7005);
        var fatigueExecutor=new LocalFatigueItemExecutor(f.F.AssetsStore,f.Catalog,new Towns(),new FoundationExecutor(),()=>Now.ToUnixTimeMilliseconds());
        var fatigueEffect=await fatigueExecutor.ExecuteAsync(new LocalFatigueItemCommand(43,fatigue.Slot,0),f.Context(),default);
        using(var prepared=fatigueEffect.Prepared)
        {
            Check.True(prepared is not null,(fatigueEffect.Outcome as LocalFatigueItemOutcome)?.Reason??"Fatigue was not prepared");
            Check.True(prepared!.Commit() is null);var result=(LocalFatigueItemOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalFatigueItemStatus.Used,result.Result);f.F.Account=result.Account;f.F.Assets=result.Assets!;
        }
        Check.Equal((ushort)50,f.F.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.True(LocalItemRules.All(f.F.Assets).All(r=>r.Template.TemplateId!=7005));
        Check.Equal(LocalEntryPhase.Selected,f.F.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.F.Account.Selected));
        var durable=await f.F.EntryStore.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,durable.Phase);Check.Equal(saved,LocalTownRules.Point(durable.Selected!));
        Check.Equal((ushort)50,durable.Selected!.Gameplay.Progression.Fatigue);
        Check.True(LocalItemRules.SameAssets(f.F.Assets,await f.F.AssetsStore.ReadAssetsAsync(durable,default)));
    }

    private static async Task TownUseCannotMutateJade()
    {
        await using var f=await Fixture.Create(gift:true);
        var before=f.F.Assets;var owner=f.F.Account;
        var scene=LocalChannelTownScene.CaptureTown(f.Context(),owner)!;
        var source=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==7004);
        // Same complete, supported real-jade template/option core as the existing
        // WeiyangAssetTests vectors. Its only missing fact is a dedicated recipe.
        var template=new LocalItemTemplate(101,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")};
        var attributes=new LocalItemAttributes(1,0){WeiyangOdd=new(new(6,-30,0))};
        var next=LocalAssetMutations.PlanChange(owner,before,[new(source.InstanceId,1,source)],
            [new(template,1,attributes,ImmutableArray.Create(new byte[119]),[])],new(),preferQuickSlots:false);
        var jade=LocalItemRules.All(next).Single(row=>row.Location==47);
        Check.True(LocalItemRules.ValidTemplate(jade.Template));
        Check.True(LocalWeiyangAssetRules.Position(jade));
        Check.True(LocalWeiyangAssetRules.SupportedNew(jade));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangAssetRules.RequireUnchanged(before,next));
        bool rejected=false;
        try
        {
            using var write=await f.F.AssetsStore.PrepareTownSceneGameplayChangeAsync(owner,before,owner.Selected!,next,scene,default);
        }
        catch(InvalidDataException){rejected=true;}
        var cold=await f.F.AssetsStore.ReadAssetsAsync(owner,default);
        Check.True(LocalItemRules.SameAssets(before,cold));
        Check.Equal(before.Revision,cold.Revision);
        Check.True(rejected,"A town-use scene accepted an ordinary source debit plus new jade without its dedicated generation proof");
    }

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var townPath=provider.ReadIndex("town",1024*1024).Entries[126];
        string town=provider.ReadText(townPath,1024*1024);
        var area=Regex.Match(town,@"\[area\]\s*0\s*`([^`]+)`",RegexOptions.IgnoreCase);
        Check.True(area.Success);string mapPath="map/"+area.Groups[1].Value;
        string map=provider.ReadText(mapPath,1024*1024);
        Check.True(map.Contains("Seria_Room/",StringComparison.OrdinalIgnoreCase));
        var npcs=Regex.Match(map,@"\[NPC\](.*?)\[/NPC\]",RegexOptions.IgnoreCase|RegexOptions.Singleline);
        Check.True(npcs.Success&&Regex.IsMatch(npcs.Groups[1].Value,@"(?:^|\s)2\s+`\[(?:left|right)\]`",RegexOptions.IgnoreCase));
        var npcPath=provider.ReadIndex("npc",1024*1024).Entries[2];
        Check.True(npcPath.EndsWith("/Seria.npc",StringComparison.OrdinalIgnoreCase));
        Check.True(Regex.IsMatch(provider.ReadText(npcPath,1024*1024),@"\[item shop\]`?\s+15\b",RegexOptions.IgnoreCase));
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var account=Account();var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
        var scene=LocalChannelTownScene.CaptureTown(Context(account,assets),account)!;
        var buyer=scene.TownCharacter(account);
        commerce.RequireSale(buyer,2,15);
        Check.True(!commerce.NpcPurchaseOffers(buyer,2).IsDefaultOrEmpty);
        Check.Throws<InvalidDataException>(()=>commerce.RequireSale(buyer with {Area=1},2,15));
        return Task.CompletedTask;
    }
}
