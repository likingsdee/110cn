using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AvatarDyeTests
{
    private static readonly string Hash=new('A',64);
    private const string Source="[name]\n`Dye`\n[grade]\n1\n[rarity]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[dye]` 0\n[stack limit]\n1000\n[dye type]\n1\n[dye info]\n7 1000\n[/dye info]\n";
    private sealed class Catalog:ILocalAvatarDyeCatalog
    {
        public LocalAvatarDyeDefinition Dye=LocalAvatarDyeCatalog.ParseDye(7601,Source,Hash);
        public LocalAvatarDyeTarget Target=new(100,Hash,2,true);
        public LocalAvatarDyeDefinition? GetDye(uint id)=>id==7601?Dye:null;
        public LocalAvatarDyeTarget? GetTarget(uint id)=>id==100?Target:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar dye strict native color grade and target qualification preserve complete identity",Rules);
        yield return("Avatar dye indexed roots scale beyond32768 with atomic publication invalid IDs and cumulative deduplication",PreparationBudget);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Avatar dye SQLite atomic debit detail rollback replay forged plan stale owner and cold reconnect",Storage);
        yield return("Avatar dye native490 byte vector and ACK before authoritative bag projection",Wire);
        yield return("Avatar dye uncertain COMMIT stops original owner and reconnect recovers exact debit and color",UnknownCommit);
        yield return("Avatar dye real TCP490 full ACK and source target bags preserve replay and reconnect colors",Tcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual70 mall dyes and176 sources retain avatar targets alongside mixed commerce quest and rune gift dependencies",Actual);}
    private static Task PreparationBudget()
    {
        var index=Enumerable.Range(1,40000).ToDictionary(i=>(long)i,_=>"plain");index[40001]="dye";
        var catalog=LocalAvatarDyeCatalog.Parse(new Dictionary<string,string>{{"dye",Source},{"plain","[name]\n`material`\n"}},
            new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",index}});
        Check.Equal(0,catalog.Prepare(Enumerable.Range(1,40000).Select(i=>(uint)i)));
        Check.Throws<InvalidDataException>(()=>catalog.Prepare([40001,0]));
        Check.True(catalog.GetDye(40001) is null); // Invalid batches publish neither definitions nor attempted IDs.
        Check.Equal(1,catalog.Prepare([40001]));var prepared=catalog.GetDye(40001);
        Check.Equal(1,catalog.Prepare([1,40001,1,40001]));
        Check.Equal(1,catalog.Prepare(Enumerable.Range(50000,40000).Select(i=>(uint)i))); // Absent roots are not retained.
        foreach(uint invalid in new[]{0u,uint.MaxValue})Check.Throws<InvalidDataException>(()=>catalog.Prepare([invalid]));
        Check.Equal(prepared!,catalog.GetDye(40001)!);return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var catalog=new Catalog();
            var (profile,assets)=AvatarServiceTestSeed.PlanGrant(f.Account,f.Assets,catalog.Dye.Source,65);
            Check.Equal(catalog.Dye.Source.TemplateId,assets.Items.Single().Template.TemplateId);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Gameplay=profile},assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            return(f,catalog);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static LocalAvatarDyeCommand Request(ushort sequence=490)=>new(sequence,65,0);
    private static LocalAvatarDyePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Catalog c)
        =>LocalAvatarDyeRules.Plan(account,assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static LocalSpecialAsset Avatar(LocalAccountSnapshot a)=>a.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static Task Resources()
    {
        foreach(string invalid in new[]{Source+"[hp recovery]\n10\n",Source.Replace("7 1000","7 500 8 500",StringComparison.Ordinal),
            Source.Replace("7 1000","48 1000",StringComparison.Ordinal),Source.Replace("[grade]\n1\n","[grade]\n4\n",StringComparison.Ordinal),
            Source.Replace("[dye type]\n1","[dye type]\n0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalAvatarDyeCatalog.ParseDye(7601,invalid,Hash));
        foreach(byte color in new byte[]{0,1,47})Check.Equal((short)color,LocalAvatarDyeCatalog.ParseDye(7601,Source.Replace("7 1000",color+" 1000",StringComparison.Ordinal),Hash).Color);
        Check.True(LocalAvatarDyeCatalog.ParseTarget(100,"[equipment type]\n`[hat avatar]`\n[grade]\n2\n[enable dye]\n1 0\n",Hash).Enabled);
        Check.True(!LocalAvatarDyeCatalog.ParseTarget(100,"[equipment type]\n`[hat avatar]`\n[grade]\n2\n",Hash).Enabled);
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        await Resources();var c=new Catalog();var f=AvatarServiceTestSeed.Materialized(c.Dye.Source,65);var original=Avatar(f.Account);var result=Plan(f.Account,f.Assets,c);
        var changed=Avatar(f.Account with {Selected=result.Character});
        Check.True(LocalSpecialAssetsRules.Same(original with {Avatar=original.Avatar! with {Colors=[7,0,0,0]}},changed));
        Check.Equal(2u,result.Assets.Items.Single().Count);Check.Equal(f.Assets.Items.Single().InstanceId,result.Assets.Items.Single().InstanceId);
        LocalAvatarDyeRules.ValidatePlan(f.Account,f.Assets,result);
        foreach(byte dyeGrade in new byte[]{0,1,2,3})foreach(byte targetGrade in new byte[]{0,1,2,3,4})
        {
            c.Dye=c.Dye with {Grade=dyeGrade};c.Target=c.Target with {Grade=targetGrade};
            bool allowed=dyeGrade is 0 or 3||dyeGrade==1&&targetGrade is 1 or 2||dyeGrade==2&&targetGrade==3;
            if(allowed)_=Plan(f.Account,f.Assets,c);else Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
        }
        c.Dye=c.Dye with {Grade=1};c.Target=c.Target with {Grade=2,Enabled=false};Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
        c.Target=c.Target with {Enabled=true};c.Dye=c.Dye with {Color=0};Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));c.Dye=c.Dye with {Color=7};
        foreach(var bad in new[]{original with {Location=3},original with {Attributes=original.Attributes with {Locked=true}},
            original with {Avatar=original.Avatar! with {Option=1}},original with {Avatar=original.Avatar! with {Colors=[2,0,1,0]}}})
        {
            var account=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([bad])}}};
            Check.Throws<InvalidDataException>(()=>LocalAvatarDyeRules.Plan(account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        Check.Throws<InvalidDataException>(()=>LocalAvatarDyeRules.ValidatePlan(f.Account,f.Assets,result with {Assets=result.Assets with {Gold=result.Assets.Gold+1}}));
        Check.Throws<InvalidDataException>(()=>LocalAvatarDyeRules.ValidatePlan(f.Account,f.Assets,result with {Character=result.Character with {Level=99}}));
        foreach(ushort invalidSlot in new ushort[]{2,9,64,121,349})
        {
            var misplaced=f.Assets with {Items=[f.Assets.Items.Single() with {Slot=invalidSlot}]};
            Check.Throws<InvalidDataException>(()=>LocalAvatarDyeRules.Plan(f.Account,misplaced,new(491,invalidSlot,0),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var fixture=f;var before=f.Assets;var original=Avatar(f.Account);string facts=await f.ReadFactsAsync();var plan=Plan(f.Account,f.Assets,c);
        using(var discarded=await f.AssetsStore.PrepareAvatarDyeAsync(f.Account,before,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_dye BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='dye atomic rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.AssetsStore.PrepareAvatarDyeAsync(f.Account,before,plan,default);w.Commit();});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_dye");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        var executor=new LocalAvatarDyeExecutor(f.AssetsStore,c,new FoundationExecutor());var effect=await executor.ExecuteAsync(Request(),f.Context(),default);
        using(var prepared=effect.Prepared!){Check.True(prepared.Commit() is null);var outcome=(LocalAvatarDyeOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalAvatarDyeStatus.Used,outcome.Result);f.Account=outcome.Account;f.Assets=outcome.Assets!;
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAvatarDyeReplay),outcome.Replay!)}};
            var replay=await executor.ExecuteAsync(Request(),context,default);Check.Equal(LocalAvatarDyeStatus.Replay,((LocalAvatarDyeOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);}
        Check.Equal(2u,f.Assets.Items.Single().Count);var committed=Avatar(f.Account);Check.Equal(original.InstanceId,committed.InstanceId);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.AssetsStore.PrepareAvatarDyeAsync(f.Account,before,plan,default);});
        await f.Reconnect(Guid.NewGuid());Check.True(LocalSpecialAssetsRules.Same(committed,Avatar(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);
        c.Dye=c.Dye with {Color=0};plan=Plan(f.Account,f.Assets,c);
        using(var wash=await f.AssetsStore.PrepareAvatarDyeAsync(f.Account,f.Assets,plan,default)){wash.Commit();f.Account=wash.ProposedAccount;f.Assets=wash.ProposedAssets;}
        Check.True(Avatar(f.Account).Avatar!.Colors.SequenceEqual(new byte[4]));Check.Equal(1u,f.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"DyeBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"DyeBoot"}?ValueTask.FromResult(new CommandEffect("DyeBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();await using var fixture=f;var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDyeExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DyeBoot"));var old=f.Assets;
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(old,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;
            Check.Equal(saved?2u:3u,f.Assets.Items.Single().Count);
            Check.True(saved?Avatar(f.Account).Avatar!.Colors.SequenceEqual(new byte[]{7,0,0,0}):Avatar(f.Account).Avatar!.Colors.IsEmpty);
        }
    }
    private static async Task Tcp()
    {
        var(f,c)=await Create();await using var fixture=f;using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        LocalSpecialAsset? committed=null;
        for(int connection=0;connection<2;connection++)
        {
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDyeExecutor(f.AssetsStore,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DyeBoot"));
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
                new RouteRegistry(LocalAvatarDyeModule.Routes([])),new MemorySink(),NullLogger.Instance,()=>owner);
            await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            if(connection==1){Check.True(LocalSpecialAssetsRules.Same(committed!,Avatar(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);c.Dye=c.Dye with {Color=0};}
            await LocalEntryTests.Send(socket,490,[65,0,0,0],600);
            Check.Bytes(connection==0?Convert.FromHexString("0100000400000007000000"):Convert.FromHexString("0100000400000000000000"),
                (await LocalEntryTests.ReadExpected(socket,1,490,600)).Body);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,600)).Body[0]);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,13,600)).Body[0]);
            f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            committed=Avatar(f.Account);Check.Equal(connection==0?2u:1u,f.Assets.Items.Single().Count);string facts=await f.ReadFactsAsync();
            await LocalEntryTests.Send(socket,490,[65,0,0,0],600);Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,1,490,600)).Body);
            await LocalEntryTests.ReadExpected(socket,0,13,600);await LocalEntryTests.ReadExpected(socket,0,13,600);Check.Equal(facts,await f.ReadFactsAsync());
        }
    }
    private static async Task Wire()
    {
        Check.Equal(((ushort)65,(ushort)0),LocalAvatarDyePackets.Read([65,0,0,0]));
        Check.Bytes(Convert.FromHexString("0100000400000007000000"),LocalAvatarDyePackets.Accepted(0,[7,0,0,0]));Check.Bytes([0],LocalAvatarDyePackets.Rejected());
        foreach(byte[] invalid in new byte[][]{[65,0,0],[65,0,0,0,0],[65,0,224,1]})Check.Throws<ProtocolException>(()=>LocalAvatarDyePackets.Read(invalid));
        var(f,c)=await Create();await using var fixture=f;await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDyeExecutor(f.AssetsStore,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DyeBoot"));
        var handler=LocalAvatarDyeModule.Routes([]).Single().Value;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,490,490,[65,0,0,0]),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,context,default);Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,490),(0,13),(0,13)}));
        Check.Bytes(Convert.FromHexString("0100000400000007000000"),frames[0].Body);Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)1,frames[2].Body[0]);
        frames.Clear();string facts=await f.ReadFactsAsync();await handler.HandleAsync(packet,context,default);Check.Bytes([0],frames[0].Body);Check.Equal(3,frames.Count);Check.Equal(facts,await f.ReadFactsAsync());
    }

    private static readonly uint[] AllDyes=
    [
        2660674,2660675,2660676,2660677,2660678,2660679,2660680,2660681,2660682,2660683,2660684,2660685,
        2660686,2660687,2660688,2660689,2660690,2660691,2660692,2660693,2660694,2660695,2660696,2660697,
        2683186,2683187,2683188,2683189,2683190,2683191,2683192,2683193,2683194,2683195,2683196,2683197,
        2683198,2683199,2683200,2683201,2683202,2683203,2683204,2683205,2683206,2683207,2683208,2683209,
        2683210,2683211,2683212,2683213,2683214,2683215,2683216,2683217,2683218,2683219,2683220,2683221,
        10000192,10000193,10000194,10000195,10000196,10000197,10000198,10000199,10000200,10000201,10000202,10000203,
        10000637,10000638,10000639,10000640,10000641,10000642,10000643,10000644,10000652,10000653,10093895,10093896,
        10093897,10093898,10093899,10093900,10093901,10093902,10093903,10093904,10093905,10093906,10093907,10093908,
        10093909,10093910,10093911,10093912,10093913,10093914,10093915,10093916,10093917,10093918,490704668,490704669,
        490704670,490704671,490704672,490704673,490704674,490704675,490704676,490704677,490704678,490704679,490704680,490704681,
        490704682,490704683,490704684,490704685,490704686,490704687,490704688,490704689,490704690,490704691,490704692,490704693,
        490704694,490704695,490704696,490704697,490704698,490704699,490704700,490704701,490704702,490704703,490704704,490704705,
        490704706,490704707,490704708,490704709,490704710,490704711,490704712,490704713,490704714,490704715,490704716,490704717,
        490704718,490704719,490704720,490704721,490704722,490704723,490704724,490704725,490704726,490704727,490704728,490704729,
        490704730,490704731,490704732,490704733,490704734,490704735,490704736,490704737
    ];
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var texts=new CommerceResourceTexts(provider);var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();var avatars=new LocalCashAvatarCatalog(provider);avatars.Prepare();
        var quests=new LocalQuestCatalog(provider);quests.Prepare();
        commerce.PrepareGiftBoxes(quests.RewardTemplateIds.Concat(commerce.TemplateIds));
        Check.Equal(LocalSpecialItemKind.RuneTotem,commerce.FindGmSpecialItem(100400002)!.Template.Kind);
        string block=CommerceResourceTexts.Block(texts.Text("etc/(r)cerashop.etc"),"avatar dye");
        var rows=System.Text.RegularExpressions.Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)");
        Check.Equal(70,rows.Count);var roots=rows.Select(m=>uint.Parse(m.Groups[2].Value)).Concat(avatars.TemplateIds).Concat(commerce.TemplateIds).ToArray();commerce.PrepareDyes(roots);
        Check.True(commerce.AvatarDyes.GetTarget(100400002) is null);
        foreach(System.Text.RegularExpressions.Match row in rows)
        {
            uint sku=uint.Parse(row.Groups[1].Value),id=uint.Parse(row.Groups[2].Value);var offer=commerce.ResolveCash(new LocalCharacter(1,0,"Dye",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),sku);
            Check.True(offer is not null);Check.Equal(id,offer!.TemplateId);Check.Equal(uint.Parse(row.Groups[6].Value),offer.Cera);Check.Equal(1u,offer.Count);
            var source=commerce.AvatarDyes.GetDye(id);Check.True(source is not null);Check.True(source!.Color is >=0 and <=47);Check.True(source.Grade is >=1 and <=3);
        }
        Check.True(avatars.TemplateIds.All(id=>commerce.AvatarDyes.GetTarget(id) is not null));
        commerce.PrepareDyes(AllDyes);
        foreach(uint id in AllDyes)
        {
            var dye=commerce.AvatarDyes.GetDye(id);Check.True(dye is not null,"Expected registered dye family source: "+id);
            Check.True(dye!.Color is >=0 and <=47);Check.True(dye.Grade<=3);Check.Equal(id,dye.Source.TemplateId);
        }
        Check.Equal((byte)0,commerce.AvatarDyes.GetDye(2683203)!.Grade);return Task.CompletedTask;
    }
}
