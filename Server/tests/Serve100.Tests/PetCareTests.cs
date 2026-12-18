using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetCareTests
{
    private static readonly string Hash=new('A',64);
    private const string Source="[name]\n`Feed`\n[grade]\n5\n[attach type]\n`[trade]`\n[rarity]\n1\n[weight]\n0\n[usable job]\n`[all]`\n[/usable job]\n[creature minimum level]\n1\n[stackable type]\n`[feed]` 1\n[cool time]\n10000\n[int data]\n300 -20 30\n[/int data]\n";
    private sealed class Catalog:ILocalPetCareCatalog
    {
        public LocalPetCareDefinition Pet=new(100330838,Hash,258,Hash,1,20,1,20,60,360,100,10,Hash);
        public LocalPetFeedDefinition Feed=LocalPetCareCatalog.ParseFeed(24,Source,Hash);
        public LocalPetCareDefinition? GetPet(uint id)=>id==Pet.TemplateId?Pet:null;
        public LocalPetFeedDefinition? GetFeed(uint id)=>id==24?Feed:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet feed rejects full absent expired locked unknown and mismatched resources without debit",Rejects);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Pet care native half-point clock boundary checkpoint fractions and offline freeze",Clock);
        yield return("Pet feed MySQL quantity satiety cooldown atomic rollback forged plan and reconnect",Storage);
        yield return("Pet feed TCP native list7 C44 ACK before N103 and inventory repeat without native buff replay",Tcp);
        yield return("Pet feed uncertain commit retires owner and recovers actual durable facts",UnknownCommit);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF golden Bobi species258 common hunger and template24 feed configuration",Actual);}
    private static LocalSpecialAsset Pet(LocalAccountSnapshot a)=>a.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static LocalPotionUseCommand Request(ushort sequence=17)=>new(sequence,216,7,0x3b72,24);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var c=new Catalog();var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var character=f.Account.Selected!;
            var grant=LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:100330838),DateTimeOffset.UtcNow,"Bobi");
            var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant]);
            var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(c.Feed.Source,3,DateTimeOffset.UtcNow)]);
            using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},assets,default))Save(f,w);
            character=f.Account.Selected!;await f.Save(character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
                {Items=[Pet(f.Account) with {Location=3,Slot=26}]}}});return(f,c);
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static void Save(QuestCinematicTests.Fixture f,IPreparedLocalAssetsWrite w)
    {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
    private static async Task StartClock(QuestCinematicTests.Fixture f,Catalog c,long now)
    {
        var p=LocalPetCareRules.Plan(f.Account,f.Assets,c,now,LocalPetClockMode.Spending,false);
        using var w=await f.AssetsStore.PreparePetCareAsync(f.Account,f.Assets,p,default);Save(f,w);
    }
    private static async Task Clock()
    {
        var(f,c)=await Create();await using var cleanup=f;
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();await StartClock(f,c,now);
        var clock=Pet(f.Account).Pet!.SatietyClock!;
        Check.Equal(100d,LocalPetCareRules.Value(clock,now+29999));Check.Equal(99.5d,LocalPetCareRules.Value(clock,now+30000));
        Check.Equal(99d,LocalPetCareRules.Value(clock,now+60000));Check.Equal(98.5d,LocalPetCareRules.Value(clock,now+90000));
        var checkpoint=LocalPetCareRules.Plan(f.Account,f.Assets,c,now+90000,LocalPetClockMode.Spending,false);
        using(var w=await f.AssetsStore.PreparePetCareAsync(f.Account,f.Assets,checkpoint,default))Save(f,w);
        Check.Equal(clock,Pet(f.Account).Pet!.SatietyClock);Check.Equal((byte)98,Pet(f.Account).Pet!.Satiety);
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalSpecialAssetsRules.Same(Pet(f.Account),Pet(await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default))));
        var town=LocalPetCareRules.Plan(f.Account,f.Assets,c,now+90000,LocalPetClockMode.Recovering,false);
        Check.Equal(98.5d,town.Character.Gameplay.SpecialAssets.Items.Single().Pet!.SatietyClock!.Baseline);
        Check.Equal(99.5d,LocalPetCareRules.Value(town.Character.Gameplay.SpecialAssets.Items.Single().Pet!.SatietyClock!,now+450000));
        var frozen=LocalPetCareRules.Freeze(f.Account.Selected!.Gameplay,f.Account.OwnerGuid,f.Account.Epoch,now+120000);
        var stopped=frozen.SpecialAssets.Items.Single().Pet!;Check.Equal((byte)98,stopped.Satiety);
        Check.Equal(98d,LocalPetCareRules.Value(stopped.SatietyClock!,now+86400000));
        var other=f.Account with {OwnerGuid=Guid.NewGuid(),Epoch=f.Account.Epoch+1};
        var renewed=LocalPetCareRules.Advance(other,c,now+86400000,LocalPetClockMode.Recovering,false).Gameplay.SpecialAssets.Items.Single().Pet!;
        Check.Equal((byte)98,renewed.Satiety);Check.Equal(98d,renewed.SatietyClock!.Baseline);
        var bag=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with
            {SpecialAssets=new([Pet(f.Account) with {Location=7,Slot=0}])}}};
        Check.Equal(LocalPetClockMode.Paused,LocalPetCareRules.Advance(bag,c,now+120000,LocalPetClockMode.Recovering,false)
            .Gameplay.SpecialAssets.Items.Single().Pet!.SatietyClock!.Mode);
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var cleanup=f;var store=f.AssetsStore;
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();await StartClock(f,c,now);
        var original=Pet(f.Account);var p=LocalPetCareRules.Plan(f.Account,f.Assets,c,now+120000,LocalPetClockMode.Spending,false,Request());
        Check.Equal(2u,p.Assets.Items.Single().Count);Check.Equal((byte)100,p.Character.Gameplay.SpecialAssets.Items.Single().Pet!.Satiety);
        string before=await f.ReadFactsAsync();using(var abandoned=await store.PreparePetCareAsync(f.Account,f.Assets,p,default)){}
        Check.Equal(before,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_feed BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='feed rollback'; END IF;
            END
            """);
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try { using var w=await store.PreparePetCareAsync(f.Account,f.Assets,p,default);w.Commit(); }
                catch(LocalEntryPersistenceException error)
                {
                    Check.True(error.InnerException is MySqlException {Number:1644} fault&&fault.Message=="feed rollback");
                    throw;
                }
            });
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_feed");}
        Check.Equal(before,await f.ReadFactsAsync());
        var unchanged=await store.ReadAssetsAsync(f.Account,default);
        Check.Equal(3u,unchanged.Items.Single().Count);Check.True(LocalItemRules.SameAssets(f.Assets,unchanged));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await store.PreparePetCareAsync(f.Account,f.Assets,p with {Character=p.Character with {Level=99}},default);});
        var old=f.Account;var oldAssets=f.Assets;
        using(var w=await store.PreparePetCareAsync(f.Account,f.Assets,p,default))Save(f,w);
        Check.Equal(original.InstanceId,Pet(f.Account).InstanceId);Check.Equal(original.Pet!.NativeSerial,Pet(f.Account).Pet!.NativeSerial);
        Check.Equal(original.Pet.Name,Pet(f.Account).Pet!.Name);Check.Equal(original.Pet.Level,Pet(f.Account).Pet!.Level);
        Check.Equal(original.Pet.Exp,Pet(f.Account).Pet!.Exp);Check.Equal(now+130000,f.Account.Selected!.Gameplay.PotionCooldowns["item:24"]);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PreparePetCareAsync(old,oldAssets,p,default);});
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var feed=(await cold.ReadAssetsAsync(saved,default)).Items.Single();
        Check.True(LocalItemRules.Same(oldAssets.Items.Single() with {Count=2},feed));
        var pet=Pet(saved);Check.Equal((byte)100,pet.Pet!.Satiety);
        Check.Equal(LocalPetClockMode.Paused,pet.Pet.SatietyClock!.Mode);
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet with {Satiety=pet.Pet.Satiety,SatietyClock=pet.Pet.SatietyClock}},pet));
    }
    private static Task Rejects()
    {
        var c=new Catalog();var time=DateTimeOffset.UtcNow;long now=time.ToUnixTimeMilliseconds();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true);
        var grant=LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:100330838),time,"Bobi");
        profile=LocalSpecialAssetsRules.PlanGrant(profile,[grant]).MaterializeSpecialAssets(Guid.NewGuid,()=>1);
        profile=profile with {SpecialAssets=profile.SpecialAssets with {Items=[profile.SpecialAssets.Items.Single() with {Location=3,Slot=26}]}};
        var selected=new LocalCharacter(1,0,"Cinema",0,22,1,4,template.Stats,39,0,2000,240,5,0,template.SourceHash){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[selected],selected);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,[]){Coin=LocalEntryRules.InitialRevivalCoins};
        var planned=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(c.Feed.Source,3,time));
        var assets=LocalItemRules.WithItems(planned,planned.Items.Select(item=>item with {InstanceId=Guid.NewGuid()}));
        Check.Throws<InvalidDataException>(()=>LocalPetCareRules.Plan(account,assets,c,now,LocalPetClockMode.Recovering,false,Request()));
        var clock=LocalPetCareRules.Plan(account,assets,c,now,LocalPetClockMode.Spending,false);
        selected=clock.Character with {Revision=assets.Revision+1};assets=clock.Assets with {Revision=selected.Revision};
        account=account with {Selected=selected,Characters=[selected]};
        foreach(var request in new[]{Request() with {List=0},Request() with {Slot=217},Request() with {NativeReference=0},Request() with {Reserved=1}})
            Check.Throws<InvalidDataException>(()=>LocalPetCareRules.Plan(account,assets,c,now+120000,LocalPetClockMode.Spending,false,request));
        var row=Pet(account);
        foreach(var bad in new[]{row with {Location=7,Slot=0},row with {Attributes=row.Attributes with {Locked=true}},
            row with {Attributes=row.Attributes with {ExpiresAt=1}},row with {Template=row.Template with {ResourceHash=new string('B',64)}}})
        {
            var a=account with {Selected=selected with {Gameplay=selected.Gameplay with {SpecialAssets=new([bad])}}};
            Check.Throws<InvalidDataException>(()=>LocalPetCareRules.Plan(a,assets,c,now+120000,LocalPetClockMode.Spending,false,Request()));
        }
        Check.Throws<InvalidDataException>(()=>LocalPetCareCatalog.ParseFeed(24,Source+"[unknown effect]\n1\n",Hash));
        var full=account with {Selected=selected with {Gameplay=selected.Gameplay with
            {PotionCooldowns=Enumerable.Range(1000,4096).ToImmutableDictionary(x=>$"item:{x}",_=>now+200000)}}};
        Check.Throws<InvalidDataException>(()=>LocalPetCareRules.Plan(full,assets,c,now+120000,LocalPetClockMode.Spending,false,Request()));
        Check.Throws<InvalidDataException>(()=>LocalPetCareCatalog.ParseFeed(99,Source,Hash));Check.Equal(3u,assets.Items.Single().Count);
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"PetCareBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PetCareBoot"}?ValueTask.FromResult(new CommandEffect("PetCareBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task Tcp()
    {
        var(f,c)=await Create();await using var cleanup=f;long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetCareExecutor(f.AssetsStore,c,new FoundationExecutor(),()=>now)));
        await f.Reconnect(owner.Id);await StartClock(f,c,now-120000);await owner.SubmitAsync(new ObserveFrameCommand("PetCareBoot"));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalPetCareModule.Routes(LocalPotionModule.Routes(),c)),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] nativeRequest=Convert.FromHexString("D80007723B00001800000000000000");
        var dto=LocalPotionPackets.Read(nativeRequest);await LocalEntryTests.Send(socket,44,nativeRequest,17);
        Check.Bytes(LocalPotionPackets.Accepted(dto),(await LocalEntryTests.ReadExpected(socket,1,44,17)).Body);
        Check.Bytes(new PacketWriter().U32(Pet(f.Account).Pet!.NativeSerial).U32(100).Bytes(),(await LocalEntryTests.ReadExpected(socket,0,103,17)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,17);Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        await LocalEntryTests.Send(socket,44,nativeRequest,17);
        Check.Bytes(LocalPotionPackets.Rejected(dto),(await LocalEntryTests.ReadExpected(socket,1,44,17)).Body);
        await LocalEntryTests.ReadExpected(socket,0,103,17);await LocalEntryTests.ReadExpected(socket,0,13,17);
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();await using var cleanup=f;
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetCareExecutor(store,c,new FoundationExecutor(),()=>now)));
            await f.Reconnect(owner.Id);await StartClock(f,c,now-120000);await owner.SubmitAsync(new ObserveFrameCommand("PetCareBoot"));
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            Check.True(LocalItemRules.SameAssets(f.Assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            var original=f.Assets.Items.Single();
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var saved=await cold.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.Same(original with {Count=fault==PotionTests.Fault.After?2u:3u},saved.Items.Single()));
        }
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPetCareCatalog(provider);catalog.Prepare();var p=catalog.GetPet(100330838)!;var feed=catalog.GetFeed(24)!;
        Check.Equal(258u,p.SpeciesId);Check.Equal((byte)20,p.MaximumLevel);Check.Equal(60u,p.SpendSeconds);Check.Equal(360u,p.RecoverSeconds);
        Check.Equal((byte)100,p.MaximumSatiety);Check.Equal((byte)10,p.AutomaticFeedThreshold);Check.Equal((byte)30,feed.SatietyRecovery);
        Check.Equal(300u,feed.NativeBuffSeconds);Check.Equal(-20,feed.NativeChargePercent);Check.True(catalog.GetPet(63023) is null);
        return Task.CompletedTask;
    }
}
