using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Host;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;

namespace Serve100.Tests;

internal static class AvatarCompoundTests
{
    private static readonly string Hash=new('A',64);
    private sealed class Catalog:ILocalAvatarCompoundCatalog
    {
        public LocalItemTemplate Ordinary=new(21,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Master=new(490704046,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Gold=new(899,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate RareClone=new(490709241,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Diamond=new(10007495,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Memory=new(2683630,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public Dictionary<uint,LocalAvatarCompoundInput> Inputs=new()
        {
            [100]=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:100),2,true),
            [101]=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:101),2,true)
        };
        public static LocalAvatarBoxProduct Product(uint id)=>new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:id),ImmutableDictionary<byte,ushort>.Empty.Add(4,ushort.MaxValue)){Model=3};
        public LocalAvatarCompoundPool Definition=new(950,325,[Product(200),Product(201),Product(202)],[300,500,200],[Product(300)]);
        public LocalItemTemplate? Source(uint id)=>id==21?Ordinary:id==899?Gold:id==490709241?RareClone:id==10007495?Diamond:id==2683630?Memory:id==490704046?Master:null;
        public LocalAvatarCompoundInput? Input(uint id)=>Inputs.GetValueOrDefault(id);
        public LocalAvatarCompoundPool? Pool(byte job,ushort part)=>job==0&&part==0?Definition:null;
        public LocalAvatarCompoundPool? Pool(byte job,ushort part,uint source)=>source==2683630&&job==0&&part==0
            ?new(900,250,Enumerable.Range(210,6).Select(x=>Product((uint)x)).ToImmutableArray(),[50,50,50,50,400,400],[Product(300)]){Memory=true}:Pool(job,part);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar compound PVF rates and official normal golden master nine probability rows",Probabilities);
        yield return("Avatar compound native99 independent22B and conditional avatar detail blocks ACK vectors",Wire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Avatar compound golden rare clone native diamond and excluded source rejection atomic SQLite commit and reconnect",GoldenAndClone);
        yield return("Avatar compound two permanent inputs atomic source debit new details and rejected forged plan",Rules);
        yield return("Avatar compound SQLite rollback executor replay stale owner and cold reconnect",Storage);
        yield return("Avatar compound uncertain COMMIT retires owner and recovers exact saved result",UnknownCommit);
        yield return("Avatar compound real TCP99 ACK before authoritative bags and replay rejection",()=>Tcp());
        yield return("Avatar compound rare clone source real TCP99 ACK bags and replay rejection",()=>Tcp(true));
        yield return("Avatar compound native diamond10007495 real TCP99 debit bags and replay rejection",()=>Tcp(diamond:true));
        yield return("Avatar compound memory source dedicated weighted pool boundaries and atomic saved result",Memory);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF avatar compound sixteen job catalogs eight parts and tested source inputs",Actual);
        yield return("Actual PVF avatar compound indexed source families and optional source absence",ActualSources);
    }
    private static Task ActualSources()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var index=provider.ReadIndex("stackable",1024*1024);
        var catalog=new LocalAvatarCompoundCatalog(provider);catalog.Prepare(5,[]);
        foreach(uint id in new uint[]{21,899,490704046})
        {
            Check.True(index.Entries.ContainsKey(id),"Required compound source is absent: "+id);
            Check.True(catalog.Source(id) is not null,"Indexed compound source was not prepared: "+id);
            Check.Equal((byte?)(id==21?0:id==899?1:5),((ILocalAvatarCompoundCatalog)catalog).SourceKind(id));
        }
        foreach(uint id in new uint[]{490709241,10007495})
        {
            // Prepare explicitly permits these two optional families to be absent.
            // Absence proves rejection, not real-resource support for that family.
            if(!index.Entries.TryGetValue(id,out string? path))
            {
                Check.True(catalog.Source(id) is null,"Missing optional source must remain unavailable: "+id);
                continue;
            }
            Check.True(catalog.Source(id) is not null,"Indexed optional source was not prepared: "+id);
            Check.Equal((byte?)5,((ILocalAvatarCompoundCatalog)catalog).SourceKind(id));
            Check.True(provider.ReadText(path,1024*1024).Contains("`[bind cube]` 5"));
        }
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAvatarCompoundCatalog(provider);
        for(byte job=0;job<16;job++)
        {
            catalog.Prepare(job,job==5?new uint[]{405550239,405550237}:[]);
            for(ushort part=0;part<8;part++)
            {
                var pool=catalog.Pool(job,part);Check.True(pool is not null);Check.Equal(3,pool!.Rare.Length);
                Check.True(pool.Ordinary.Length>0);Check.Equal(16000,LocalAvatarCompoundRules.Rates(pool,0,2).Sum());Check.Equal(18000,LocalAvatarCompoundRules.Rates(pool,1,2).Sum());Check.Equal(25000,LocalAvatarCompoundRules.Rates(pool,5,2).Sum());
            }
        }
        Check.True(catalog.Input(405550239) is {Allowed:true,Grade:2});Check.True(catalog.Input(405550237) is {Allowed:true,Grade:2});return Task.CompletedTask;
    }
    private static LocalAvatarCompoundCommand Request(byte kind=0)=>new(99,65,0,100,1,101,300,4,0,kind);
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create(byte kind=0)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var catalog=new Catalog();var c=f.Account.Selected!;
            var profile=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,[LocalGiftSpecialRewards.Avatar(Catalog.Product(100),4,DateTimeOffset.UtcNow,1234567),
                LocalGiftSpecialRewards.Avatar(Catalog.Product(101),4,DateTimeOffset.UtcNow,1234568)]);
            var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(kind==0?catalog.Ordinary:kind==1?catalog.Gold:kind==3?catalog.RareClone:kind==4?catalog.Memory:kind==6?catalog.Diamond:catalog.Master,3,DateTimeOffset.UtcNow));
            // Exercise the inventory source used by the wire vector; acquisition now prefers quick slots.
            assets=assets with {Items=assets.Items.Select(x=>x with {Slot=65}).ToImmutableArray()};
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,c with {Gameplay=profile},assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,catalog);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static LocalAvatarCompoundPlan Plan(QuestCinematicTests.Fixture f,Catalog c,int roll=99999,byte kind=0)
        =>LocalAvatarCompoundRules.Plan(f.Account,f.Assets,Request(kind),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),roll,0,1234569,1234570);
    internal static async Task ExpectPrepareFault(Func<ValueTask<IPreparedLocalAssetsWrite>> prepare,string message)
    {
        try{using var unexpected=await prepare();}
        catch(LocalEntryPersistenceException error)
        {
            Check.Equal("AssetsPrepare",error.Phase);
            Check.True(error.InnerException is MySqlException {Number:1644,SqlState:"45000"} fault&&fault.Message==message);
            return;
        }
        throw new InvalidOperationException("Expected the MySQL trigger to reject the prepared avatar write.");
    }
    internal static async Task AssertColdState(QuestCinematicTests.Fixture f)
    {
        var cold=await f.ColdMySqlStoreAsync();
        var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(f.Account.Selected!.Revision,account.Selected!.Revision);
        Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,account.Selected.Gameplay.SpecialAssets));
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(account,default)));
    }
    private static Task Probabilities()
    {
        var pool=new Catalog().Definition;
        int[][] normal=[[2850,4750,1900],[3825,6375,2550],[4800,8000,3200]];
        int[][] master=[[5650,8750,4100],[6625,10375,4750],[7600,12000,5400]];
        int[][] golden=[[3450,5750,2300],[4425,7375,2950],[5400,9000,3600]];
        for(int i=0;i<3;i++)
        {Check.True(LocalAvatarCompoundRules.Rates(pool,0,i).SequenceEqual(normal[i]));Check.True(LocalAvatarCompoundRules.Rates(pool,1,i).SequenceEqual(golden[i]));Check.True(LocalAvatarCompoundRules.Rates(pool,5,i).SequenceEqual(master[i]));}
        Check.True(LocalAvatarCompoundRules.Rates(pool with {BaseRate=1000,AdvancedRate=400},1,2).SequenceEqual(new[]{6000,10000,4000}));
        Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.Rates(pool with {BaseRate=10000},5,0));return Task.CompletedTask;
    }
    private static async Task GoldenAndClone()
    {
        foreach(byte fixtureKind in new byte[]{1,3,6})
        {
            var(fSeed,c)=await Create(fixtureKind);
            await using var f=fSeed;
            byte kind=fixtureKind==1?(byte)1:(byte)5;
            var before=await f.ReadFactsAsync();var request=Request(kind);
            Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.Plan(f.Account,f.Assets,request with {Kind=0},c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),0,0,1234569,1234570));
            Check.Equal(before,await f.ReadFactsAsync());
            var plan=LocalAvatarCompoundRules.Plan(f.Account,f.Assets,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),fixtureKind==1?17999:24999,0,1234569,1234570);
            using(var write=await f.AssetsStore.PrepareAvatarCompoundAsync(f.Account,f.Assets,plan,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());
            await AssertColdState(f);
            Check.Equal(2u,f.Assets.Items.Single().Count);Check.Equal(2,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
            Check.True(f.Account.Selected.Gameplay.SpecialAssets.Items.All(x=>x.InstanceId!=Guid.Empty));
        }
        var(frozenSeed,catalog)=await Create(1);
        await using var frozen=frozenSeed;
        string facts=await frozen.ReadFactsAsync();
        var excluded=frozen.Assets with {Items=frozen.Assets.Items.Select(x=>x with {Template=x.Template with {TemplateId=77777}}).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.Plan(frozen.Account,excluded,Request(5),catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),0,0,1234569,1234570));
        Check.Equal(facts,await frozen.ReadFactsAsync());
    }
    private static Task Wire()
    {
        // Independent synthetic DTO values; player captures remain outside Git.
        var captured=Convert.FromHexString("41000000640000000100650000002C01000004000005");
        var request=LocalAvatarCompoundPackets.Read(captured);
        Check.Equal((ushort)65,request.Source);Check.Equal((ushort)0,request.First);Check.Equal((ushort)1,request.Second);
        Check.Equal(100u,request.FirstTemplate);Check.Equal(101u,request.SecondTemplate);Check.Equal(300u,request.Product);Check.Equal((ushort)4,request.Ability);Check.Equal((byte)5,request.Kind);
        Check.Bytes(Convert.FromHexString("010300410001000000010000010000000101000100000000002C0100000000000004000000000000000000FFFF00000000000000000000"),
            LocalAvatarCompoundPackets.Accepted(request,[new(0,300,0,4)]));
        // Independent native-consumer walk: after scalar fields, nonzero template
        // reads socket/color RawBlocks BEFORE the next tuple. This caught the
        // previous 47B reply: its FFFF sentinel was misread as a huge block length.
        static void NativeRead(byte[] body,int expectedRows)
        {
            using var stream=new MemoryStream(body);using var reader=new BinaryReader(stream);
            Check.Equal((byte)1,reader.ReadByte());int debits=reader.ReadByte();stream.Position+=debits*7;
            int rows=0;
            for(int i=0;i<2;i++)
            {
                reader.ReadUInt16();uint template=reader.ReadUInt32();Check.Equal(0,reader.ReadInt32());reader.ReadUInt16();
                if(template==0)continue;rows++;
                foreach(int maximum in new[]{30,4})
                {uint count=reader.ReadUInt32();Check.True(count<=maximum&&count<=stream.Length-stream.Position);Check.Equal((int)count,reader.ReadBytes((int)count).Length);}
            }
            Check.Equal(expectedRows,rows);Check.Equal(stream.Length,stream.Position);
        }
        NativeRead(LocalAvatarCompoundPackets.Accepted(request,[new(0,300,0,4)]),1);
        Check.Throws<InvalidOperationException>(()=>NativeRead(Convert.FromHexString("010300410001000000010000010000000101000100000000002C01000087D612000400FFFF00000000000000000000"),1));
        NativeRead(LocalAvatarCompoundPackets.Accepted(request,[new(0,300,0,4,[1,0,255,255,255,255],[7,0,0,0]),new(1,200,0,4)]),2);
        Check.Bytes([0,0,0],LocalAvatarCompoundPackets.Rejected());
        foreach(byte[] bad in new[]{captured[..^1],captured.Concat(new byte[]{0}).ToArray()})Check.Throws<ProtocolException>(()=>LocalAvatarCompoundPackets.Read(bad));
        return Task.CompletedTask;
    }
    private static async Task Memory()
    {
        var(fSeed,c)=await Create(4);
        await using var f=fSeed;
        var pool=c.Pool(0,0,2683630)!;
        Check.True(LocalAvatarCompoundRules.Rates(pool,0,2).SequenceEqual(new[]{700,700,700,700,5600,5600}));
        Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.Rates(pool,5,2));
        Check.Equal(210u,Plan(f,c,0).Character.Gameplay.SpecialAssets.Items.Last().Template.TemplateId);
        Check.Equal(1,Plan(f,c,14000).Character.Gameplay.SpecialAssets.Items.Length);
        var plan=Plan(f,c,13999);Check.Equal(215u,plan.Character.Gameplay.SpecialAssets.Items.Last().Template.TemplateId);
        using(var write=await f.AssetsStore.PrepareAvatarCompoundAsync(f.Account,f.Assets,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        await AssertColdState(f);
        Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.Any(x=>x.Template.TemplateId==215));
    }
    private static async Task Rules()
    {
        var(fSeed,c)=await Create();
        await using var f=fSeed;
        var before=f.Account.Selected!.Gameplay.SpecialAssets.Items;
        var plan=Plan(f,c);Check.Equal(1,plan.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(300u,plan.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
        Check.Equal(2u,plan.Assets.Items.Single().Count);Check.True(plan.Character.Gameplay.SpecialAssets.Items.All(x=>x.InstanceId==Guid.Empty));
        LocalAvatarCompoundRules.ValidatePlan(f.Account,f.Assets,plan);
        foreach(var bad in new[]{Request() with {First=1},Request() with {Product=999},Request() with {Ability=3},Request() with {Kind=5}})
            Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.Plan(f.Account,f.Assets,bad,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),0,0,1,2));
        c.Inputs[100]=c.Inputs[100] with {Allowed=false};Check.Throws<InvalidDataException>(()=>Plan(f,c));c.Inputs[100]=c.Inputs[100] with {Allowed=true};
        foreach(int boundary in new[]{0,4799,4800,12799,12800,15999,16000,99999})
        {
            var result=Plan(f,c,boundary);Check.Equal(boundary<16000?2:1,result.Character.Gameplay.SpecialAssets.Items.Length);
            if(boundary<16000)Check.Equal(boundary<4800?200u:boundary<12800?201u:202u,result.Character.Gameplay.SpecialAssets.Items.Last().Template.TemplateId);
        }
        var locked=before[0] with {Attributes=before[0].Attributes with {Locked=true}};
        var account=f.Account with {Selected=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=new([locked,before[1]])}}};
        Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.Plan(account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),0,0,1,2));
        Check.Throws<InvalidDataException>(()=>LocalAvatarCompoundRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}}));
        var(gSeed,d)=await Create(5);
        await using var g=gSeed;
        Check.Equal(2,Plan(g,d,24999,5).Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(1,Plan(g,d,25000,5).Character.Gameplay.SpecialAssets.Items.Length);
    }
    private static async Task Storage()
    {
        var(fSeed,c)=await Create();
        await using var f=fSeed;
        string facts=await f.ReadFactsAsync();var plan=Plan(f,c,0);var initialAccount=f.Account;var initialAssets=f.Assets;
        using(var abandoned=await f.AssetsStore.PrepareAvatarCompoundAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_compound BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='compound rollback';
            END IF; END
            """);
        try
        {
            await ExpectPrepareFault(()=>f.AssetsStore.PrepareAvatarCompoundAsync(f.Account,f.Assets,plan,default),"compound rollback");
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_compound");}
        var executor=new LocalAvatarCompoundExecutor(f.AssetsStore,c,new FoundationExecutor(),()=>0,()=>1234569);
        var effect=await executor.ExecuteAsync(Request(),f.Context(),default);using var prepared=effect.Prepared;
        Check.True(prepared is not null,"Compound should prepare: "+((LocalAvatarCompoundOutcome?)effect.Outcome)?.Reason);
        Check.True(prepared!.Commit() is null);var result=(LocalAvatarCompoundOutcome)prepared.Success.Outcome!;
        Check.Equal(LocalAvatarCompoundStatus.Used,result.Result);Check.Equal(2,result.Products.Length);Check.Equal(2u,result.Assets!.Items.Single().Count);
        Check.True(result.Products.All(x=>x.InstanceId!=Guid.Empty&&x.Avatar!.DetailId!=Guid.Empty));
        f.Account=result.Account;f.Assets=result.Assets;string committed=await f.ReadFactsAsync();
        var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAvatarCompoundReplay),result.Replay!)}};
        var replay=await executor.ExecuteAsync(Request(),context,default);Check.Equal(LocalAvatarCompoundStatus.Replay,((LocalAvatarCompoundOutcome)replay.Outcome!).Result);Check.Equal(committed,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());
        await AssertColdState(f);
        Check.Equal(2u,f.Assets.Items.Single().Count);Check.True(LocalSpecialAssetsRules.SameState(result.Account.Selected!.Gameplay.SpecialAssets,f.Account.Selected!.Gameplay.SpecialAssets));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.AssetsStore.PrepareAvatarCompoundAsync(initialAccount,initialAssets,plan,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"CompoundBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CompoundBoot"}?ValueTask.FromResult(new CommandEffect("CompoundBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(fSeed,c)=await Create();
            await using var f=fSeed;
            var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarCompoundExecutor(store,c,new FoundationExecutor(),()=>0,()=>1234569)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());
            await AssertColdState(f);
            Check.Equal(fault==PotionTests.Fault.After?2u:3u,f.Assets.Items.Single().Count);
            Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.Select(x=>x.Template.TemplateId).Order()
                .SequenceEqual(fault==PotionTests.Fault.After?new uint[]{200,300}:new uint[]{100,101}));
        }
    }
    private static async Task Tcp(bool rareClone=false,bool diamond=false)
    {
        var(fSeed,c)=await Create(diamond?(byte)6:rareClone?(byte)3:(byte)0);
        await using var f=fSeed;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarCompoundExecutor(f.AssetsStore,c,new FoundationExecutor(),()=>99999,()=>1234569)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalAvatarCompoundModule.Routes((_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] request=Convert.FromHexString("41000000640000000100650000002C01000004000000");
        if(rareClone||diamond)request[^1]=5;
        await LocalEntryTests.Send(socket,99,request,99);
        byte[] ack=(await LocalEntryTests.ReadExpected(socket,1,99,99)).Body;Check.Equal(55,ack.Length);Check.Equal((byte)1,ack[0]);
        Check.Equal(0,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(29)));
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,99)).Body[0]);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,13,99)).Body[0]);
        string committed=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,99,request,99);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,99,99)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,99);await LocalEntryTests.ReadExpected(socket,0,13,99);Check.Equal(committed,await f.ReadFactsAsync());
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(2u,f.Assets.Items.Single().Count);Check.Equal(300u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
    }
}
