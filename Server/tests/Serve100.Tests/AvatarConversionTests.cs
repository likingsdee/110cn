using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class AvatarConversionTests
{
    private sealed class Catalog:ILocalAvatarConversionCatalog
    {
        public LocalAvatarConversionDefinition Source=new(new(7422,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64)),ImmutableDictionary<uint,uint>.Empty.Add(100,101));
        public LocalAvatarConversionTarget Input=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar) with {InitialAvatarSocketCount=3,InitialAvatarSocketLayout=new(16,4,4)},3);
        public LocalAvatarConversionTarget Output=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar) with {TemplateId=101,ResourceHash=new('B',64)},3);
        public LocalAvatarConversionDefinition? GetConversion(uint id)=>id==7422?Source:null;
        public LocalAvatarConversionTarget? GetTarget(uint id)=>id==100?Input:id==101?Output:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Beast conversion action grammar monetary acquisition and clone appearance reset",BeastMetadataAndRules);
        yield return("Avatar conversion preserves instance details and rejects expired locked unlisted variants",Rules);
        yield return("Avatar conversion atomic debit rollback forgery cold recovery",Storage);
        yield return("Avatar conversion TCP507 bag refresh replay and unknown COMMIT",TcpAndFaults);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Beast conversion NPC purchase atomic rollback replay and cold restore",CommerceIntegrationTests.BeastTicketPurchaseTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF all twenty named clone upgrade tickets retain independent conversion lists",Actual);
        yield return("Actual PVF beast conversion112 exact targets and Daphne NPC30 shop33 gold acquisition",BeastActual);
    }
    private static LocalAvatarConversionCommand Request()=>new(507,65,0);
    private static LocalSpecialAsset Avatar(LocalAccountSnapshot a)=>a.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("avatar-conversion");var c=new Catalog();
        var grant=LocalGiftSpecialRewards.Avatar(new(c.Input.Template,ImmutableDictionary<byte,ushort>.Empty.Add(2,ushort.MaxValue)),2,DateTimeOffset.UtcNow);
        var profile=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[grant]);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(c.Source.Source,3,DateTimeOffset.UtcNow)]);
        // Exercise the inventory source used by the wire vector; acquisition now prefers quick slots.
        assets=assets with {Items=assets.Items.Select(x=>x with {Slot=65}).ToImmutableArray()};
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=profile},assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
    }
    private static LocalAvatarConversionPlan Plan(QuestCinematicTests.Fixture f,Catalog c)=>LocalAvatarConversionRules.Plan(f.Account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static async Task Rules()
    {
        byte[] body=Convert.FromHexString("4100000000000041000000010000002B000000");
        var dto=LocalQuestTicketPackets.Read(body);Check.Equal((ushort)65,dto.Slot);Check.Equal(65u,dto.Action);Check.Equal(1u,dto.Argument0);Check.Equal(43u,dto.Argument1);
        Check.Bytes(Convert.FromHexString("0141000041000000"),LocalQuestTicketPackets.Accepted(dto));
        var(f,c)=await Create();var original=Avatar(f.Account);var plan=Plan(f,c);
        Check.True(LocalSpecialAssetsRules.Same(original with {Template=c.Output.Template},Avatar(f.Account with {Selected=plan.Character})));
        Check.Equal(30,original.Avatar!.Sockets.Length);
        Check.Equal(2u,plan.Assets.Items.Single().Count);LocalAvatarConversionRules.ValidatePlan(f.Account,f.Assets,plan);
        foreach(var request in new[]{Request() with {List=1},Request() with {Reserved=1},Request() with {TargetList=0},Request() with {Action=66}})
            Check.Throws<InvalidDataException>(()=>LocalAvatarConversionRules.Plan(f.Account,f.Assets,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var account=f.Account;
        foreach(var altered in new[]{original with {Attributes=original.Attributes with {Locked=true}},original with {Attributes=original.Attributes with {ExpiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+86400}},original with {Template=original.Template with {ResourceHash=new('C',64)}}})
        {
            f.Account=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {SpecialAssets=account.Selected.Gameplay.SpecialAssets with {Items=[altered]}}}};
            Check.Throws<InvalidDataException>(()=>Plan(f,c));
        }
        f.Account=account;c.Source=c.Source with {Replacements=ImmutableDictionary<uint,uint>.Empty};Check.Throws<InvalidDataException>(()=>Plan(f,c));
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();var original=Avatar(f.Account);var plan=Plan(f,c);string facts=f.Facts();var before=f.Assets;
        using(await f.Store.PrepareAvatarConversionAsync(f.Account,before,plan,default)){}Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER fail_conversion BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'conversion rollback'); END;");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.Store.PrepareAvatarConversionAsync(f.Account,before,plan,default);});}
        finally{f.Sql("DROP TRIGGER fail_conversion;");}Check.Equal(facts,f.Facts());
        var forged=plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with {Items=[Avatar(f.Account with {Selected=plan.Character}) with {Avatar=original.Avatar! with {Sockets=[1,0,0,0,0,0]}}]}}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareAvatarConversionAsync(f.Account,before,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        using(var write=await f.Store.PrepareAvatarConversionAsync(f.Account,before,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.True(LocalSpecialAssetsRules.Same(original with {Template=c.Output.Template},Avatar(f.Account)));
        Check.Throws<InvalidDataException>(()=>Plan(f,c));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"ConversionBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ConversionBoot"}?ValueTask.FromResult(new CommandEffect("ConversionBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarConversionExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("ConversionBoot"));var old=f.Assets;
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(old,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;
            Check.Equal(saved?2u:3u,f.Assets.Items.Single().Count);
            Check.Equal(saved?101u:100u,Avatar(f.Account).Template.TemplateId);
        }
    }
    private static async Task TcpAndFaults()
    {
        await UnknownCommit();var(f,c)=await Create();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarConversionExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("ConversionBoot"));
        var routes=LocalAvatarConversionModule.Routes(LocalCommunicatorModule.Routes([]),(_,input)=>{if(!c.Source.Replacements.ContainsKey(input))throw new InvalidDataException("Unlisted current input");});
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        byte[] body=Convert.FromHexString("41000000000000410000000100000000000000");
        await LocalEntryTests.Send(socket,507,body,507);
        Check.Bytes(Convert.FromHexString("0141000041000000"),(await LocalEntryTests.ReadExpected(socket,1,507,507)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,507);await LocalEntryTests.ReadExpected(socket,0,13,507);
        await LocalEntryTests.Send(socket,507,body,507);
        Check.Bytes(Convert.FromHexString("00000041000041000000"),(await LocalEntryTests.ReadExpected(socket,1,507,507)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,507);await LocalEntryTests.ReadExpected(socket,0,13,507);
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        Check.Equal(101u,Avatar(owner.Snapshot.Get<LocalAccountSnapshot>()!).Template.TemplateId);
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        uint[] ids=[490021464,490022650,490707119,490707219,490707812,490707957,490708159,490708194,490708349,490708555,490708556,490708843,490709021,490709221,490709545,490709558,490709639,490706392,490707221,490708652];
        int[] counts=[2918,2918,2726,2614,2806,2806,2806,2918,2918,2918,2918,2918,2918,2918,2918,2918,2918,224,112,224];
        var index=provider.ReadIndex("stackable",1048576);var catalog=new LocalAvatarConversionCatalog(provider);
        for(int i=0;i<ids.Length;i++)
        {
            string path=index.Entries[ids[i]],text=provider.ReadText(path,1048576);
            var source=LocalAvatarConversionCatalog.ParseSource(ids[i],text,new('A',64));Check.Equal(counts[i],source.Replacements.Count);
            uint input=i<17?405560044u:405560107u;catalog.Prepare(ids[i],input);
            Check.Equal(i<17?1690009u:405560108u,catalog.GetConversion(ids[i])!.Replacements[input]);
            Check.Equal((byte)(i<17?3:4),catalog.GetTarget(input)!.Grade);
            Check.Equal(catalog.GetTarget(input)!.Template.WornSlot,catalog.GetTarget(i<17?1690009u:405560108u)!.Template.WornSlot);
        }
        return Task.CompletedTask;
    }
}
