using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AvatarDrillTests
{
    private sealed class Catalog:ILocalAvatarDrillCatalog
    {
        public LocalAvatarDrillDefinition Source=new(new(7421,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64)),2);
        public LocalAvatarDrillTarget Target=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar) with {InitialAvatarSocketCount=2,InitialAvatarSocketLayout=new(1,2)},3);
        public LocalAvatarDrillDefinition? GetDrill(uint id)=>id==Source.Source.TemplateId?Source:null;
        public LocalAvatarDrillTarget? GetTarget(uint id)=>id==100?Target:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar drill qualification native vectors no overwrite and complete identity",Rules);
        yield return("110CN artifact ticket fills only empty unlocked bag avatars and consumes once",ArtifactTicket);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Avatar drill C44 artifact ticket commits and publishes once and rejects repeats",TicketRoute);
        yield return("Avatar drill atomic debit sockets rollback forged writer and cold recovery",Storage);
        yield return("Avatar drill TCP206 ACK bags replay and unknown COMMIT owner retirement",TcpAndFaults);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF7421 action2 and rare two/three-hole layouts are prepared",Actual);}
    private static LocalAvatarDrillCommand Request()=>new(206,65,0,100);
    private static LocalSpecialAsset Avatar(LocalAccountSnapshot a)=>a.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(bool artifact=false)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var c=new Catalog();
            if(artifact)
            {
                c.Source=new(c.Source.Source with {TemplateId=LocalAvatarDrillRules.ArtifactTicketId},4);
                c.Target=c.Target with {Grade=4};
            }
            var (profile,assets)=AvatarServiceTestSeed.PlanGrant(f.Account,f.Assets,c.Source.Source,65);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Gameplay=profile},assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            return(f,c);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static LocalAvatarDrillPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Catalog c)
        =>LocalAvatarDrillRules.Plan(account,assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static Task ArtifactTicket()
    {
        var c=new Catalog();
        c.Source=new(c.Source.Source with {TemplateId=LocalAvatarDrillRules.ArtifactTicketId},4);
        c.Target=c.Target with {Grade=4};
        var (account,assets)=AvatarServiceTestSeed.Materialized(c.Source.Source,65);
        var first=Avatar(account);
        var second=first with {InstanceId=Guid.NewGuid(),Slot=1,Avatar=first.Avatar! with {DetailId=Guid.NewGuid(),Sockets=new byte[30].ToImmutableArray()}};
        var locked=first with {InstanceId=Guid.NewGuid(),Slot=2,Avatar=first.Avatar! with {DetailId=Guid.NewGuid()},Attributes=first.Attributes with {Locked=true}};
        var filled=first with {InstanceId=Guid.NewGuid(),Slot=3,Avatar=first.Avatar! with
            {DetailId=Guid.NewGuid(),Sockets=LocalSpecialAssetsRules.InitialAvatarSockets(c.Target.Template)}};
        var character=account.Selected!;
        LocalAccountSnapshot With(params LocalSpecialAsset[] rows)
        {
            var updated=character with {Gameplay=character.Gameplay with {SpecialAssets=new(rows.ToImmutableArray())}};
            return account with {Selected=updated,Characters=[updated]};
        }
        var request=new LocalAvatarDrillCommand(44,65,0,0){TicketSnapshot=(assets.Revision,assets.AccountRevision)};
        LocalAvatarDrillPlan Use(LocalAccountSnapshot who,LocalAvatarDrillCommand req)=>
            LocalAvatarDrillRules.Plan(who,assets,req,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var before=With(first,second,locked,filled);
        var plan=Use(before,request);
        LocalAvatarDrillRules.ValidatePlan(before,assets,plan);
        var after=plan.Character.Gameplay.SpecialAssets.Items;
        Check.Equal(2u,plan.Assets.Items.Single().Count);
        Check.True(after[0].Avatar!.Sockets.SequenceEqual(filled.Avatar!.Sockets));
        Check.True(after[1].Avatar!.Sockets.SequenceEqual(filled.Avatar!.Sockets));
        Check.True(after[2]==locked && after[3]==filled && after[0].InstanceId==first.InstanceId);
        Check.Throws<InvalidDataException>(()=>Use(With(locked,filled),request));
        Check.Throws<InvalidDataException>(()=>Use(before,Request()));
        Check.Throws<InvalidDataException>(()=>Use(before,request with {TicketSnapshot=(assets.Revision+1,assets.AccountRevision)}));
        c.Target=c.Target with {Grade=3};
        Check.Throws<InvalidDataException>(()=>Use(before,request));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        Check.Equal(((ushort)0,100u,(ushort)65),LocalAvatarDrillPackets.Read([0,0,100,0,0,0,65,0]));
        Check.Bytes([1,0,0,65,0],LocalAvatarDrillPackets.Accepted(0,65));Check.Bytes([0,0,0],LocalAvatarDrillPackets.Rejected());
        foreach(byte[] bad in new byte[][]{[0,0,100,0,0,0,65],[0,0,100,0,0,0,65,0,0],[224,1,100,0,0,0,65,0]})Check.Throws<ProtocolException>(()=>LocalAvatarDrillPackets.Read(bad));
        var c=new Catalog();var f=AvatarServiceTestSeed.Materialized(c.Source.Source,65);var original=Avatar(f.Account);var plan=Plan(f.Account,f.Assets,c);
        byte[] expected=Convert.FromHexString("0100FFFFFFFF0200FFFFFFFF000000000000000000000000000000000000");
        Check.Bytes(expected,Avatar(f.Account with {Selected=plan.Character}).Avatar!.Sockets.ToArray());
        Check.True(LocalSpecialAssetsRules.Same(original with {Avatar=original.Avatar! with {Sockets=expected.ToImmutableArray()}},Avatar(f.Account with {Selected=plan.Character})));
        Check.Equal(2u,plan.Assets.Items.Single().Count);LocalAvatarDrillRules.ValidatePlan(f.Account,f.Assets,plan);
        Check.Throws<InvalidDataException>(()=>LocalAvatarDrillRules.Plan(f.Account,f.Assets,Request() with {AvatarTemplate=101},c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        foreach(byte grade in new byte[]{0,1,2,4}){c.Target=c.Target with {Grade=grade};Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));}c.Target=c.Target with {Grade=3};
        var account=f.Account;
        foreach(var altered in new[]{original with {Attributes=original.Attributes with {Locked=true}},original with {Avatar=original.Avatar! with {Sockets=expected.ToImmutableArray()}},original with {Avatar=original.Avatar! with {Sockets=[0,0,1,0,0,0]}},original with {Attributes=original.Attributes with {ExpiresAt=1}}})
        {
            f.Account=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {SpecialAssets=account.Selected.Gameplay.SpecialAssets with {Items=[altered]}}}};
            Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
        }
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var fixture=f;c.Target=c.Target with {Template=c.Target.Template with {InitialAvatarSocketCount=3,InitialAvatarSocketLayout=new(16,4,4)}};var original=Avatar(f.Account);var plan=Plan(f.Account,f.Assets,c);Check.Bytes(Convert.FromHexString("1000FFFFFFFF0400FFFFFFFF0400FFFFFFFF000000000000000000000000"),Avatar(f.Account with {Selected=plan.Character}).Avatar!.Sockets.ToArray());string facts=await f.ReadFactsAsync();var before=f.Assets;
        using(await f.AssetsStore.PrepareAvatarDrillAsync(f.Account,before,plan,default)){}Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_drill BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='drill rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.AssetsStore.PrepareAvatarDrillAsync(f.Account,before,plan,default);});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_drill");}Check.Equal(facts,await f.ReadFactsAsync());
        var forged=plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with {Items=[Avatar(f.Account with {Selected=plan.Character}) with {Avatar=original.Avatar! with {Sockets=[1,0,0,0,0,0]}}]}}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareAvatarDrillAsync(f.Account,before,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        using(var write=await f.AssetsStore.PrepareAvatarDrillAsync(f.Account,before,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(2u,f.Assets.Items.Single().Count);var saved=Avatar(f.Account);Check.Equal(original.InstanceId,saved.InstanceId);
        await f.Reconnect(Guid.NewGuid());Check.True(LocalSpecialAssetsRules.Same(saved,Avatar(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"DrillBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"DrillBoot"}?ValueTask.FromResult(new CommandEffect("DrillBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task TicketRoute()
    {
        var(f,c)=await Create(artifact:true);
        await using var fixture=f;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDrillExecutor(f.AssetsStore,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("DrillBoot"));
        var notices=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            notices.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        var handler=Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty,null,()=>DateTimeOffset.UtcNow,
            prepareArtifactTicket:ids=>Check.True(ids.SequenceEqual([100u])))[44];
        var body=new PacketWriter(15).U16(65).U8(0).U32(9001).U32(LocalAvatarDrillRules.ArtifactTicketId).U32(0).Bytes();
        async Task<string> Use(ushort sequence)=>(await handler.HandleAsync(
            new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,44,sequence,false,body,body),context,default)).Outcome;
        Check.Equal("Client110ArtifactTicketUsed",await Use(1));
        Check.True(notices.Select(n=>n.Opcode).SequenceEqual(new ushort[]{44,13,13}));
        Check.True(notices[0].Body[0]==1 && notices[1].Body[0]==1 && notices[2].Body[0]==0);
        Check.Equal("Client110ArtifactTicketRejected",await Use(2));
        Check.True(notices.Count==4 && notices[3].Opcode==44 && notices[3].Body[0]==0);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.Bytes(LocalSpecialAssetsRules.InitialAvatarSockets(c.Target.Template).ToArray(),Avatar(f.Account).Avatar!.Sockets.ToArray());
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();await using var fixture=f;var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDrillExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DrillBoot"));var old=f.Assets;
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(old,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;
            Check.Equal(saved?2u:3u,f.Assets.Items.Single().Count);
            Check.True(saved?Avatar(f.Account).Avatar!.Sockets.Length==30:Avatar(f.Account).Avatar!.Sockets.IsEmpty);
        }
    }
    private static async Task TcpAndFaults()
    {
        await UnknownCommit();var(f,c)=await Create();await using var fixture=f;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDrillExecutor(f.AssetsStore,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DrillBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAvatarDrillModule.Routes((_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        await LocalEntryTests.Send(socket,206,[0,0,100,0,0,0,65,0],206);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,13,206)).Body[0]);
        Check.Bytes([1,0,0,65,0],(await LocalEntryTests.ReadExpected(socket,1,206,206)).Body);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,206)).Body[0]);
        await LocalEntryTests.Send(socket,206,[0,0,100,0,0,0,65,0],206);await LocalEntryTests.ReadExpected(socket,0,13,206);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,206,206)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,206);
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAvatarDrillCatalog(provider);catalog.Prepare(5,[405560044,1690013]);
        Check.Equal((byte)2,catalog.GetDrill(7421)!.NativeRestriction);Check.Equal(10u,catalog.GetDrill(7421)!.Source.StackLimit);
        var target=catalog.GetTarget(405560044)!;Check.Equal((byte)3,target.Grade);Check.Equal((byte)2,target.Template.InitialAvatarSocketCount);
        Check.Equal(30,LocalSpecialAssetsRules.InitialAvatarSockets(target.Template).Length);
        var pants=catalog.GetTarget(1690013)!;Check.Equal((byte)3,pants.Grade);Check.Equal((byte)3,pants.Template.InitialAvatarSocketCount);
        Check.Bytes(Convert.FromHexString("1000FFFFFFFF0400FFFFFFFF0400FFFFFFFF000000000000000000000000"),LocalSpecialAssetsRules.InitialAvatarSockets(pants.Template).ToArray());return Task.CompletedTask;
    }
}
