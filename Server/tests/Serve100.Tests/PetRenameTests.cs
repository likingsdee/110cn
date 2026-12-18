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

internal static class PetRenameTests
{
    private static readonly string Hash=new('A',64);
    private const string Source="[name]\n`Rename`\n[grade]\n1\n[attach type]\n`[trade]`\n[rarity]\n1\n[weight]\n0\n[usable job]\n`[all]`\n[/usable job]\n[creature minimum level]\n1\n[stackable type]\n`[creature]` 1\n[cool time]\n10000\n";
    private sealed class Catalog:ILocalPetRenameCatalog
    {
        public LocalPetRenameDefinition Card=LocalPetRenameCatalog.ParseCard(25,Source,Hash);
        public LocalPetRenameDefinition? GetCard(uint id)=>id==25?Card:null;
        public LocalPetRenameTarget? GetPet(uint id)=>id==200?new(200,Hash,"PET"):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet rename native captured request ACK source and N101 encoded boundaries",Wire);
        yield return("Pet rename qualification exact card slot equipped target full identities and unknown resource rejection",Rules);
        yield return("Pet bead enchant consumes one bead and changes only the pet card core",PetEnchant);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Pet bead enchant MySQL debit core rollback forged plan and reconnect",PetEnchantStorage);
        yield return("Pet rename MySQL debit name cooldown atomic rollback forged plan stale owner and reconnect",Storage);
        yield return("Pet rename uncertain commit retires owner and preserves durable facts",UnknownCommit);
        yield return("Pet rename TCP ACK N101 N105 inventory replay and same-name debit protection",Tcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF rename card and both purchased egg outputs prepare with intact acquisition metadata",Actual);}
    private static LocalPetRenameCommand Request(ushort sequence=100,string name="NewPet")=>new(sequence,216,7,name);
    private static LocalSpecialAsset Pet(LocalAccountSnapshot account)=>account.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var c=new Catalog();var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var grant=LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),DateTimeOffset.UtcNow,"PET");
            var character=f.Account.Selected!;
            var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant]);
            var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(c.Card.Source,3,DateTimeOffset.UtcNow)]);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            character=f.Account.Selected!;
            await f.Save(character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
                {Items=[Pet(f.Account) with {Location=3,Slot=26}]}}});
            return(f,c);
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static Task Wire()
    {
        Check.Equal(((ushort)70,(byte)7,"23123"),LocalPetRenamePackets.Read(Convert.FromHexString("460007050000003233313233")));
        Check.Bytes([1,70,0,7],LocalPetRenamePackets.Accepted(70));Check.Bytes([0,0,0],LocalPetRenamePackets.Rejected());
        Check.Bytes(Convert.FromHexString("0300050000003233313233"),LocalPetRenamePackets.Renamed(3,"23123"));
        foreach(byte[] invalid in new byte[][]{[70,0,7],[70,0,7,1,0,0,0],[70,0,7,0,0,0,0,0],new PacketWriter().U16(70).U8(7).Block(new byte[20]).Bytes()})
            Check.Throws<ProtocolException>(()=>LocalPetRenamePackets.Read(invalid));
        LocalPetRenameRules.RequireName(new string('a',19));LocalPetRenameRules.RequireName(new string('宠',9));
        foreach(string bad in new[]{""," ","a\0b",new string('a',20),new string('宠',10)})Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.RequireName(bad));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var c=new Catalog();var time=DateTimeOffset.UtcNow;long now=time.ToUnixTimeMilliseconds();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true);
        var grant=LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),time,"PET");
        profile=LocalSpecialAssetsRules.PlanGrant(profile,[grant]).MaterializeSpecialAssets(Guid.NewGuid,()=>1);
        profile=profile with {SpecialAssets=profile.SpecialAssets with {Items=[profile.SpecialAssets.Items.Single() with {Location=3,Slot=26}]}};
        var selected=new LocalCharacter(1,0,"Cinema",0,22,1,4,template.Stats,39,0,2000,240,5,0,template.SourceHash){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[selected],selected);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,[]){Coin=LocalEntryRules.InitialRevivalCoins};
        var planned=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(c.Card.Source,3,time));
        var assets=LocalItemRules.WithItems(planned,planned.Items.Select(item=>item with {InstanceId=Guid.NewGuid()}));
        var original=Pet(account);
        var plan=LocalPetRenameRules.Plan(account,assets,Request(),c,now);
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Name="NewPet"}},Pet(account with {Selected=plan.Character})));
        Check.Equal(2u,plan.Assets.Items.Single().Count);Check.Equal(assets.Items.Single().InstanceId,plan.Assets.Items.Single().InstanceId);
        foreach(var bad in new[]{Request() with {Kind=0},Request() with {SourceSlot=217},Request(name:"PET"),Request(name:"")})
            Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(account,assets,bad,c,now));
        foreach(var bad in new[]{original with {Location=7,Slot=0},original with {Attributes=original.Attributes with {Locked=true}},
            original with {Attributes=original.Attributes with {ExpiresAt=1}},original with {Template=original.Template with {ResourceHash=new string('B',64)}}})
        {
            var changed=account with {Selected=selected with {Gameplay=profile with {SpecialAssets=new([bad])}}};
            Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(changed,assets,Request(),c,now));
        }
        var card=assets.Items.Single();
        foreach(var bad in new[]{card with {Attributes=card.Attributes with {Locked=true}},card with {Attributes=card.Attributes with {ExpiresAt=1}},
            card with {Template=card.Template with {ResourceHash=new string('B',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(account,assets with {Items=[bad]},Request(),c,now));
        foreach(string text in new[]{Source+"[hp recovery]\n100\n",Source.Replace("10000","5000"),Source.Replace("`[creature]` 1","`[feed]` 1")})
            Check.Throws<InvalidDataException>(()=>LocalPetRenameCatalog.ParseCard(25,text,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetRenameCatalog.ParseCard(26,Source,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.ValidatePlan(account,assets,plan with {Assets=plan.Assets with {Gold=1}}));
        return Task.CompletedTask;
    }
    private static Task PetEnchant()
    {
        var time=DateTimeOffset.UtcNow;long now=time.ToUnixTimeMilliseconds();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true);
        profile=LocalSpecialAssetsRules.PlanGrant(profile,[LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),time,"PET")])
            .MaterializeSpecialAssets(Guid.NewGuid,()=>1);
        var selected=new LocalCharacter(1,0,"Cinema",0,22,1,4,template.Stats,39,0,2000,240,5,0,template.SourceHash){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[selected],selected);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,[]){Coin=LocalEntryRules.InitialRevivalCoins};
        var beadTemplate=new EquipmentCraftTests.Templates().Get(EquipmentCraftTests.Bead)!;
        var granted=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(beadTemplate,2,time));
        var assets=LocalItemRules.WithItems(granted,granted.Items.Select(item=>item with {InstanceId=Guid.NewGuid()}));
        var bead=assets.Items.Single();var pet=profile.SpecialAssets.Items.Single();
        var catalog=new EquipmentCraftTests.Catalog {Enchant=new(EquipmentCraftTests.Bead,EquipmentCraftTests.Card,[0],["[creature]"],[],[200],new('A',64),new('B',64))};
        var request=new LocalPetEnchantCommand(3,7,pet.Slot,0,bead.Slot);
        var plan=LocalPetEnchantRules.Plan(account,assets,request,catalog,now);
        var changed=plan.Character.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(1u,plan.Assets.Items.Single().Count);
        Check.Equal(EquipmentCraftTests.Card,changed.Attributes.Enchantment);
        Check.Equal(EquipmentCraftTests.Card,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(changed.Core153.AsSpan(14,4)));
        Check.True(LocalSpecialAssetsRules.Same(pet with {Attributes=changed.Attributes,Core153=changed.Core153},changed));
        LocalPetEnchantRules.ValidatePlan(account,assets,plan);
        foreach(var bad in new[]{request with {SourceList=7},request with {SourceSlot=65535},request with {Slot=160},request with {Selection=1}})
            Check.Throws<InvalidDataException>(()=>LocalPetEnchantRules.Plan(account,assets,bad,catalog,now));
        var restricted=new EquipmentCraftTests.Catalog {Enchant=catalog.Enchant with {LimitedTemplateIds=[201]}};
        Check.Throws<InvalidDataException>(()=>LocalPetEnchantRules.Plan(account,assets,request,restricted,now));
        var worn=pet with {Location=3,Slot=26};
        var wornAccount=account with {Selected=selected with {Gameplay=profile with {SpecialAssets=new([worn])}}};
        var wornPlan=LocalPetEnchantRules.Plan(wornAccount,assets,request with {List=3,Slot=26},catalog,now);
        Check.Equal(EquipmentCraftTests.Card,wornPlan.Character.Gameplay.SpecialAssets.Items.Single().Attributes.Enchantment);
        LocalPetEnchantRules.ValidatePlan(wornAccount,assets,wornPlan);
        foreach(var bad in new[]{pet with {Attributes=pet.Attributes with {Locked=true}},
            pet with {Attributes=pet.Attributes with {ExpiresAt=1}},pet with {Core153=pet.Core153.SetItem(14,1)}})
        {
            var badAccount=account with {Selected=selected with {Gameplay=profile with {SpecialAssets=new([bad])}}};
            Check.Throws<InvalidDataException>(()=>LocalPetEnchantRules.Plan(badAccount,assets,request,catalog,now));
        }
        foreach(var bad in new[]{bead with {Attributes=bead.Attributes with {Locked=true}},
            bead with {Attributes=bead.Attributes with {ExpiresAt=1}},bead with {Template=bead.Template with {ResourceHash=new string('B',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalPetEnchantRules.Plan(account,assets with {Items=[bad]},request,catalog,now));
        Check.Throws<InvalidDataException>(()=>LocalPetEnchantRules.ValidatePlan(account,assets,plan with {Character=plan.Character with {Level=99}}));
        return Task.CompletedTask;
    }
    private static async Task PetEnchantStorage()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();await using var cleanup=f;
        var beadTemplate=new EquipmentCraftTests.Templates().Get(EquipmentCraftTests.Bead)!;
        var character=f.Account.Selected!;
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            [LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),DateTimeOffset.UtcNow,"PET")]);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(beadTemplate,2,DateTimeOffset.UtcNow)]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var pet=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();var bead=f.Assets.Items.Single();
        var catalog=new EquipmentCraftTests.Catalog {Enchant=new(EquipmentCraftTests.Bead,EquipmentCraftTests.Card,[0],["[creature]"],[],[200],new('A',64),new('B',64))};
        var request=new LocalPetEnchantCommand(7,7,pet.Slot,0,bead.Slot);
        var before=f.Assets;var old=f.Account;long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan=LocalPetEnchantRules.Plan(old,before,request,catalog,now);
        string facts=await f.ReadFactsAsync();
        using(var abandoned=await f.AssetsStore.PreparePetEnchantAsync(old,before,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var forged=await f.AssetsStore.PreparePetEnchantAsync(old,before,plan with {Character=plan.Character with {Level=99}},default);});
        Check.Equal(facts,await f.ReadFactsAsync());
        using(var write=await f.AssetsStore.PreparePetEnchantAsync(old,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(1u,f.Assets.Items.Single().Count);
        Check.Equal(EquipmentCraftTests.Card,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Attributes.Enchantment);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
            {using var stale=await f.AssetsStore.PreparePetEnchantAsync(old,before,plan,default);});
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(EquipmentCraftTests.Card,saved.Selected!.Gameplay.SpecialAssets.Items.Single().Attributes.Enchantment);
        Check.Equal(EquipmentCraftTests.Card,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(saved.Selected.Gameplay.SpecialAssets.Items.Single().Core153.AsSpan(14,4)));
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var cleanup=f;var store=f.AssetsStore;
        var before=f.Assets;var original=Pet(f.Account);string facts=await f.ReadFactsAsync();long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan=LocalPetRenameRules.Plan(f.Account,before,Request(),c,now);
        using(var abandoned=await store.PreparePetRenameAsync(f.Account,before,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_rename BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rename rollback'; END IF;
            END
            """);
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try { using var w=await store.PreparePetRenameAsync(f.Account,before,plan,default);w.Commit(); }
                catch(LocalEntryPersistenceException error)
                {
                    Check.True(error.InnerException is MySqlException {Number:1644} fault&&fault.Message=="rename rollback");
                    throw;
                }
            });
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_rename");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(f.Account,default)));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await store.PreparePetRenameAsync(f.Account,before,plan with {Character=plan.Character with {Level=99}},default);});
        Check.Equal(facts,await f.ReadFactsAsync());
        var old=f.Account;
        using(var w=await store.PreparePetRenameAsync(f.Account,before,plan,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Name="NewPet"}},Pet(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PreparePetRenameAsync(old,before,plan,default);});
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Name="NewPet"}},Pet(saved)));
        Check.True(LocalItemRules.Same(before.Items.Single() with {Count=2},(await cold.ReadAssetsAsync(saved,default)).Items.Single()));
        Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(f.Account,f.Assets,Request(101,"Other"),c,now+9999));
        var reset=LocalPetRenameRules.Plan(f.Account,f.Assets,Request(102,"没有名字"),c,now+10000);
        using(var w=await store.PreparePetRenameAsync(f.Account,f.Assets,reset,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal("PET",Pet(f.Account).Pet!.Name);Check.Equal(1u,f.Assets.Items.Single().Count);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RenameBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"RenameBoot"}?ValueTask.FromResult(new CommandEffect("RenameBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();await using var cleanup=f;var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetRenameExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RenameBoot"));var old=f.Assets;
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(old,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            var original=Pet(f.Account);
            await f.Reconnect(Guid.NewGuid());bool committed=fault==PotionTests.Fault.After;
            var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Name=committed?"NewPet":"PET"}},Pet(saved)));
            Check.True(LocalItemRules.Same(old.Items.Single() with {Count=committed?2u:3u},(await cold.ReadAssetsAsync(saved,default)).Items.Single()));
        }
    }
    private static async Task Tcp()
    {
        var(f,c)=await Create();await using var cleanup=f;long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetRenameExecutor(f.AssetsStore,c,new FoundationExecutor(),()=>now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RenameBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalPetRenameModule.Routes([])),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] body=Convert.FromHexString("D80007050000003233313233");
        await LocalEntryTests.Send(socket,100,body,500);
        Check.Bytes([1,216,0,7],(await LocalEntryTests.ReadExpected(socket,1,100,500)).Body);
        Check.Bytes(LocalPetRenamePackets.Renamed(f.Account.Selected!.Id,"23123"),(await LocalEntryTests.ReadExpected(socket,0,101,500)).Body);
        await LocalEntryTests.ReadExpected(socket,0,105,500);await LocalEntryTests.ReadExpected(socket,0,13,500);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(2u,committed.Items.Single().Count);
        await LocalEntryTests.Send(socket,100,body,500);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,100,500)).Body);
        await LocalEntryTests.ReadExpected(socket,0,101,500);await LocalEntryTests.ReadExpected(socket,0,105,500);await LocalEntryTests.ReadExpected(socket,0,13,500);
        now+=10000;await LocalEntryTests.Send(socket,100,body,501);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,100,501)).Body);
        Check.Equal(committed.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.Same(Pet(owner.Snapshot.Get<LocalAccountSnapshot>()!),Pet(saved)));
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(saved,default)));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPetRenameCatalog(provider);Check.Equal(2,catalog.Prepare([63022,100330837]));
        Check.True(catalog.GetCard(25) is not null);Check.Equal(10000u,catalog.GetCard(25)!.CooldownMilliseconds);
        var resources=new CommerceResourceTexts(provider);string path=resources.Resolve("stackable",25);
        var acquisition=LocalPvfGiftItemTemplates.Parse(25,false,resources.Text(path),resources.Hash(path));
        Check.True(LocalItemRules.SameBoxSourceTemplate(acquisition,catalog.GetCard(25)!.Source));
        Check.Equal("波比",catalog.GetPet(63023)!.DefaultName);Check.Equal("黄金波比",catalog.GetPet(100330838)!.DefaultName);
        var names=new LocalPetNameCatalog(provider);
        Check.Equal("波比",names.DefaultName(63023,catalog.GetPet(63023)!.ResourceHash)!);
        Check.Equal("黄金波比",names.DefaultName(100330838,catalog.GetPet(100330838)!.ResourceHash)!);
        Check.True(names.DefaultName(63023,new string('0',64)) is null);
        Check.True(catalog.GetPet(63022) is null);return Task.CompletedTask;
    }
}
