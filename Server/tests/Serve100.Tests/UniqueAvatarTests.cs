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

internal static class UniqueAvatarTests
{
    private sealed class Catalog(bool clone=false):ILocalUniqueAvatarCatalog
    {
        public LocalItemTemplate Source=new(490706388,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
        public LocalItemTemplate Reward=new(201,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true};
        public Dictionary<uint,LocalAvatarCompoundInput> Inputs=new uint[]{100,101,102,103}.ToDictionary(x=>x,x=>new LocalAvatarCompoundInput(
            SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,1,x),x is 100 or 103?(byte)3:(byte)2,true));
        public static LocalAvatarBoxProduct Product(LocalSpecialTemplate t)=>new(t,new byte[]{0,4,20}.ToImmutableDictionary(x=>x,_=>ushort.MaxValue)){Model=3};
        public LocalUniqueAvatarDefinition? Definition(byte job)=>new(Source,1,12,4,[5,10,5,10],[new(Reward,5,5000),new(Reward,10,5000)],
            [new(Reward,3,100),new(Reward,6,50)],[new(1,Product(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,1,300)),clone,[])]);
        public LocalAvatarCompoundInput? Input(uint id)=>Inputs.GetValueOrDefault(id);
        public bool Clone(uint id)=>clone&&Inputs.GetValueOrDefault(id)?.Grade==3;
    }
    private static LocalUniqueAvatarCommand Request(int mode=0)=>new(1787,mode,mode==1?-1:65,mode==2?0:1,mode==2?3:2,0,300,4,1);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Unique avatar native45B request10B result energy and opaque prefix vectors",Wire);
        yield return("Unique avatar upgrade inherits clone appearance sockets and dye without loosening ordinary creation",InheritedDetails);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Unique avatar three modes atomic success failure rewards energy rollback and cold recovery",Storage);
        yield return("Unique avatar inherited clone details MySQL rollback materialization and cold recovery",InheritedStorage);
        yield return("Unique avatar PVF probability bonus fifth attempt resets and forged plan rejection",Gauge);
        yield return("Unique avatar real TCP1787 ACK energy authoritative bags and replay",Tcp);
        yield return("Unique avatar unknown COMMIT before after retires owner and preserves actual saved facts",Unknown);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF unique avatar material rates failure weights two seasons eight parts permanent outputs",Actual);}
    private static byte[] Body(LocalUniqueAvatarCommand request)
    {
        var b=Enumerable.Repeat((byte)0xCD,45).ToArray();int[] fields=[request.Mode,request.Material,request.First,request.Second,request.Target,
            unchecked((int)request.Product),request.Ability,request.Season];
        for(int i=0;i<8;i++)BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(13+4*i),fields[i]);return b;
    }
    private static Task Wire()
    {
        byte[] b=new byte[45];b.AsSpan(0,13).Fill(0xAB);
        Convert.FromHexString("00000000410000000100000002000000000000002C0100000400000001000000").CopyTo(b,13);
        var dto=LocalUniqueAvatarPackets.Read(b);Check.Equal(0,dto.Mode);Check.Equal(65,dto.Material);Check.Equal(300u,dto.Product);Check.Equal(1,dto.First);
        Check.Bytes(Convert.FromHexString("01012C01000000000000"),LocalUniqueAvatarPackets.Accepted(true,300,0));
        Check.Bytes(Convert.FromHexString("01012C01000014000000"),LocalUniqueAvatarPackets.Accepted(true,300,20));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarPackets.Accepted(true,300,255));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarPackets.Accepted(false,201,0));
        Check.Bytes(Convert.FromHexString("0100C900000005000000"),LocalUniqueAvatarPackets.Accepted(false,201,5));
        Check.Bytes([4,0,0,0],LocalUniqueAvatarPackets.Gauge(4));Check.Bytes([0,0,0],LocalUniqueAvatarPackets.Rejected());
        b.AsSpan(0,13).Fill(0xFF);Check.Equal(dto,LocalUniqueAvatarPackets.Read(b));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarPackets.Read(b[..^1]));b[13]=9;Check.Throws<ProtocolException>(()=>LocalUniqueAvatarPackets.Read(b));return Task.CompletedTask;
    }
    private static Task InheritedDetails()
    {
        foreach(bool clone in new[]{false,true})foreach(int mode in new[]{0,1,2})
        {
            var catalog=new Catalog(clone);var now=DateTimeOffset.UtcNow;
            var profile=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,catalog.Inputs.Values
                .Select(x=>LocalGiftSpecialRewards.Avatar(Catalog.Product(x.Template),4,now,1234567)).ToImmutableArray());
            var sockets=new byte[30];BinaryPrimitives.WriteUInt16LittleEndian(sockets,1);
            BinaryPrimitives.WriteInt32LittleEndian(sockets.AsSpan(2),2500001);
            profile=profile with {Initialized=true,Progression=profile.Progression with {Hp=1},SpecialAssets=profile.SpecialAssets with
                {Items=profile.SpecialAssets.Items.Select(x=>x with {InstanceId=Guid.NewGuid(),Avatar=x.Avatar! with {DetailId=Guid.NewGuid()}})
                    .Select(x=>x.Template.TemplateId is 100 or 103?x with
                    {Avatar=x.Avatar! with {Sockets=sockets.ToImmutableArray(),Colors=[5,0,0,0],Option=clone?900u:0u}}:x).ToImmutableArray()}};
            var character=new LocalCharacter(1,0,"TEST",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
            var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
            var crystal=LocalGiftBoxRules.Grant(catalog.Source,30,now);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[])
                {Items=[new(Guid.NewGuid(),catalog.Source,30,0,65,crystal.Attributes,crystal.Raw119,[])]};
            var primary=profile.SpecialAssets.Items.Single(x=>x.Slot==0);
            var fresh=LocalGiftSpecialRewards.Avatar(Catalog.Product(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,1,300)),4,now,1234569);
            Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,
                [fresh with {Avatar=primary.Avatar! with {DetailId=Guid.Empty}}]));
            var plan=LocalUniqueAvatarRules.Plan(account,assets,Request(mode),catalog,now.ToUnixTimeSeconds(),0,0,1234569);
            var result=plan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==300);
            Check.True(plan.Upgraded);Check.Equal(Guid.Empty,result.InstanceId);Check.Equal(Guid.Empty,result.Avatar!.DetailId);
            Check.Equal(mode==2?0u:clone?900u:0u,result.Avatar.Option);
            Check.Bytes(mode==2?[]:sockets,result.Avatar.Sockets.ToArray());Check.Bytes(mode==2?[]:[5,0,0,0],result.Avatar.Colors.ToArray());
            Check.True(LocalSpecialAssetsRules.Same(primary,profile.SpecialAssets.Items.Single(x=>x.Slot==0)));
            LocalUniqueAvatarRules.ValidatePlan(account,assets,plan);
            var forged=result with {Avatar=result.Avatar with {Option=result.Avatar.Option+1}};
            var forgedPlan=plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with
                {Items=plan.Character.Gameplay.SpecialAssets.Items.Select(x=>x.Template.TemplateId==300?forged:x).ToImmutableArray()}}}};
            Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarRules.ValidatePlan(account,assets,forgedPlan));
            if(mode!=2)
            {
                var failed=LocalUniqueAvatarRules.Plan(account,assets,Request(mode),catalog,now.ToUnixTimeSeconds(),9999,0,1234569);
                Check.True(!failed.Upgraded);Check.True(LocalSpecialAssetsRules.Same(primary,failed.Character.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==primary.InstanceId)));
            }
        }
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create(bool clone=false)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var catalog=new Catalog(clone);var c=f.Account.Selected!;
            var profile=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,catalog.Inputs.Values.Select(x=>LocalGiftSpecialRewards.Avatar(Catalog.Product(x.Template),4,DateTimeOffset.UtcNow,1234567)).ToImmutableArray());
            var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(catalog.Source,30,DateTimeOffset.UtcNow));
            // Exercise the inventory source used by the wire vector; acquisition now prefers quick slots.
            assets=assets with {Items=assets.Items.Select(x=>x with {Slot=65}).ToImmutableArray()};
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,c with {Gameplay=profile},assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,catalog);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static LocalUniqueAvatarPlan Plan(QuestCinematicTests.Fixture f,Catalog c,LocalUniqueAvatarCommand r,int roll=0,int reward=0)
        =>LocalUniqueAvatarRules.Plan(f.Account,f.Assets,r,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),roll,reward,1234569);
    private static async Task Save(QuestCinematicTests.Fixture f,LocalUniqueAvatarPlan plan)
    {
        using var write=await f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,plan,default);
        Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(plan.Character.Gameplay,write.ProposedAccount.Selected!.Gameplay));
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task Storage()
    {
        foreach(int mode in new[]{0,1,2})foreach(bool success in new[]{false,true})
        {
            var(fSeed,c)=await Create();
            await using var f=fSeed;
            var request=Request(mode);var plan=Plan(f,c,request,success?0:9999);var before=f.Account;var assets=f.Assets;string facts=await f.ReadFactsAsync();
            Check.Throws<InvalidDataException>(()=>Plan(f,c,request with {Product=999}));Check.Throws<InvalidDataException>(()=>Plan(f,c,request with {Ability=3}));
            if(mode!=0)Check.Throws<InvalidDataException>(()=>Plan(f,c,request with {Second=request.First}));
            using(await f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,plan,default)){}Check.Equal(facts,await f.ReadFactsAsync());
            await f.ExecuteMySqlAsync("CREATE TRIGGER unique_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unique rollback'");
            try{await AvatarCompoundTests.ExpectPrepareFault(()=>f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,plan,default),"unique rollback");}
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER unique_failure");}
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            await Save(f,plan);Check.Equal(mode==1?30u:mode==2?18u:29u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==c.Source.TemplateId).Count);
            Check.Equal(mode==2||success?0:1,f.Assets.UniqueAvatarGauge);
            Check.Equal(mode==2?3:success?(mode==1?2:4):(mode==1?2:4),f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
            if(mode!=2&&!success)Check.Equal(5u==plan.Count||3u==plan.Count,true);
            else Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.Any(x=>x.Template.TemplateId==300&&x.Attributes.ExpiresAt is null));
            await f.Reconnect(Guid.NewGuid());
            await AvatarCompoundTests.AssertColdState(f);
            Check.Equal(plan.Assets.UniqueAvatarGauge,f.Assets.UniqueAvatarGauge);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var ignored=await f.AssetsStore.PrepareUniqueAvatarAsync(before,assets,plan,default);});
        }
    }
    private static async Task InheritedStorage()
    {
        var(fSeed,c)=await Create(true);await using var f=fSeed;
        // Seed legal pre-existing details only in this fixture's isolated test DB.
        var sockets=new byte[30];BinaryPrimitives.WriteUInt16LittleEndian(sockets,1);
        BinaryPrimitives.WriteInt32LittleEndian(sockets.AsSpan(2),2500001);
        await f.ExecuteMySqlAsync($"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),"
            +$"'$.SpecialAssets.Items[0].Avatar.Option',900,'$.SpecialAssets.Items[0].Avatar.Sockets',JSON_ARRAY({string.Join(",",sockets)}),"
            +$"'$.SpecialAssets.Items[0].Avatar.Colors',JSON_ARRAY(5,0,0,0)) WHERE id={f.Account.Selected!.Id}");
        await f.Reconnect(Guid.NewGuid());var primary=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Slot==0);
        Check.Equal(900u,primary.Avatar!.Option);Check.Bytes(sockets,primary.Avatar.Sockets.ToArray());
        var plan=Plan(f,c,Request());string facts=await f.ReadFactsAsync();
        using(await f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER unique_inherited_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='inherited rollback'");
        try{await AvatarCompoundTests.ExpectPrepareFault(()=>f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,plan,default),"inherited rollback");}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER unique_inherited_failure");}
        Check.Equal(facts,await f.ReadFactsAsync());await Save(f,plan);
        var saved=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==300);
        Check.True(saved.InstanceId!=Guid.Empty&&saved.InstanceId!=primary.InstanceId);
        Check.True(saved.Avatar!.DetailId!=Guid.Empty&&saved.Avatar.DetailId!=primary.Avatar.DetailId);
        Check.Equal(900u,saved.Avatar.Option);Check.Bytes(sockets,saved.Avatar.Sockets.ToArray());Check.Bytes([5,0,0,0],saved.Avatar.Colors.ToArray());
        Check.Equal(29u,f.Assets.Items.Single(x=>x.Template.TemplateId==c.Source.TemplateId).Count);
        await f.Reconnect(Guid.NewGuid());await AvatarCompoundTests.AssertColdState(f);
        Check.True(LocalSpecialAssetsRules.Same(saved,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==300)));
    }
    private static async Task Gauge()
    {
        var(fSeed,c)=await Create();
        await using var f=fSeed;
        var request=Request();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,f.Assets with {UniqueAvatarGauge=1},default);});
        var failed=Plan(f,c,request,9999);string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER unique_gauge_failure BEFORE UPDATE ON local_entry_accounts FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unique gauge rollback'");
        try{await AvatarCompoundTests.ExpectPrepareFault(()=>f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,failed,default),"unique gauge rollback");}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER unique_gauge_failure");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        for(int i=0;i<4;i++){await Save(f,Plan(f,c,request with {Sequence=(ushort)(100+i)},9999));Check.Equal(i+1,f.Assets.UniqueAvatarGauge);}
        // The bar is account-owned: selecting a newly-created character sees the same4 charges.
        ushort firstId=f.Account.Selected!.Id;
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){list.Commit();f.Account=list.Proposed;}
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"Second",new LocalEntryTests.SyntheticTemplates().Get(0)!,2,default)){create.Commit();f.Account=create.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id!=firstId)},false,default)){select.Commit();f.Account=select.Proposed;}
        Check.Equal(4,await f.AssetsStore.ReadUniqueAvatarGaugeAsync(f.Account,default));
        foreach(var stale in new[]{f.Account with {OwnerGuid=Guid.NewGuid()},f.Account with {Epoch=f.Account.Epoch+1},
            f.Account with {AssetRevision=f.Account.AssetRevision+1},f.Account with {Phase=LocalEntryPhase.Selected},
            f.Account with {Selected=f.Account.Characters.Single(x=>x.Id==firstId)},
            f.Account with {Selected=f.Account.Selected! with {Revision=f.Account.Selected.Revision+1}}})
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>f.AssetsStore.ReadUniqueAvatarGaugeAsync(stale,default));
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){list.Commit();f.Account=list.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id==firstId)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var bonus=Plan(f,c,request,999);Check.True(bonus.Upgraded);Check.Equal(0,bonus.Assets.UniqueAvatarGauge);
        var spent=Plan(f,c,request,1000);Check.True(!spent.Upgraded);Check.Equal(0,spent.Assets.UniqueAvatarGauge);
        var forged=spent with {Assets=spent.Assets with {UniqueAvatarGauge=4}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.AssetsStore.PrepareUniqueAvatarAsync(f.Account,f.Assets,forged,default);});
        await Save(f,spent);await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id==firstId)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.Equal(0,f.Assets.UniqueAvatarGauge);
        await AvatarCompoundTests.AssertColdState(f);
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"UniqueBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"UniqueBoot"}
        ?ValueTask.FromResult(new CommandEffect("UniqueBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})foreach(bool success in new[]{false,true})
        {
            var(fSeed,c)=await Create();
            await using var f=fSeed;
            var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalUniqueAvatarExecutor(store,c,new FoundationExecutor(),()=>1234569,n=>n==10000&&!success?9999:0)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("UniqueBoot"));
            Exception? observed=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active&&ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());
            await AvatarCompoundTests.AssertColdState(f);
            Check.Equal(fault==PotionTests.Fault.After?29u:30u,f.Assets.Items.Single(x=>x.Template.TemplateId==c.Source.TemplateId).Count);
            Check.Equal(fault==PotionTests.Fault.After&&!success?1:0,f.Assets.UniqueAvatarGauge);
            Check.Equal(fault==PotionTests.Fault.After&&success, f.Account.Selected!.Gameplay.SpecialAssets.Items.Any(x=>x.Template.TemplateId==300));
        }
    }
    private static async Task Tcp()
    {
        foreach(int mode in new[]{0,1,2})foreach(bool upgraded in mode==2?new[]{true}:new[]{false,true})
        foreach(int ability in upgraded?new[]{0,4,20}:new[]{4})
        {
        var(fSeed,c)=await Create();
        await using var f=fSeed;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var request=Request(mode) with {Ability=ability};
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalUniqueAvatarExecutor(f.AssetsStore,c,new FoundationExecutor(),()=>1234569,n=>n==10000&&!upgraded?9999:0)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("UniqueBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalUniqueAvatarModule.Routes((_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,1787,Body(request),1787);
        var ack=(await LocalEntryTests.ReadExpected(socket,1,1787,1787)).Body;
        Check.Equal(10,ack.Length);Check.Equal((byte)1,ack[0]);Check.Equal(upgraded?(byte)1:(byte)0,ack[1]);
        Check.Equal(upgraded?300u:201u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(2)));
        Check.Equal(upgraded?(uint)ability:mode==0?10u:3u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(6)));
        await LocalEntryTests.ReadExpected(socket,0,1929,1787);await LocalEntryTests.ReadExpected(socket,0,13,1787);
        var avatars=(await LocalEntryTests.ReadExpected(socket,0,13,1787)).Body;
        if(upgraded)
        {
            int count=BinaryPrimitives.ReadUInt16LittleEndian(avatars.AsSpan(3)),offset=5;ushort? choice=null;
            for(int i=0;i<count;i++)
            {
                if(BinaryPrimitives.ReadUInt32LittleEndian(avatars.AsSpan(offset+2))==300)
                    choice=BinaryPrimitives.ReadUInt16LittleEndian(avatars.AsSpan(offset+11));
                offset+=153;
                for(int tail=0;tail<2;tail++){int length=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(avatars.AsSpan(offset)));offset+=4+length;}
                offset+=4;
            }
            Check.Equal(avatars.Length,offset);Check.Equal((ushort?)ability,choice);
        }
        await LocalEntryTests.Send(socket,1787,Body(request),1787);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1787,1787)).Body);
        await LocalEntryTests.ReadExpected(socket,0,1929,1787);await LocalEntryTests.ReadExpected(socket,0,13,1787);await LocalEntryTests.ReadExpected(socket,0,13,1787);
        Check.Equal(mode==1?30u:mode==2?18u:29u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(x=>x.Template.TemplateId==c.Source.TemplateId).Count);
        if(upgraded)Check.Equal((ushort)ability,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==300).Attributes.Durability);
        else Check.True(!owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Any(x=>x.Template.TemplateId==300));
        }
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var carrying=new LocalPlayerMailPolicy(provider,new LocalPvfItemTemplates(provider));
        var catalog=new LocalUniqueAvatarCatalog(provider,new LocalAvatarCompoundCatalog(provider),carrying);catalog.Prepare(5,[405560044,1610013]);var d=catalog.Definition(5)!;
        foreach(var reward in d.MysticFail.Concat(d.AvatarFail))Check.True(carrying.ItemWeight(reward.Template.TemplateId)>=0);
        Check.True(carrying.ItemWeight(d.Material.TemplateId)>=0);
        catalog.Prepare(5,[405560044]);
        foreach(var reward in d.MysticFail.Concat(d.AvatarFail))Check.True(carrying.ItemWeight(reward.Template.TemplateId)>=0);
        Check.Equal(490706388u,d.Material.TemplateId);Check.Equal(1u,d.UpgradeCount);Check.Equal(12u,d.CompoundCount);Check.Equal(4,d.Gauge);
        Check.True(d.Rates.SequenceEqual(new[]{5,10,5,10}));Check.Equal(10000L,d.MysticFail.Sum(x=>(long)x.Weight));
        Check.Equal(32,d.Products.Length);Check.Equal(405560107u,d.Products.Single(x=>x.Season==1&&!x.IsClone&&x.Product.Template.WornSlot==1).Product.Template.TemplateId);
        Check.True(d.Products.All(x=>x.Product.ResourcePeriod==0&&x.Product.Template.ResourceExpiration is null));
        string multi=provider.ReadText("stackable/emblem/multi/splemblem_multiallstatusresist.stk",1048576);
        string hash=new('A',64);
        var original=LocalPvfGiftItemTemplates.Parse(2550008,false,multi,hash);
        Check.True(new GiftResourceScript(multi).Fields.Any(field=>field.Name=="avatar emblem target type"
            &&field.Value.Contains("`[D socket]`",StringComparison.Ordinal)));
        string unknown=multi.Replace("`[D socket]`","`[unknown socket]`",StringComparison.Ordinal);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(2550008,false,unknown,hash));
        string known=multi.Replace("`[D socket]`","`[A socket]`",StringComparison.Ordinal);
        var recognized=LocalPvfGiftItemTemplates.Parse(2550008,false,known,hash);
        Check.Equal(original,recognized);
        Check.Equal(2550008u,recognized.TemplateId);Check.Equal(hash,recognized.ResourceHash);
        Check.True(LocalEmblemRules.IsEmblem(recognized));
        return Task.CompletedTask;
    }
}
