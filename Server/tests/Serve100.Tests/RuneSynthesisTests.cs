using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class RuneSynthesisTests
{
    private sealed class Catalog(ImmutableArray<LocalRuneGiftCandidate> candidates,uint upgrade=0,uint chance=10000):ILocalRuneSynthesisCatalog
    {
        public ImmutableArray<LocalRuneGiftCandidate> Candidates=>candidates;
        public bool AccessAllowed {get;init;}=true;
        public bool PortableAccessAllowed {get;init;}=true;
        public LocalRuneSynthesisTicket? PortableTicket {get;init;}
        public void RequireAccess(LocalCharacter character,byte group){if(!AccessAllowed)throw new InvalidDataException("Synthetic absent synthesis NPC");}
        public void RequirePortableAccess(LocalCharacter character){if(!PortableAccessAllowed)throw new InvalidDataException("Synthetic inaccessible town");}
        public LocalRuneSynthesisTicket? Ticket(uint template)=>PortableTicket?.Template.TemplateId==template?PortableTicket:null;
        public LocalRuneSynthesisRecipe? Recipe(byte group,byte mode,uint rarity)=>group<=2&&mode<=1&&rarity<=3
            ?new(group,mode,(byte)rarity,3,48000,upgrade,chance):null;
    }
    private static LocalRuneGiftCandidate Candidate(LocalSpecialAsset item)
    {
        var t=item.Template;var f=t.Rune!;
        return new(t.TemplateId,f.Job,f.GrowType,f.Rarity,f.Group,f.SkillIndex,new(t,ImmutableDictionary<byte,ushort>.Empty,0,0,1));
    }
    private static LocalRuneSynthesisCommand Request=>new(1,1,0,3,3,[0,1,2,ushort.MaxValue,ushort.MaxValue]);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Rune synthesis C1650 admitted channel scene retains exact NPC location and dedicated frozen proof",ChannelTownExecutor);
        yield return("Native rune synthesis1650 exact39B request and8B result use one Host route",Wire);
        yield return("Rune synthesis freezes complete reward with three debits and PVF gold in one plan",Rules);
        yield return("Rune synthesis rejects stale sources locks grade tickets incomplete pools and forged plans",Rejects);
        yield return("Own-class rune synthesis rejects foreign-profession input",OwnInput);
        yield return("Rune and both talisman families synthesize in full pages with forced upgrades and own-class mode",Families);
        yield return("Rune synthesis requires a matching visible NPC role in its actual town",Scenes);
        yield return("Rune synthesis resource parser preserves exact fees and probability rows",Resources);
        yield return("Portable synthesis rejects wrong tickets, invalid uses and incomplete materials without a plan",TicketGuards);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Rune synthesis MySQL actual channel NPC and portable proofs preserve Selected saved town and complete cold rewards",ChannelTownMySql);
        yield return("Rune synthesis MySQL TCP atomic cost and UID detail rollback replay cold read and send failure",MySqlTcp);
        yield return("Actual PVF rune synthesis prepares every rune book candidate and all compound costs",Actual);
    }
    private static Task Wire()
    {
        var routes=LocalRuneSynthesisModule.Routes().ToArray();Check.Equal(1,routes.Length);Check.Equal((ushort)1650,routes[0].Key.Opcode);
        byte[] b=Convert.FromHexString("0102030405060708090A0B0C0D01000300000002000000000001000200FFFFFFFF000000000000");
        var r=LocalRuneSynthesisPackets.Read(b);Check.Equal((byte)1,r.Group);Check.Equal((byte)0,r.Mode);Check.Equal(3u,r.Count);Check.Equal(2u,r.Rarity);
        Check.True(r.Slots.SequenceEqual(new ushort[]{0,1,2,65535,65535}));Check.Equal(0u,r.TicketTemplate);Check.Equal((ushort)0,r.TicketSlot);
        Check.Throws<ProtocolException>(()=>LocalRuneSynthesisPackets.Read(b[..^1]));Check.Throws<ProtocolException>(()=>LocalRuneSynthesisPackets.Read([..b,0]));
        Check.Bytes(Convert.FromHexString("0150007856341201"),LocalRuneSynthesisPackets.Accepted(80,0x12345678,true));
        Check.Bytes(new byte[]{0,0,0},LocalRuneSynthesisPackets.Rejected());
        Check.True(LocalRuneSynthesisRules.SameRequest(Request with {NativeRequestPosition=1,NativeRequestIsNew=true},Request with {NativeRequestPosition=1,NativeRequestIsNew=false}));
        Check.True(!LocalRuneSynthesisRules.SameRequest(Request with {NativeRequestPosition=1},Request with {NativeRequestPosition=65537}));return Task.CompletedTask;
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog) Setup()
    {
        var items=Enumerable.Range(0,4).Select(i=>RuneEquipmentTests.Item((ushort)i,(uint)(100400002+i),(uint)(9+i))).ToArray();
        var account=RuneEquipmentTests.Account(items);
        return(account,new(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]){Gold=100000},new(items.Select(Candidate).ToImmutableArray()));
    }
    private static Task Rules()
    {
        var f=Setup();var plan=LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,f.Catalog,1800000000,123);
        Check.Equal(52000L,plan.Assets.Gold);Check.Equal(2,plan.Character.Gameplay.SpecialAssets.Items.Length);
        var result=plan.Character.Gameplay.SpecialAssets.Items.Single(i=>i.InstanceId==Guid.Empty);
        Check.Equal((ushort)0,result.Slot);Check.Equal(Guid.Empty,result.Rune!.DetailId);Check.Equal(153,result.Core153.Length);
        Check.True(new[]{result.Rune.First,result.Rune.Second,result.Rune.Third}.Distinct().Count()==3);
        Check.True(LocalSpecialAssetsRules.Same(f.Account.Selected!.Gameplay.SpecialAssets.Items[3],plan.Character.Gameplay.SpecialAssets.Items.Single(i=>i.InstanceId!=Guid.Empty)));
        LocalRuneSynthesisRules.ValidatePlan(f.Account,f.Assets,plan);
        var again=LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,f.Catalog,1800000000,123);
        Check.True(LocalSpecialAssetsRules.SameState(plan.Character.Gameplay.SpecialAssets,again.Character.Gameplay.SpecialAssets));
        return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        var f=Setup();
        foreach(var request in new[]{Request with {Count=2},Request with {Rarity=2},Request with {Group=0},Request with {Slots=[0,0,2,65535,65535]},
            Request with {Slots=[0,1,79,65535,65535]},Request with {Slots=[0,1,2,3,65535]},Request with {TicketTemplate=100},Request with {TicketSlot=65}})
            Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,f.Assets,request,f.Catalog,1800000000,1));
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,f.Assets with {Gold=1},Request,f.Catalog,1800000000,1));
        foreach(var attrs in new[]{f.Account.Selected!.Gameplay.SpecialAssets.Items[0].Attributes with {Locked=true},f.Account.Selected.Gameplay.SpecialAssets.Items[0].Attributes with {ExpiresAt=1}})
        {
            var original=f.Account.Selected;var item=original.Gameplay.SpecialAssets.Items[0] with {Attributes=attrs};
            var c=original with {Gameplay=original.Gameplay with {SpecialAssets=new(original.Gameplay.SpecialAssets.Items.SetItem(0,item))}};
            Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account with {Selected=c},f.Assets,Request,f.Catalog,1800000000,1));
        }
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,new Catalog(f.Catalog.Candidates,1),1800000000,1));
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,new Catalog(f.Catalog.Candidates,0,3000),1800000000,1));
        var plan=LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,f.Catalog,1800000000,1);
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=100000}}));
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.ValidatePlan(f.Account,f.Assets,plan with {ResultTemplate=1}));
        return Task.CompletedTask;
    }
    private static Task Scenes()
    {
        var f=Setup();
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,new Catalog(f.Catalog.Candidates){AccessAllowed=false},1800000000,1));
        var buyer=TownRouteCatalogTests.Character(100) with {Town=38,Area=0};
        foreach(int type in new[]{0,1})
        {
            var commerce=CommerceTests.FixtureCatalog(change:(texts,_)=>texts["npc/local.npc"]="[role]\n`[rune compound]` 0 `[talisman compound]` "+type+"\n[/role]\n");
            commerce.RequireRuneSynthesis(buyer,0);commerce.RequireRuneSynthesis(buyer,(byte)(type+1));
            Check.Throws<InvalidDataException>(()=>commerce.RequireRuneSynthesis(buyer,(byte)(2-type)));
            Check.Throws<InvalidDataException>(()=>commerce.RequireRuneSynthesis(buyer with {Area=1},0));
            Check.Throws<InvalidDataException>(()=>commerce.RequireRuneSynthesis(buyer with {Town=39},(byte)(type+1)));
        }
        var hidden=CommerceTests.FixtureCatalog(change:(texts,_)=>{
            texts["npc/local.npc"]="[role]\n`[rune compound]` 0 `[talisman compound]` 0\n[/role]\n";
            texts["etc/hiddenNpc.etc"]="[hidden npc]\n1\n[/hidden npc]\n";
        });
        Check.Throws<InvalidDataException>(()=>hidden.RequireRuneSynthesis(buyer,0));
        return Task.CompletedTask;
    }
    private static Task OwnInput()
    {
        var f=Setup();var c=f.Account.Selected!;var original=c.Gameplay.SpecialAssets.Items[0];
        var foreign=original with {Template=original.Template with {UsableJobs=2,Rune=original.Template.Rune! with {Job=1}}};
        var changed=c with {Gameplay=c.Gameplay with {SpecialAssets=new(c.Gameplay.SpecialAssets.Items.SetItem(0,foreign))}};
        var catalog=new Catalog(f.Catalog.Candidates.SetItem(0,Candidate(foreign)));
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account with {Selected=changed},f.Assets,Request with {Mode=1},catalog,1800000000,1));
        return Task.CompletedTask;
    }
    private static Task Families()
    {
        foreach(byte group in new byte[]{0,1,2})foreach(byte mode in new byte[]{0,1})
        {
            byte grade=group==0?(byte)0:(byte)2;
            LocalSpecialAsset source=group==0?RuneEquipmentTests.Stone():RuneEquipmentTests.Item();
            source=source with {Template=source.Template with {Rune=group==0?null:source.Template.Rune! with {Rarity=grade,Group=group}}};
            var template=source.Template;
            var upper=template with {TemplateId=template.TemplateId+50000,Rune=template.Rune is {} rune?rune with {Rarity=(byte)(grade+1)}:null,
                RuneStone=template.RuneStone is {} stone?stone with {Rarity=(byte)(grade+1)}:null};
            LocalRuneGiftCandidate Product(LocalSpecialTemplate t)=>new(t.TemplateId,0,1,t.Rune?.Rarity??t.RuneStone!.Rarity,group,9,new(t,ImmutableDictionary<byte,ushort>.Empty,0,0,1));
            var catalog=new Catalog([Product(template),Product(upper)],10000);
            int first=group==0?80:0,capacity=group==0?240:80;
            var items=Enumerable.Range(first,capacity).Select(n=>source with {InstanceId=Guid.NewGuid(),Slot=(ushort)n,
                Rune=source.Rune is {} detail?detail with {DetailId=Guid.NewGuid()}:null,
                RuneStone=source.RuneStone is {} stone?stone with {DetailId=Guid.NewGuid()}:null}).ToArray();
            var account=RuneEquipmentTests.Account(items);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]){Gold=100000};
            var request=Request with {Group=group,Mode=mode,Rarity=grade,Slots=[(ushort)first,(ushort)(first+1),(ushort)(first+2),65535,65535]};
            var plan=LocalRuneSynthesisRules.Plan(account,assets,request,catalog,1800000000,13);
            Check.True(plan.Upgraded);Check.Equal(upper.TemplateId,plan.ResultTemplate);Check.Equal((ushort)first,plan.ResultSlot);
            Check.Equal(capacity-2,plan.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(52000L,plan.Assets.Gold);
            LocalRuneSynthesisRules.ValidatePlan(account,assets,plan);
        }
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        var rules=LocalRuneSynthesisCatalog.Parse("[compound info]\n1 0 2 3 28500 2500 3000 3 3 48000 0 3000\n[/compound info]\n");
        Check.Equal(2,rules.Count);Check.Equal(28500u,rules[(1,0,2)].Gold);Check.Equal(2500u,rules[(1,0,2)].UpgradeChance);Check.Equal(3000u,rules[(1,0,2)].OwnClassChance);
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisCatalog.Parse("[compound info]\n1 0 2 3 28500 2500\n[/compound info]"));return Task.CompletedTask;
    }
    private static LocalItemTemplate PortableTemplate(long? expiration=null)
        =>new(490022750,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new('C',64))
            {PvfGiftItem=true,ResourceExpiration=expiration};
    private static Task TicketGuards()
    {
        var f=Setup();
        const long time=1800000000;
        var template=PortableTemplate(time+50);
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.FromUnixTimeSeconds(time));
        var source=new LocalItemAsset(Guid.NewGuid(),template,1,0,3,grant.Attributes,grant.Raw119,[]);
        var assets=f.Assets with {Gold=0,Items=[source]};
        var catalog=new Catalog(f.Catalog.Candidates){AccessAllowed=false,PortableTicket=new(template,1)};
        var request=Request with {TicketTemplate=template.TemplateId,TicketSlot=source.Slot};
        var plan=LocalRuneSynthesisRules.Plan(f.Account,assets,request,catalog,time,123);
        Check.Equal(0L,plan.Assets.Gold);
        Check.Equal(0,plan.Assets.Items.Length);
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.ValidatePlan(f.Account,assets,plan with {Assets=plan.Assets with {Items=[source]}}));
        foreach(var illegal in new[]{request with {TicketTemplate=0},request with {TicketSlot=0},request with {TicketSlot=4},
            request with {TicketTemplate=10317915},request with {Group=2},request with {Mode=2},request with {Count=2},
            request with {Slots=[0,0,2,65535,65535]},request with {Slots=[0,1,79,65535,65535]}})
            Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,assets,illegal,catalog,time,123));
        foreach(var wrong in new[]{source with {Attributes=source.Attributes with {Locked=true}},source with {Location=2},
            source with {Template=template with {ResourceHash=new('D',64)}},source with {Count=0}})
            Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,assets with {Items=[wrong]},request,catalog,time,123));
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,assets with {Items=[]},request,catalog,time,123));
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,assets,request,catalog,time+50,123));
        var inaccessible=new Catalog(f.Catalog.Candidates){PortableAccessAllowed=false,PortableTicket=new(template,1)};
        Check.Throws<InvalidDataException>(()=>LocalRuneSynthesisRules.Plan(f.Account,assets,request,inaccessible,time,123));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var configuration=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalRuneSynthesisCatalog(provider,commerce);catalog.Prepare();Check.True(catalog.Candidates.Length>1000);
        var lucille=TownRouteCatalogTests.Character(100,12353,12360,12361,12372) with {Town=92,Area=0};
        catalog.RequireAccess(lucille,0);catalog.RequireAccess(lucille,2);
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(lucille,1));
        Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(lucille with {Area=255},2));
        Check.Equal(48000u,catalog.Recipe(1,0,3)!.Gold);Check.Equal(64000u,catalog.Recipe(2,1,3)!.Gold);Check.Equal(24000u,catalog.Recipe(0,0,3)!.Gold);
        Check.True(catalog.Candidates.Select(c=>c.TemplateId).Distinct().Count()==catalog.Candidates.Length);
        var resources=new CommerceResourceTexts(provider);
        var ordinary=new LocalPvfItemTemplates(provider);
        ordinary.RegisterGiftTemplates(catalog.TicketTemplates);
        Check.Equal(6,catalog.TicketTemplates.Count());
        Check.True(catalog.Ticket(10317915) is null&&catalog.Ticket(10317916) is null);
        const long time=1800000000;
        foreach(var (id,group) in new (uint,byte)[]{(10317914,0),(10318034,0),(490022743,0),(490022750,1),(10317913,2),(10318035,2)})
        {
            string path=resources.Resolve("stackable",id);
            var ticket=LocalPvfGiftItemTemplates.Parse(id,false,resources.Text(path),resources.Hash(path));
            Check.Equal(ticket,ordinary.Get(id));
            Check.Equal(group,catalog.Ticket(id)!.Group);
            Check.Equal(id switch {490022743 or 490022750=>1915567200L,10318034 or 10318035=>1915826400L,_=>(long?)null},ticket.ResourceExpiration);
            var candidate=catalog.Candidates.First(c=>c.Group==group&&c.Rarity==2&&c.Job==0&&c.GrowType==1);
            var now=DateTimeOffset.FromUnixTimeSeconds(time);
            var grant=LocalGiftSpecialRewards.Create(candidate.Product,0,now,123456);
            ushort slot=(ushort)(group==0?80:0);
            var materials=Enumerable.Range(slot,3).Select(n=>new LocalSpecialAsset(Guid.NewGuid(),grant.Template,46,(ushort)n,grant.Attributes,grant.Core153)
            {
                Rune=grant.Rune is {} rune?rune with {DetailId=Guid.NewGuid()}:null,
                RuneStone=grant.RuneStone is {} stone?stone with {DetailId=Guid.NewGuid()}:null
            }).ToArray();
            var account=RuneEquipmentTests.Account(materials);
            var character=account.Selected! with {Town=38,Area=1};
            account=account with {Selected=character,Characters=[character]};
            Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(character,group));
            var ticketGrant=LocalGiftBoxRules.Grant(ticket,2,now);
            var item=new LocalItemAsset(Guid.NewGuid(),ticket,2,0,65,ticketGrant.Attributes,ticketGrant.Raw119,[]);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[item]};
            foreach(byte mode in new byte[]{0,1})
            {
                var request=Request with {Group=group,Mode=mode,Rarity=2,TicketTemplate=id,TicketSlot=65,
                    Slots=[slot,(ushort)(slot+1),(ushort)(slot+2),ushort.MaxValue,ushort.MaxValue]};
                var plan=LocalRuneSynthesisRules.Plan(account,assets,request,catalog,time,123);
                Check.Equal(0L,plan.Assets.Gold);
                Check.Equal(1u,LocalItemRules.All(plan.Assets).Single().Count);
                Check.Equal(item.InstanceId,LocalItemRules.All(plan.Assets).Single().InstanceId);
                Check.Equal(1,plan.Character.Gameplay.SpecialAssets.Items.Length);
                var result=catalog.Candidates.Single(c=>c.TemplateId==plan.ResultTemplate);
                Check.Equal(group,result.Group);
                Check.Equal(new Random(123).Next(10000)<catalog.Recipe(group,mode,2)!.UpgradeChance,plan.Upgraded);
                if(mode==1)Check.True(result.Job==0&&result.GrowType==1);
                LocalRuneSynthesisRules.ValidatePlan(account,assets,plan);
            }
        }
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RuneSynthesisBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ILocalRuneSynthesisCatalog catalog):ICommandExecutor
    {
        private readonly ICommandExecutor inner=new LocalRuneSynthesisExecutor(f.AssetsStore,catalog,new FoundationExecutor());
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"RuneSynthesisBoot"}?ValueTask.FromResult(new CommandEffect("RuneSynthesisBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task MySqlTcp()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var c=f.Account.Selected!;
        var candidates=Enumerable.Range(0,4).Select(i=>Candidate(RuneEquipmentTests.Item((ushort)i,(uint)(100400002+i),(uint)(9+i)))).ToImmutableArray();
        var ticketTemplate=PortableTemplate();
        var catalog=new Catalog(candidates){PortableTicket=new(ticketTemplate,1)};
        var grants=Enumerable.Range(0,7).Select(i=>LocalGiftSpecialRewards.Create(candidates[i%4].Product,0,DateTimeOffset.UtcNow,123456)).ToImmutableArray();
        var profile=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,grants);
        var character=c with {Level=100,Gameplay=profile with {Progression=profile.Progression with {GrowType=0x11}}};
        var ticketGrant=LocalGiftBoxRules.Grant(ticketTemplate,2,DateTimeOffset.UtcNow);
        var assets=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[ticketGrant],new(Gold:200000-f.Assets.Gold),nextCharacter:character);
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,character,assets,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        await using var owner=new GameSession(8,new Bootstrap(f,catalog));await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RuneSynthesisBoot"));
        var before=f.Account.Selected!.Gameplay.SpecialAssets;var facts=await f.ReadFactsAsync();
        var ticket=f.Assets.Items.Single(i=>i.Template==ticketTemplate);
        var routes=LocalRuneSynthesisModule.Routes().ToArray();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        byte[] body=Convert.FromHexString("0102030405060708090A0B0C0D01000300000003000000000001000200FFFFFFFF000000000000");
        var staleFrames=new List<WirePacket>();
        await routes[0].Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1650,0,false,body,[]),
            new RouteContext(owner,(raw,_)=>{staleFrames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
                {NativeRequestPosition=0,NativeRequestIsNew=false},default);
        Check.Bytes(new byte[]{0,0,0},staleFrames.Single().Body);Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_rune_synthesis BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rune synthesis rollback'");
        try{await LocalEntryTests.Send(socket,1650,body,1);Check.Bytes(new byte[]{0,0,0},(await Expected(1,1650,1)).Body);Check.Equal(facts,await f.ReadFactsAsync());}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_rune_synthesis");}
        await LocalEntryTests.Send(socket,1650,body,1);Check.Bytes(new byte[]{0,0,0},(await Expected(1,1650,1)).Body);Check.Equal(facts,await f.ReadFactsAsync());
        await LocalEntryTests.Send(socket,1650,body,2);await Success(2);Sync();
        Check.Equal(152000L,f.Assets.Gold);Check.Equal(5,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        var reward=f.Account.Selected.Gameplay.SpecialAssets.Items.Single(i=>i.Slot==0);Check.True(reward.InstanceId!=Guid.Empty&&reward.Rune!.DetailId!=Guid.Empty);
        Check.True(before.Items.All(i=>i.InstanceId!=reward.InstanceId));Check.Equal(153,reward.Core153.Length);
        foreach(var old in before.Items.Skip(3))Check.True(LocalSpecialAssetsRules.Same(old,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(i=>i.InstanceId==old.InstanceId)));
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,1650,body,2);await Success(2);Check.Equal(facts,await f.ReadFactsAsync());
        await LocalEntryTests.Send(socket,1650,body,3);Check.Bytes(new byte[]{0,0,0},(await Expected(1,1650,3)).Body);Check.Equal(facts,await f.ReadFactsAsync());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,restored.Selected!.Gameplay.SpecialAssets));
        Check.Equal(f.Assets.Gold,(await cold.ReadAssetsAsync(restored,default)).Gold);
        byte[] second=body.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(second.AsSpan(23),3);BinaryPrimitives.WriteUInt16LittleEndian(second.AsSpan(25),4);BinaryPrimitives.WriteUInt16LittleEndian(second.AsSpan(27),5);
        BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(33),ticket.Template.TemplateId);
        BinaryPrimitives.WriteUInt16LittleEndian(second.AsSpan(37),ticket.Slot);
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_rune_ticket BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rune ticket rollback after bag mutation'");
        try
        {
            await LocalEntryTests.Send(socket,1650,second,4);
            Check.Bytes(new byte[]{0,0,0},(await Expected(1,1650,4)).Body);
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_rune_ticket");}
        await LocalEntryTests.Send(socket,1650,second,4);
        Check.Bytes(new byte[]{0,0,0},(await Expected(1,1650,4)).Body);
        Check.Equal(facts,await f.ReadFactsAsync());
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1650,5,second),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await routes[0].Value.HandleAsync(packet,new RouteContext(owner,(_,_)=>throw new IOException("synthetic send failure"),(_,_)=>ValueTask.CompletedTask){NativeRequestPosition=5,NativeRequestIsNew=true},default));Sync();
        Check.Equal(152000L,f.Assets.Gold);
        Check.Equal(1u,f.Assets.Items.Single(i=>i.InstanceId==ticket.InstanceId).Count);
        Check.Equal(3,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,1650,second,5);await Success(5,1);Check.Equal(facts,await f.ReadFactsAsync());
        byte[] last=second.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan(23),0);BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan(25),1);BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan(27),6);
        await LocalEntryTests.Send(socket,1650,last,6);await Success(6,0);Sync();
        Check.Equal(152000L,f.Assets.Gold);Check.True(f.Assets.Items.All(i=>i.InstanceId!=ticket.InstanceId));
        Check.Equal(1,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,1650,last,6);await Success(6,0);Check.Equal(facts,await f.ReadFactsAsync());
        await LocalEntryTests.Send(socket,1650,last,7);Check.Bytes(new byte[]{0,0,0},(await Expected(1,1650,7)).Body);
        Check.Equal(facts,await f.ReadFactsAsync());
        var ticketCold=await f.ColdMySqlStoreAsync();
        var ticketRestored=await ticketCold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,ticketRestored.Selected!.Gameplay.SpecialAssets));
        var ticketAssets=await ticketCold.ReadAssetsAsync(ticketRestored,default);
        Check.Equal(f.Assets.Gold,ticketAssets.Gold);Check.True(ticketAssets.Items.All(i=>i.InstanceId!=ticket.InstanceId));
        await f.Reconnect(Guid.NewGuid());var retired=await owner.SubmitAsync(Request with {Sequence=7});Check.Equal(LocalAvatarCompoundStatus.LeaseLost,((LocalRuneSynthesisOutcome)retired.Outcome!).Result);
        await server.StopAsync();Check.Equal(0,server.ActiveConnections);
        void Sync(){f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;}
        async Task<WirePacket> Expected(byte cls,ushort opcode,ushort seq){var p=await LocalEntryTests.Read(socket);Check.Equal(cls,p.Class);Check.Equal(opcode,p.Opcode);Check.Equal(seq,p.Sequence);return p;}
        async Task Success(ushort seq,uint? ticketCount=null)
        {
            var ordinary=await Expected(0,14,seq);Check.Equal((byte)0,ordinary.Body[0]);Check.Equal(156,ordinary.Body.Length);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(ordinary.Body.AsSpan(1)));
            Check.Equal(ticketCount is null?(ushort)0:ticket.Slot,BinaryPrimitives.ReadUInt16LittleEndian(ordinary.Body.AsSpan(3)));
            Check.Equal(ticketCount is null?0u:ticketCount==0?uint.MaxValue:ticket.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(ordinary.Body.AsSpan(5)));
            Check.Equal(ticketCount??152000u,BinaryPrimitives.ReadUInt32LittleEndian(ordinary.Body.AsSpan(9)));
            var bag=await Expected(0,13,seq);Check.Equal((byte)46,bag.Body[0]);
            var ack=await Expected(1,1650,seq);Check.Equal(8,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);Check.Equal((byte)0,ack.Body[7]);
            var committed=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single(i=>i.Slot==BinaryPrimitives.ReadUInt16LittleEndian(ack.Body.AsSpan(1)));
            Check.Equal(committed.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(3)));
        }
    }
}

