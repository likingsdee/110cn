using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang 69 two qualified players invite and join in the lobby",TwoPlayerLobby);
        yield return("Weiyang special channel previews a compass from its confirmed entrance without changing saved town",ChannelPreview);
        yield return("Weiyang cleared boss room allows compass preview and direct chain admission while blocking active runs",ClearedBossRoomCompassPreviewAndChainEntry);
        yield return("Weiyang personal jade and compass pickups update only committed slots and replay the current inventory",PickupProjection);
        yield return("Weiyang ground rewards freeze complete odd compass recipes and round trip value equality",Recipes);
        yield return("Weiyang ground rejects missing mixed forged and cross-source recipe shapes",Rejected);
        if(Environment.GetEnvironmentVariable("PRIVATE110_PVF") is not null)
            yield return("Private110 Weiyang solo compass thresholds and full ground recipes across eighteen floors",SoloCompassDrops);
        yield return("Weiyang frozen actor roles distinguish dynamic allocation Boss and native static chest",ActorRoles);
        yield return("Weiyang prepared death readback admits one prospective revision and rejects foreign owners or skipped revisions",ReadbackRevision);
        yield return("Weiyang production ground stream is stable per source actor culture and rollback retry with bounded samples",StableRandom);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Weiyang all positive ground candidates generate complete typed acquisitions",Actual);}
    private static readonly LocalWeiyangGroundDomain Domain=new(Guid.Parse("79006D9B-AD18-44D9-AE13-690624A03232"),201,0,1,new('A',64),2,0,13,404,"boss");
    private sealed class Dungeon:ILocalWeiyangDungeonCatalog
    {
        public bool Altar {get;init;}
        public int CommonCount {get;init;}=21;
        public bool Party {get;init;}
        public int? CoinLimit {get;init;}
        public byte? RevivalBuff {get;init;}
        private static LocalWeiyangDungeonSource Source=>new("fixture",new('A',64));
        public string Hash=>new('A',64);
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[new(501,201,1,0,1,Party?[0,0,1,0,0,0,0]:[],Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[new(1,1,0,0,[],Compasses,[new(1,[new(RevivalBuff??0,1)])],Source,Source)];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[new(201,"miang devil palace",100,100,1,Party?4:1,1,1,0,1,true,
            [new(0,100,3,Altar?2:1,Altar?"BBNNEEAACCAA":"BBFFEE",
                [new("map",0,0,[new(11,[new(100,200,0)],"",Source)]),new("map",1,0,[new(12,[new(100,200,0)],"",Source)]),
                    new("boss",2,0,[new(13,[new(100,200,0)],"9 1 0 100 200 0 1 1 `[fixed]` `[boss]`",Source)]),
                    ..(Altar?new[]{new LocalWeiyangMapPlacement("map",1,1,[new(14,[new(300,400,0)],"",Source)])}:Array.Empty<LocalWeiyangMapPlacement>())],[new(0,0)],[new(2,0)])],
            ImmutableDictionary<string,int>.Empty.Add("common",CommonCount).Add("follower",Altar?1:0),
            ImmutableDictionary<string,ImmutableArray<uint>>.Empty.Add("common",[11]).Add("follower",[407000676]),Altar?[1,1]:[],Source,new('B',64)){SourceCoinLimit=CoinLimit}];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[new(0,"None",[],Source),
            new(143,"LimitMemberCoinLimit",["LimitMemberCoinLimit","2","0","300001338"],Source),
            new(144,"LimitMemberCoinLimit",["LimitMemberCoinLimit","4","0","300001338"],Source)];
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>Floors.FirstOrDefault(f=>f.Number==floor);
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>Compasses.FirstOrDefault(c=>c.ItemId==item);
        public LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon)=>Dungeons.FirstOrDefault(d=>d.Id==dungeon);
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>floor==1?new(1,
            new[]{"boss","common","follower"}.Select(role=>new LocalWeiyangMonsterDropGroups(role,[new("group",[new(101,100000)]),new("group single play",[new(501,100000)])])).ToImmutableArray(),Source):null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>Buffs.FirstOrDefault(b=>b.Id==id);
    }
    private sealed class Odd:ILocalWeiyangOddCatalog
    {
        private static LocalWeiyangOddSource Source=>new("fixture",new('A',64));
        public LocalWeiyangOddTemplate? GetTemplate(uint item)=>item==101?new(101,0,2,"[sealing]",["[real]"],Source):null;
        public LocalWeiyangOddOptionDefinition? GetOption(string key,string slot)=>key=="hp max"&&slot=="[real]"?new(key,slot,[-10,10,0,0,1,1,0],Source):null;
        public LocalWeiyangOddOptionResources GetOptionResources()=>new(10,1500,ImmutableDictionary<(string,string),LocalWeiyangOddOptionDefinition>.Empty.Add(("hp max","[real]"),GetOption("hp max","[real]")!),Source);
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>floor==1?new(1,ImmutableDictionary<string,ImmutableArray<LocalWeiyangOddOptionBand>>.Empty.Add("[real]",[new("hp max",1,2,1)]),new([0,1],[]),Source):null;
        public LocalWeiyangOddCompoundResources GetCompoundResources()=>new([],[],[],[],[new(101,"seal",1,[])],[],[],[],[],[],Source);
        public LocalWeiyangOddSealResources GetSealResources()=>throw new InvalidOperationException();
        public LocalWeiyangOddDisjointResources GetDisjointResources()=>throw new InvalidOperationException();
    }
    private sealed class Templates:ILocalWeiyangAssetCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            101=>new(id,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")},
            501=>new(id,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,201)},
            _=>null
        };
    }
    private sealed class MissingTemplates:ILocalWeiyangAssetCatalog
    {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class Runtime:ILocalWeiyangRuntimeCatalog
    {
        public bool Chest {get;init;}
        public bool Altar {get;init;}
        public int ProjectionReads {get;private set;}
        public LocalWeiyangStaticProjection GetStaticProjection(uint id,byte maze)
        {
            ProjectionReads++;
            var start=new LocalDungeonRoom(0,0,11,[],1);
            var middle=new LocalDungeonRoom(1,0,12,Chest?[new(12,100,0)]:[],Altar?(byte)13:(byte)5);
            return new(new('B',64),new LocalDungeonDefinition(id,100,0,2,0,start)
            {BasisLevel=100,Difficulty=1,EntryFatigueCost=1,RoomFatigueCost=0,DisableClearReward=true,
                MazeIndex=maze,ResourceHash=new('D',64),Rooms=[start,middle,new(2,0,13,[new(9,100,3)],4),..(Altar?new[]{new LocalDungeonRoom(1,1,14,[],2)}:Array.Empty<LocalDungeonRoom>())]})
                {StaticChests=Chest?[new(id,maze,1,0,12,0,middle.Monsters[0],"[fixture]",new("fixture/chest.mob",new('A',64)))]:default};
        }
        public bool IsKnownMonster(uint code)=>code is 9 or 11||Chest&&code==12||Altar&&code==407000676;
    }
    private static LocalWeiyangGroundRules Rules()=>new(new Dungeon(),new Runtime(),new Odd(),new Templates());
    private static Task Recipes()
    {
        var rules=Rules();var rewards=rules.Generate(Domain,1,_=>0);Check.Equal(2,rewards.Length);
        Check.Equal(LocalItemKind.WeiyangOdd,rewards[0].Template!.Kind);Check.Equal(LocalItemKind.WeiyangCompass,rewards[1].Template!.Kind);
        foreach(var reward in rewards)
        {
            rules.ValidateRecipe(reward);LocalDungeonDropRules.ValidateReward(reward);
            var grant=LocalWeiyangGroundRewards.ToGrant(reward);
            var item=new LocalItemAsset(Guid.Empty,grant.Template,1,LocalWeiyangAssetRules.Inventory(grant.Template),LocalWeiyangAssetRules.FirstBagSlot(grant.Template),grant.Attributes,grant.Raw119,[]);
            Check.True(LocalWeiyangAssetRules.SupportedNew(item));
            Check.Equal(reward,JsonSerializer.Deserialize<LocalDungeonDropReward>(JsonSerializer.Serialize(reward))!);
            Check.Equal(grant.Template.Kind==LocalItemKind.WeiyangCompass?0U:1U,grant.Attributes.QualitySeed);Check.Equal(1U,grant.Count);
        }
        Check.Equal((byte)1,LocalWeiyangGroundRewards.ToGrant(rewards[0]).Attributes.Binding);
        Check.Equal(21,LocalWeiyangGroundRewards.ToGrant(rewards[1]).Attributes.WeiyangCompass!.NormalMonsterCount);
        Check.True(!JsonSerializer.Serialize(new LocalDungeonDropReward(100)).Contains("Weiyang",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        Check.Throws<InvalidDataException>(()=>new LocalWeiyangGroundRules(new Dungeon(),new Runtime(),new Odd(),new MissingTemplates()));
        var rules=Rules();var reward=rules.Generate(Domain,1,_=>0)[0];
        foreach(var altered in new[]{reward with {Weiyang=null},reward with {Gold=1},reward with {QualitySeed=2},reward with {StackCount=2},reward with {PvfDungeonReward=true},reward with {ExpiresAt=123},reward with {Mythology=new(new('A',64),1,2,3,4,5,6)}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(altered));
        var recipe=reward.Weiyang!;
        Check.Throws<InvalidDataException>(()=>rules.ValidateRecipe(reward with {Weiyang=recipe with {RollIndex=1}}));
        Check.Throws<InvalidDataException>(()=>rules.ValidateRecipe(reward with {Weiyang=recipe with {Generation=recipe.Generation+" "}}));
        var generated=JsonSerializer.Deserialize<LocalWeiyangOddPlan>(recipe.Generation)!;
        var forged=generated with {State=generated.State with {First=generated.State.First! with {Value=3}}};
        Check.Throws<InvalidDataException>(()=>rules.ValidateRecipe(reward with {Weiyang=recipe with {Generation=JsonSerializer.Serialize(forged)}}));
        Check.Throws<InvalidDataException>(()=>rules.ValidateRecipe(reward with {Weiyang=recipe with {Domain=Domain with {Role="common"}}}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(new LocalDungeonDropReward(1){Weiyang=recipe}));
        return Task.CompletedTask;
    }
    private sealed class Inner:ILocalDungeonDropCatalog
    {
        public int Calls;
        public string Hash=>new('F',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return [new(123)];}
    }
    private static Task ActorRoles()
    {
        var resources=new Dungeon();var runtime=new Runtime{Chest=true};var compassTemplate=new Templates().Get(501)!;
        var compass=new LocalItemAsset(Guid.NewGuid(),compassTemplate,1,48,0,new(0,0){WeiyangCompass=new(NormalMonsterCount:21)},ImmutableArray.Create(new byte[119]),[]);
        var plan=LocalWeiyangRunPlanner.Production(resources,501,Domain.RunId,7,_=>0,runtime.GetStaticProjection,runtime.IsKnownMonster);
        var definition=plan.Definition;var room=definition.Rooms.Single(r=>r.X==1);var dynamic=room.Monsters[1];var boss=definition.Rooms.Single(r=>r.X==2);
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,246,[],definition,7)
        {RunId=Domain.RunId,Room=room,WeiyangEntry=new(plan,compass,0,DateTimeOffset.UnixEpoch,LocalWeiyangEntryRules.Key(Domain.RunId))};
        Check.Equal("common",LocalWeiyangGroundRewards.GetDomain(run,room,403,dynamic).Role);
        Check.Equal("static",LocalWeiyangGroundRewards.GetDomain(run,room,402,room.Monsters[0]).Role);
        Check.Equal("boss",LocalWeiyangGroundRewards.GetDomain(run,boss,LocalDungeonNavigation.ActorBase(run with {Room=boss}),boss.Monsters[0]).Role);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangGroundRewards.GetDomain(run,room,500,dynamic));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangGroundRewards.GetDomain(run,room with {MapId=999},403,dynamic));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangGroundRewards.GetDomain(run with {Seed=8},room,403,dynamic));
        var deferred=run with {WeiyangEntry=run.WeiyangEntry with {RunPlan=plan with {DynamicSpawns=[plan.DynamicSpawns[0] with {DeferredByAltar=true}]}}};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangGroundRewards.GetDomain(deferred,room,403,dynamic));
        var inner=new Inner();var sources=new Chests(runtime.GetStaticProjection(201,0).Definition with {UsesOrdinaryRewards=true,UsesOrdinaryMonsterDrops=true});
        var rules=new LocalWeiyangGroundRules(resources,runtime,new Odd(),new Templates());
        rules.ValidateRun(run);
        int reads=runtime.ProjectionReads;
        rules.ValidateRun(run with {Room=boss});
        Check.Equal(reads,runtime.ProjectionReads);
        var alteredEntry=run.WeiyangEntry with {Compass=compass with {Attributes=compass.Attributes with
            {WeiyangCompass=new(NormalMonsterCount:21,Native10:1)}}};
        Check.Throws<InvalidDataException>(()=>rules.ValidateRun(run with {WeiyangEntry=alteredEntry}));
        Check.Throws<InvalidDataException>(()=>rules.ValidateRun(deferred));
        var catalog=new LocalWeiyangDropCatalog(inner,rules,_=>throw new InvalidOperationException("Static actors must not sample Weiyang drop tables"),sources);
        Check.Equal(123U,catalog.Roll(run,402,room.Monsters[0]).Single().Gold);Check.Equal(1,inner.Calls);
        Check.Equal(123U,catalog.Roll(run with {WeiyangEntry=null},402,room.Monsters[0]).Single().Gold);Check.Equal(2,inner.Calls);
        Check.True(!catalog.SupportsStaticChest(run,403,dynamic));
        var character=new LocalCharacter(1,0,"test",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),125,1,0,0,0,0,new('A',64));
        var selected=catalog.Plan(run,402,room.Monsters[0],character);Check.True(selected.WeiyangStaticChest is not null);
        var ground=LocalDungeonDropRules.Freeze(run,room,402,1,selected.Rewards);
        LocalWeiyangStaticChestRules.ValidateCommitted(run,room,402,room.Monsters[0],selected.WeiyangStaticChest,ground);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangStaticChestRules.ValidateCommitted(run,room,402,room.Monsters[0],selected.WeiyangStaticChest! with {ShadowActorFirst=403},ground));
        return Task.CompletedTask;
    }
    private sealed class Chests(LocalDungeonDefinition definition):ILocalWeiyangStaticChestCatalog
    {
        public ImmutableArray<LocalDungeonDefinition> PreparedStaticChestDefinitions=>[definition];
        public LocalDungeonDefinition? Get(uint dungeon,byte maze)=>dungeon==definition.Id&&maze==definition.MazeIndex?definition:null;
    }
    private static Task ReadbackRevision()
    {
        var qualify=typeof(LocalWeiyangGroundRewards).GetMethod("DeathReadbackAccount",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!
            .CreateDelegate<Func<LocalAccountSnapshot,LocalAssetsSnapshot,LocalAccountSnapshot>>();
        var owner=Guid.NewGuid();var character=new LocalCharacter(1,0,"test",0,100,1,7,new(ImmutableDictionary<string,long>.Empty),125,1,0,0,0,0,new('A',64));
        var account=new LocalAccountSnapshot("local",owner,2,LocalEntryPhase.TownReady,[character],character,AssetRevision:3);
        var current=new LocalAssetsSnapshot(owner,2,1,7,[]){AccountRevision=3};
        Check.True(ReferenceEquals(account,qualify(account,current)));
        var pending=current with {Revision=8,AccountRevision=4};var view=qualify(account,pending);
        Check.Equal(8L,view.Selected!.Revision);Check.Equal(4L,view.AssetRevision);
        Check.Equal(7L,account.Selected!.Revision);Check.Equal(3L,account.AssetRevision);
        foreach(var invalid in new[]{pending with {Owner=Guid.NewGuid()},pending with {Epoch=3},pending with {CharacterId=2},pending with {Revision=9},pending with {AccountRevision=5}})
            Check.Throws<InvalidDataException>(()=>qualify(account,invalid));
        return Task.CompletedTask;
    }
    private static async Task CheckDefeatedMember(LocalPartyDungeonCoordinatorTests.Player player,ILocalAssetsStore store,
        LocalDungeonState run,ushort boss,ushort killer,CancellationToken token)
    {
        var assets=await store.ReadAssetsAsync(player.Account,token);
        var character=player.Account.Selected!;
        var profile=character.Gameplay;
        character=character with {Gameplay=profile with {Progression=profile.Progression with {Hp=0}}};
        var account=player.Account with {Selected=character,Characters=player.Account.Characters
            .Select(c=>c.Id==character.Id?character:c).ToImmutableArray()};
        var defeated=run with {Death=new(0,0,character.Id,0,"defeated member"),DeathCycle=1};
        var confirmation=LocalDungeonSettlementTests.Confirmation(boss,killer);
        Check.Equal(boss,LocalWeiyangCompletion.RequireClear(account,assets,defeated));
        Check.Equal((byte)3,LocalDungeonSettlementRules.ConfirmationTarget(account,assets,defeated,confirmation).Type);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompletion.RequireClear(account,assets,defeated with {DungeonCleared=false}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompletion.RequireBacktrack(account,assets,defeated,run.Room!));
    }

    private static Task StableRandom()
    {
        var dungeons=new Dungeon();var runtime=new Runtime();var templates=new Templates();var rules=new LocalWeiyangGroundRules(dungeons,runtime,new Odd(),templates);
        var plan=LocalWeiyangRunPlanner.Production(dungeons,501,Domain.RunId,7,_=>0,runtime.GetStaticProjection,runtime.IsKnownMonster);
        var room=plan.Definition.Rooms.Single(r=>r.X==1);var template=templates.Get(501)!;
        var compass=new LocalItemAsset(Guid.NewGuid(),template,1,48,0,new(0,0){WeiyangCompass=new(NormalMonsterCount:21)},ImmutableArray.Create(new byte[119]),[]);
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,246,[],plan.Definition,7)
        {RunId=Domain.RunId,Room=room,WeiyangEntry=new(plan,compass,0,DateTimeOffset.UnixEpoch,LocalWeiyangEntryRules.Key(Domain.RunId))};
        var catalog=new LocalWeiyangDropCatalog(new Inner(),rules);ushort actor=LocalDungeonNavigation.ActorBase(run);
        var first=catalog.Roll(run,actor,room.Monsters[0]);string original=JsonSerializer.Serialize(first);
        var party=new LocalWeiyangPartyProof(Guid.NewGuid(),1,[1,2],[0,2]);
        var leader=run with {SharedPartyGeneration=party.Generation,PartyMemberCount=2,PartyCombatMembers=party.Characters,
            PartyCombatSlots=party.Slots,WeiyangEntry=run.WeiyangEntry with {Party=party}};
        var follower=leader with {Owner=Guid.NewGuid(),CharacterId=2};
        var own=catalog.Roll(leader,actor,room.Monsters[0]);
        var other=catalog.Roll(follower,actor,room.Monsters[0]);
        Check.Equal(1,own.Length);
        Check.Equal(1,other.Length);
        Check.Equal(leader.CharacterId,own[0].Weiyang!.Domain.Recipient);
        Check.Equal(follower.CharacterId,other[0].Weiyang!.Domain.Recipient);
        Check.True(own[0].Weiyang!.Selection!=other[0].Weiyang!.Selection,"Party members reused the same Weiyang drop stream");
        Check.Equal(JsonSerializer.Serialize(other),JsonSerializer.Serialize(catalog.Roll(follower,actor,room.Monsters[0])));
        var ground=LocalDungeonDropRules.Freeze(leader,room,actor,leader.CharacterId,own);
        var peerGround=LocalDungeonDropRules.Freeze(follower,room,actor,follower.CharacterId,other);
        Check.True(ground[0].ObjectKey!=peerGround[0].ObjectKey,"A follower could address the leader's ground object");
        LocalDungeonDropRules.ValidateDrops(follower,room,actor,follower.CharacterId,peerGround);
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateDrops(follower,room,actor,follower.CharacterId,
            [peerGround[0] with {ObjectKey=ground[0].ObjectKey}]));
        Check.Equal(original,JsonSerializer.Serialize(catalog.Roll(run,actor,room.Monsters[0])));
        var oldCulture=System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture=new("ar-SA");
            Check.Equal(original,JsonSerializer.Serialize(catalog.Roll(run,actor,room.Monsters[0])));
        }
        finally{System.Globalization.CultureInfo.CurrentCulture=oldCulture;}
        var second=catalog.Roll(run,checked((ushort)(actor+1)),room.Monsters[1]);
        var a=JsonSerializer.Deserialize<LocalWeiyangDropPlan>(first[0].Weiyang!.Selection)!;
        var b=JsonSerializer.Deserialize<LocalWeiyangDropPlan>(second[0].Weiyang!.Selection)!;
        Check.True(JsonSerializer.Serialize(a.Samples)!=JsonSerializer.Serialize(b.Samples),"Different actor identities reused the same production stream");
        foreach(var reward in first.Concat(second))
        {
            rules.ValidateRecipe(reward);
            var selection=JsonSerializer.Deserialize<LocalWeiyangDropPlan>(reward.Weiyang!.Selection)!;
            Check.True(selection.Samples.All(s=>s.Bound>0&&s.Value>=0&&s.Value<s.Bound));
        }
        return Task.CompletedTask;
    }
    private static Task SoloCompassDrops()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("PRIVATE110_PVF")!,
            Path.GetFullPath("Server/Data/Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
        var dungeons=new LocalWeiyangDungeonCatalog(provider);var odd=new LocalWeiyangOddCatalog(provider);
        var templates=new LocalWeiyangAssetCatalog(provider,odd,dungeons);templates.Prepare();
        var rules=new LocalWeiyangGroundRules(dungeons,new LocalWeiyangRuntimeCatalog(provider,dungeons),odd,templates);
        var tickets=dungeons.Compasses.Select(c=>c.ItemId).ToHashSet();
        for(byte floor=1;floor<=18;floor++)
        {
            var boss=dungeons.GetDropResources(floor)!.Roles.Single(r=>r.Tag=="boss");
            bool climb=floor is >=12 and <=16;
            bool NextSolo(uint id)=>dungeons.GetCompassTemplate(id) is {} ticket && ticket.Floor==floor+1
                &&dungeons.GetDungeonResource(ticket.DungeonId) is {PartyLimit:1,Type:"miang devil palace"};
            var solo=boss.Groups.Single(g=>g.Tag=="group single play");
            if(Environment.GetEnvironmentVariable("WEIYANG_NO_GATE")=="1")
            {
                var row=dungeons.GetFloor(floor)!;
                Check.Equal(0,row.OddPowerRequired);
                Check.True(!row.CompassOptions.Where(g=>g.Weight>0).SelectMany(g=>g.Entries)
                    .Any(e=>e.Weight>0 && e.BuffId is 9 or 10 or 11 or 12 or 129));
            }
            if(climb)
            {
                // 每个阶级覆盖无普通票、已掉下一阶、只掉组队票和已掉更高阶的情况。
                var kinds=new HashSet<bool>();
                int offset=0;
                foreach(var entry in solo.Entries.Where(e=>e.Weight>0))
                {
                    var plan=LocalWeiyangDropPlanner.Plan(dungeons,floor,"boss",1,
                        n=>n==solo.Entries.Sum(e=>(int)e.Weight)*12?offset:0);
                    var direct=plan.Rolls.Single(r=>r.GroupTag=="group single play");
                    Check.Equal(entry.ItemId,direct.TemplateId);
                    bool hit=NextSolo(entry.ItemId);kinds.Add(hit);
                    Check.Equal(hit?0:1,plan.Rolls.Count(r=>r.GroupTag=="solo next floor"));
                    Check.Equal(1,plan.TemplateIds.Count(NextSolo));
                    LocalWeiyangDropPlanner.Validate(plan,dungeons);
                    offset+=checked((int)entry.Weight*12);
                }
                Check.Equal(2,kinds.Count);
                var missed=LocalWeiyangDropPlanner.Plan(dungeons,floor,"boss",1,n=>n-1);
                Check.True(NextSolo(missed.TemplateIds.Single(tickets.Contains)));
                Check.True(dungeons.GetCompassTemplate(missed.TemplateIds.Single(tickets.Contains))!.UpgradeValues[^1]==0);
                LocalWeiyangDropPlanner.Validate(missed,dungeons);
            }
            Check.True(solo.Entries.Where(e=>e.Weight>0).All(e=>tickets.Contains(e.ItemId)));
            int weight=solo.Entries.Sum(e=>checked((int)e.Weight));
            Check.True(weight>0);
            foreach(int percent in new[]{0,25,50,400})
            {
                LocalWeiyangDropBonus? bonus=percent==0?null:new(0,percent,0);
                int scaled=weight*12*(100+percent)/100;
                int Count(int threshold)
                {
                    var selection=LocalWeiyangDropPlanner.Plan(dungeons,floor,"boss",1,n=>n==800000?threshold:0,bonus);
                    Check.Equal(climb&&!selection.Rolls.Any(r=>r.GroupTag!="solo next floor"&&NextSolo(r.TemplateId))?1:0,
                        selection.Rolls.Count(r=>r.GroupTag=="solo next floor"));
                    return selection.Rolls.Count(r=>r.GroupTag=="group single play");
                }
                Check.Equal(scaled/800000,Count(scaled%800000));
                if(scaled%800000!=0)Check.Equal(scaled/800000+1,Count(scaled%800000-1));
                var rewards=rules.Generate(Domain with {Floor=floor,DropBonus=bonus},1,_=>0);
                Check.Equal((scaled+799999)/800000+(climb?1:0),rewards.Count(r=>r.Template?.Kind==LocalItemKind.WeiyangCompass));
                if(climb)Check.True(rewards.Any(r=>r.Template is {} item && NextSolo(item.TemplateId)));
                CheckReceiptCapacity(rewards);
                foreach(var reward in rewards)rules.ValidateRecipe(reward);
            }
            var party=LocalWeiyangDropPlanner.Plan(dungeons,floor,"boss",2,_=>0,new(0,50,50));
            Check.True(!party.TemplateIds.Any(tickets.Contains));
            Check.Equal(LocalWeiyangDropBonus.FragmentForFloor(floor),party.TemplateIds.Single(LocalWeiyangGroundRewards.IsFragmentId));
        }
        return Task.CompletedTask;
    }
    private static void CheckReceiptCapacity(ImmutableArray<LocalDungeonDropReward> rewards)
    {
        var ground=rewards.Select((r,i)=>new LocalDungeonGroundDrop((uint)(26476544+i),2,0,404,12,"dungeon-death:"+Domain.RunId,r)).ToImmutableArray();
        var result=new LocalDungeonDeathReceiptResult(404,100,true,true,[13],1000,[100]){Drops=ground,DropRuleHash=new('F',64)};
        string receipt=JsonSerializer.Serialize(result);
        Check.True(receipt.Length<=65536,"Full bonus death exceeds receipt capacity");
        var pickup=new LocalDungeonPickupReceiptInput("v1","owner",Guid.Empty,1,12,Domain.RunId,201,0,13,ground[0],
            result.DropRuleHash,new string('1',1024),receipt,Convert.ToBase64String(new byte[20]));
        Check.True(JsonSerializer.Serialize(pickup).Length<=65536,"Full bonus pickup exceeds receipt capacity");
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var dungeons=new LocalWeiyangDungeonCatalog(provider);var odd=new LocalWeiyangOddCatalog(provider);
        var templates=new LocalWeiyangAssetCatalog(provider,odd,dungeons);templates.Prepare();var runtime=new LocalWeiyangRuntimeCatalog(provider,dungeons);runtime.Prepare();
        var rules=new LocalWeiyangGroundRules(dungeons,runtime,odd,templates);
        // Eight 50% slots on an eighteenth-floor ticket can award thirteen objects in one death.
        // The pickup receipt embeds the permanent death result, including every object's full recipe.
        foreach(byte players in new byte[]{1,2})foreach(int oddPercent in new[]{0,100,200,300,400})
        {
            var bonus=new LocalWeiyangDropBonus(oddPercent,players==1?400-oddPercent:0,players>1?400-oddPercent:0);
            var rewards=rules.Generate(Domain with {Floor=18,DropBonus=bonus},players,_=>0);
            CheckReceiptCapacity(rewards);
            foreach(var reward in rewards)rules.ValidateRecipe(reward);
        }
        foreach(var (floor,fragment) in new (byte,uint)[]{(1,490017334),(5,490017334),(6,490017335),(8,490017335),
            (9,490017336),(13,490017336),(14,490017337),(18,490017337)})
        {
            var domain=Domain with {Floor=floor,DropBonus=new(0,0,50)};
            var reward=rules.Generate(domain,2,_=>0).Single(row=>row.Template!.TemplateId==fragment);
            var grant=LocalWeiyangGroundRewards.ToGrant(reward);
            Check.True(templates.RequiredOrdinaryTemplates.Contains(grant.Template));
            Check.True(LocalWeiyangGroundRewards.GrantDestination(grant.Template,LocalItemRules.CommonInventoryLocation,0));
            Check.True(!LocalWeiyangGroundRewards.GrantDestination(grant.Template,48,0));
            Check.Equal(1U,grant.Count);
            Check.Throws<InvalidDataException>(()=>rules.ValidateRecipe(reward with {Weiyang=reward.Weiyang! with {Domain=domain with {DropBonus=null}}}));
        }
        foreach(byte floor in Enumerable.Range(1,18).Select(i=>(byte)i))foreach(string role in new[]{"common","follower","villain","boss"})
        {
            var rewards=rules.Generate(Domain with {Floor=floor,Role=role},1,_=>0);
            foreach(var reward in rewards)
            {
                rules.ValidateRecipe(reward);LocalDungeonDropRules.ValidateReward(reward);
                var grant=LocalWeiyangGroundRewards.ToGrant(reward);Check.True(grant.Attributes.WeiyangOdd is not null||grant.Attributes.WeiyangCompass is not null);
                Check.Equal(reward,JsonSerializer.Deserialize<LocalDungeonDropReward>(JsonSerializer.Serialize(reward))!);
            }
        }
        var candidates=dungeons.Floors.SelectMany(floor=>dungeons.GetDropResources(floor.Number)!.Roles.SelectMany(role=>role.Groups.SelectMany((group,groupIndex)=>
            group.Entries.Select((entry,entryIndex)=>new{Floor=floor.Number,Role=role.Tag,Group=groupIndex,Entry=entryIndex,Item=entry.ItemId,entry.Weight}))))
            .Where(row=>row.Weight>0).ToArray();
        foreach(var candidate in candidates)
        {
            var template=templates.Get(candidate.Item);
            Check.True(template is {Kind:LocalItemKind.WeiyangOdd or LocalItemKind.WeiyangCompass},$"Positive Weiyang drop {candidate.Item} lacks a complete typed creation owner");
        }
        var covered=new HashSet<uint>();
        foreach(var target in candidates.DistinctBy(row=>row.Item))
        {
            var groups=dungeons.GetDropResources(target.Floor)!.Roles.Single(role=>role.Tag==target.Role).Groups;
            var vector=new Queue<int>();
            for(int index=0;index<groups.Length;index++)
            {
                var group=groups[index];ulong total=group.Entries.Aggregate(0UL,(sum,e)=>sum+e.Weight);
                int count=(int)(total/LocalWeiyangDropPlanner.WeightUnit);
                if(total%LocalWeiyangDropPlanner.WeightUnit!=0){vector.Enqueue(0);count++;}
                int pick=index==target.Group?checked((int)group.Entries.Take(target.Entry).Aggregate(0UL,(sum,e)=>sum+e.Weight)):0;
                for(int i=0;i<count;i++)vector.Enqueue(pick);
            }
            var rewards=rules.Generate(Domain with {Floor=target.Floor,Role=target.Role},1,_=>vector.Count>0?vector.Dequeue():0);
            Check.True(rewards.Any(reward=>reward.Template!.TemplateId==target.Item
                &&JsonSerializer.Deserialize<LocalWeiyangDropPlan>(reward.Weiyang!.Selection)!.Rolls[reward.Weiyang.RollIndex].GroupIndex==target.Group),$"Deterministic vector did not reach positive candidate {target.Item}");
            foreach(var reward in rewards)rules.ValidateRecipe(reward);
            Check.Equal(0,vector.Count);covered.Add(target.Item);
        }
        Check.Equal(candidates.Select(c=>c.Item).Distinct().Count(),covered.Count);
        Console.WriteLine($"AllCandidate positiveRows={candidates.Length} distinct={covered.Count} odd={covered.Count(id=>templates.Get(id)!.Kind==LocalItemKind.WeiyangOdd)} compass={covered.Count(id=>templates.Get(id)!.Kind==LocalItemKind.WeiyangCompass)}");
        return Task.CompletedTask;
    }
}
