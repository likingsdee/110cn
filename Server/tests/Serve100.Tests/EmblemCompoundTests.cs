using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class EmblemCompoundTests
{
    private sealed class Catalog:ILocalEmblemCompoundCatalog
    {
        public LocalItemTemplate Input=new(2500026,LocalItemKind.Stackable,289,360,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
        public LocalItemTemplate Output=new(2550037,LocalItemKind.Stackable,289,360,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true};
        public LocalEmblemCompoundSource? Source(uint id)=>id==Input.TemplateId?new(Input,2):null;
        public LocalEmblemCompoundDefinition? Recipe(int grade,int count)=>grade!=2||count is <2 or >5?null:
            new(100,ImmutableDictionary<uint,LocalEmblemCompoundNode>.Empty.Add(100,new(null,[new(1,[new(1,new(Output.TemplateId,1,Output))])])).Add(Output.TemplateId,new(Output,[])));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem compound independent request reply vectors and aggregate source guards",Rules);
        yield return("Emblem compound local minimum grade policy uses explicit count roots and complete weighted bundles",MixedRules);
        yield return("Emblem compound timed results preserve the earliest input or resource deadline and bonus materials",TimedRewards);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Emblem compound MySQL writer revalidation rollback commit and cold restoration",Storage);
        yield return("Emblem compound real TCP native ACK authoritative inventory and semantic replay",()=>Tcp(false));
        yield return("Emblem compound real TCP reward in high emblem slot345 retains connection and committed result",()=>Tcp(true));
        yield return("Emblem compound uncertain COMMIT before and after retires owner and restores actual assets",UnknownCommit);
        yield return("Emblem compound mixed grade MySQL atomic bundles rollback cold restore and owner replay",MixedStorage);
        yield return("Emblem compound mixed grade unknown COMMIT preserves original cause and restores all inputs and bundle",MixedUnknownCommit);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual emblem compound same and mixed grade inputs preserve minimum grade PVF roots and fragment bundles",Actual);}
    private static LocalEmblemCompoundCommand Request(int count=5)=>new(256,Enumerable.Repeat(new LocalEmblemCompoundInput(289,2500026),count).ToImmutableArray());
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(bool high=false)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();var c=new Catalog();
        try
        {
            var grants=new List<LocalAssetGrant>{LocalGiftBoxRules.Grant(c.Input,8,DateTimeOffset.UtcNow)};
            if(high)grants.AddRange(Enumerable.Range(0,55).Select(i=>LocalGiftBoxRules.Grant(c.Input with {TemplateId=checked((uint)(2600000+i))},1,DateTimeOffset.UtcNow)));
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new());
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static LocalEmblemCompoundPlan Plan(QuestCinematicTests.Fixture f,Catalog c,LocalEmblemCompoundCommand? request=null)=>
        LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request??Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123);
    private static Task Rules()
    {
        var rows=LocalEmblemCompoundPackets.Read(Convert.FromHexString("05BA2526002101BA2526002101BA2526002101BA2526002101BA2526002101"));
        Check.Equal(5,rows.Length);Check.True(rows.All(r=>r.Slot==289&&r.Template==2500026));
        Check.Bytes(Convert.FromHexString("010115E9260001000000"),LocalEmblemCompoundPackets.Accepted([(2550037,1)]));
        foreach(var body in new byte[][]{[],[1],Convert.FromHexString("02BA2526002101"),Convert.FromHexString("02000000002101000000002101")})
            Check.Throws<ProtocolException>(()=>LocalEmblemCompoundPackets.Read(body));
        var c=new Catalog();var now=DateTimeOffset.UtcNow;long time=now.ToUnixTimeSeconds();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var selected=new LocalCharacter(1,0,"Cinema",0,22,1,2,template.Stats,39,0,2000,240,5,0,template.SourceHash)
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[selected],selected);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,[]){Coin=LocalEntryRules.InitialRevivalCoins};
        var pending=LocalAssetMutations.PlanChange(account,empty,[],[LocalGiftBoxRules.Grant(c.Input,8,now)],new());
        var assets=LocalItemRules.WithItems(pending,pending.Items.Select(item=>item with {InstanceId=Guid.NewGuid()}));
        selected=selected with {Revision=assets.Revision};account=account with {Selected=selected,Characters=[selected]};
        LocalEmblemCompoundPlan PlanRule(LocalEmblemCompoundCommand? request=null)=>
            LocalEmblemCompoundRules.Plan(account,assets,request??Request(),c,time,123);
        var plan=PlanRule();Check.Equal(3u,plan.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        Check.Equal(1u,plan.Assets.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId).Count);Check.Equal(assets.Gold,plan.Assets.Gold);
        Check.True(LocalEmblemCompoundRules.SameRequest(Request(),Request()));
        Check.Throws<InvalidDataException>(()=>PlanRule(Request(1)));
        Check.Throws<InvalidDataException>(()=>PlanRule(new(256,[new(289,123),new(289,123)])));
        var source=assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId);
        var shortBag=LocalItemRules.WithItems(assets,[source with {Count=4}]);
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.Plan(account,shortBag,Request(),c,time,123));
        var locked=LocalItemRules.WithItems(assets,[source with {Attributes=source.Attributes with {Locked=true}}]);
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.Plan(account,locked,Request(),c,time,123));
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.ValidatePlan(account,assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}}));
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.ValidatePlan(account,assets,plan with {Rewards=[new(2550037,2)]}));
        c.Output=c.Input;var same=PlanRule();Check.Equal(4u,same.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        Check.Bytes(Convert.FromHexString("0101BA25260001000000"),LocalEmblemCompoundPackets.Accepted(same.Rewards.Select(r=>(r.Template,r.Count))));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var cleanup=f;string before=await f.ReadFactsAsync();var plan=Plan(f,c);
        var store=f.AssetsStore;
        using(var abandoned=await store.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(before,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await store.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},default);});
        Check.Equal(before,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        using(var write=await store.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var reward=f.Assets.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId);Check.True(reward.InstanceId!=Guid.Empty);
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(3u,saved.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        Check.True(LocalItemRules.Same(reward,saved.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId)));
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"CompoundBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"CompoundBoot"}
        ?ValueTask.FromResult(new CommandEffect("CompoundBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static async Task Tcp(bool high)
    {
        var(f,c)=await Create(high);await using var cleanup=f;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(f.AssetsStore,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalEmblemCompoundModule.Routes(_=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] request=Convert.FromHexString("05BA2526002101BA2526002101BA2526002101BA2526002101BA2526002101");
        await LocalEntryTests.Send(socket,256,request,256);Check.Bytes(Convert.FromHexString("010115E9260001000000"),(await LocalEntryTests.ReadExpected(socket,1,256,256)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,256);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        if(high)Check.Equal((ushort)345,committed.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId).Slot);
        await LocalEntryTests.Send(socket,256,request,256);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,256,256)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,256);Check.Equal(3u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalEmblemCompoundCatalog(resources,new LocalPlayerMailPolicy(resources,new LocalPvfItemTemplates(resources)));catalog.Prepare([2500026,2540089,10094958]);
        Check.Equal(2,catalog.Source(2500026)!.Grade);Check.Equal(4,catalog.Source(2540089)!.Grade);Check.Equal(4,catalog.Source(10094958)!.Grade);
        foreach(var pair in new[]{(2,5),(4,2)})
        {
            var recipe=catalog.Recipe(pair.Item1,pair.Item2)!;Check.True(recipe.Root!=0);Check.True(recipe.Nodes.Count>1);
            Check.True(recipe.Nodes.Values.Where(n=>n.Leaf is not null).All(n=>LocalEmblemRules.IsEmblem(n.Leaf!)||n.Leaf!.TemplateId==490706607));
        }
        Check.True(catalog.Recipe(4,5) is null);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],new uint[]{2500026,2540089,10094958}
            .Select(id=>LocalGiftBoxRules.Grant(catalog.Source(id)!.Template,8,DateTimeOffset.UtcNow)).ToImmutableArray(),new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalEmblemCompoundInput Row(uint id)=>new(f.Assets.Items.Single(i=>i.Template.TemplateId==id).Slot,id);
        bool fragments=false;long time=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // The local policy selects these existing CN roots. It does not derive new weights from the UI hint table.
        foreach(var (count,root) in new (int,uint)[]{(2,490701282),(3,490701283),(4,490701284),(5,490701285)})
        {
            Check.Equal(root,catalog.Recipe(2,count)!.Root);
            var mixed=new LocalEmblemCompoundCommand(259,[.. Enumerable.Repeat(Row(2540089),count-1),Row(2500026)]);
            var same=new LocalEmblemCompoundCommand(259,Enumerable.Repeat(Row(2500026),count).ToImmutableArray());
            foreach(int seed in new[]{0,1,2,7,123,int.MaxValue-1})
            {
                var expected=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,same,catalog,time,seed);
                var actual=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,mixed,catalog,time,seed);
                Check.True(expected.Rewards.SequenceEqual(actual.Rewards));LocalEmblemCompoundRules.ValidatePlan(f.Account,f.Assets,actual);
            }
        }
        foreach(var request in new[]{new LocalEmblemCompoundCommand(257,Enumerable.Repeat(Row(2500026),5).ToImmutableArray()),new(258,[Row(2540089),Row(10094958)])})
        {
            for(int seed=0;seed<16;seed++)
            {
                var plan=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request,catalog,time,seed);
                LocalEmblemCompoundRules.ValidatePlan(f.Account,f.Assets,plan);Check.True(plan.Rewards.Length>0);
                fragments|=plan.Rewards.Any(r=>r.Template==490706607);
            }
            var saved=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request,catalog,time,123);
            using var write=await f.AssetsStore.PrepareEmblemCompoundAsync(f.Account,f.Assets,saved,default);write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.True(fragments,"Same-grade CHN rewards retain the configured emblem fragments");
        var mixedPlan=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,new(260,[Row(2540089),Row(2500026)]),catalog,time,123);
        using(var write=await f.AssetsStore.PrepareEmblemCompoundAsync(f.Account,f.Assets,mixedPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(6u,f.Assets.Items.Single(i=>i.Template.TemplateId==2540089).Count);
    }
    private sealed class FaultStore(ILocalAssetsStore actual,bool after):ILocalAssetsStore
    {
        public int Calls,Disposals;public IOException Cause {get;}=new("Synthetic uncertain emblem COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
            =>new Write(this,await actual.PrepareEmblemCompoundAsync(expected,before,plan,token),after);
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,bool after):IPreparedLocalAssetsWrite
        {
            private bool disposed;public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(after)actual.Commit();throw owner.Cause;}
            public void Dispose(){if(disposed)return;disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var(f,c)=await Create();await using var cleanup=f;var store=new FaultStore(f.AssetsStore,after);
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));var before=f.Assets;
            Exception? observed=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadAssetsAsync(f.Account,default);
            var original=before.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId);
            Check.True(LocalItemRules.Same(original with {Count=after?3u:8u},saved.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId)));
            Check.Equal(after?1:0,saved.Items.Count(i=>i.Template.TemplateId==c.Output.TemplateId));
        }
    }
}
