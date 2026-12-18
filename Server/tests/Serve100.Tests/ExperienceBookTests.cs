using MySqlConnector;
using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;

internal static class ExperienceBookTests
{
    internal static readonly uint[] Ids=[1034,1035,1036,1037,1231,1232];
    internal static readonly uint[] Amounts=[100,1000,10000,100000,1000000,10000000];
    internal static string Text=>"[name]\n`Synthetic native book`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[trade]`\n[stack limit]\n1000\n[stackable type]\n`[etc]` 1\n[price]\n10\n";
    internal sealed class Catalog:ILocalExperienceItemCatalog,ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>Ids.Contains(id)?LocalPvfGiftItemTemplates.Parse(id,false,Text,new('A',64)):null;
        public LocalExperienceItemDefinition? GetExperienceItem(uint id)=>Get(id) is {} t?LocalExperienceBookResources.Parse(t,Text):null;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Native books30 actual slot3 TCP rollback ACK absolute progression replay and cold recovery",CommerceIntegrationTests.ExperienceBookTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native books30 independent slot ACK vectors and closed six-source resource grammar",Resources);
        yield return("Native books all six awards one debit level100 guard replay and cold restoration",Lifecycle);
        yield return("Native books unknown COMMIT stops owner and recovers actual growth and quantity",Unknown);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Native books actual six PVF acquisition direct preparation and post-start GM registration",Actual);}
    private static Task Resources()
    {
        Check.Equal((ushort)3,LocalExperienceBookPackets.Read([3,0]));Check.Equal((ushort)65,LocalExperienceBookPackets.Read([65,0]));
        foreach(int n in new[]{0,1,3,4})Check.Throws<ProtocolException>(()=>LocalExperienceBookPackets.Read(new byte[n]));
        Check.Bytes(Convert.FromHexString("010300006400000000000000"),LocalExperienceBookPackets.Accepted(3,100));Check.Bytes([0,0,0],LocalExperienceBookPackets.Rejected());
        var catalog=new Catalog();var prepared=new LocalExperienceItemResources();
        for(int i=0;i<Ids.Length;i++)
        {
            var t=catalog.Get(Ids[i])!;Check.True(prepared.Prepare(t,Text));var d=prepared.GetExperienceItem(Ids[i])!;
            Check.True(d.NativeBook);Check.Equal(Amounts[i],d.Value);Check.Equal((byte)99,d.MaximumLevel);
            Check.Equal(Amounts[i],LocalExperienceBookRules.Amount(Ids[i]));Check.Equal((ushort)65,t.FirstBagSlot);
            foreach(string text in new[]{Text+"[increase status type]\n`[expUp]` 999\n[/increase status type]\n",Text.Replace("`[etc]` 1","`[etc]` 0",StringComparison.Ordinal),
                Text.Replace("[/usable job]\n","",StringComparison.Ordinal),Text+"[price]\n10\n",Text+"[cool time]\n500\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Ids[i],false,text,new('A',64)));
        }
        Check.Equal(0u,LocalExperienceBookRules.Amount(1038));Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1038,false,Text,new('A',64)));
        return Task.CompletedTask;
    }
    internal static async Task<QuestCinematicTests.Fixture> Create(uint id=1034,MySqlTestDatabase? database=null)
    {
        var f=database is null?await QuestCinematicTests.Fixture.Create("experience-book"):await QuestCinematicTests.Fixture.CreateMySql(database:database);
        try
        {
        var c=f.Account.Selected!;
        await f.Save(c with {Level=1,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=0,Sp=13,Tp=3,GrowType=0,Hp=100,Mp=80}}});
        var template=new Catalog().Get(id)!;var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow)]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static LocalExperienceItemExecutor Executor(ILocalAssetsStore store)=>new(store,new Catalog(),new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),new FoundationExecutor());
    private static async Task Lifecycle()
    {
        for(int i=0;i<Ids.Length;i++)
        {
            var f=await Create(Ids[i]);var before=f.Assets;var request=new LocalExperienceItemCommand(1,3,0,0,Ids[i]){NativeBook=true};var definition=new Catalog().GetExperienceItem(Ids[i])!;
            var plan=LocalExperienceItemRules.Plan(f.Account,before,request,definition,new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000);
            Check.Equal(Amounts[i],plan.ExperienceAward);
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(f.Account,before,request with {NativeBook=false,NativeReference=1},definition,new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000));
            var locked=before with {Items=before.Items.Select(x=>x with {Attributes=x.Attributes with {Locked=true}}).ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(f.Account,locked,request,definition,new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000));
            var executor=Executor(f.Store);var effect=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,3),f.Context(),default);
            using(var prepared=effect.Prepared){Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalExperienceItemOutcome)prepared.Success.Outcome!;
                Check.Equal(LocalExperienceItemStatus.Used,result.Result);Check.Equal(Amounts[i],result.ExperienceAward);f.Account=result.Account;f.Assets=result.Assets!;
                var context=f.Context();context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalExperienceItemReplay),result.Replay!)});
                var replay=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,3),context,default);Check.Equal(LocalExperienceItemStatus.Replay,((LocalExperienceItemOutcome)replay.Outcome!).Result);}
            Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.True(f.Assets.Receipts.IsEmpty);
            ulong exp=f.Account.Selected!.Gameplay.Progression.Experience;Check.True(exp>0);await f.Reconnect(Guid.NewGuid());Check.Equal(exp,f.Account.Selected!.Gameplay.Progression.Experience);
            var refused=await executor.ExecuteAsync(new LocalExperienceBookCommand(2,3),f.Context(),default);Check.Equal(LocalExperienceItemStatus.Rejected,((LocalExperienceItemOutcome)refused.Outcome!).Result);
            if(i==0){Check.Equal(100UL,exp);Check.Equal((byte)2,f.Account.Selected.Level);}
        }
        var full=await Create();await full.Save(full.Account.Selected! with {Level=100,Gameplay=full.Account.Selected!.Gameplay with {Progression=full.Account.Selected.Gameplay.Progression with {Experience=495000}}});
        var rejected=await Executor(full.Store).ExecuteAsync(new LocalExperienceBookCommand(3,3),full.Context(),default);Check.Equal(LocalExperienceItemStatus.Rejected,((LocalExperienceItemOutcome)rejected.Outcome!).Result);
        Check.Equal(1u,LocalItemRules.All(await full.Store.ReadAssetsAsync(full.Account,default)).Single().Count);
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"BookBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"BookBoot"}?ValueTask.FromResult(new CommandEffect("BookBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var f=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};await using var owner=new GameSession(8,new Bootstrap(f,Executor(store)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("BookBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalExperienceBookCommand(1,3));}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active&&ReferenceEquals(owner.UncertainCommit!.Cause,store.Cause));
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;Check.Equal(saved?100UL:0UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(saved?0:1,LocalItemRules.All(f.Assets).Length);
        }
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);items.Prepare(Ids);
        for(int i=0;i<Ids.Length;i++){var t=items.Get(Ids[i]);Check.True(t is not null);var d=items.GetExperienceItem(Ids[i]);Check.True(d is {NativeBook:true});Check.Equal(Amounts[i],d!.Value);}
        var postStart=new LocalPvfItemTemplates(provider);postStart.PrepareGm(1232);Check.Equal(10000000u,postStart.GetExperienceItem(1232)!.Value);
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task ExperienceBookTcp()
    {
        string folder=Path.Combine(Program.Work,"experience-book-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        await using var seed=await ExperienceBookTests.Create(database:path.Database);
        await seed.EntryStore.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        await seed.DisposeAsync();
        var catalog=new ExperienceBookTests.Catalog();
        await using(var f=await Fixture.Create(folder,path,experienceCatalog:catalog,items:catalog))
        {
            using var socket=await f.Open();await Enter(socket);
            Sql(path,"CREATE TRIGGER reject_book BEFORE DELETE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic book debit rollback'");
            await Send(socket,30,[3,0],31);Check.Bytes([0,0,0],(await Expected(socket,1,30,31)).Body);await Expected(socket,0,488,31);
            Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(1,LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Length);Sql(path,"DROP TRIGGER reject_book");
            await Send(socket,30,[3,0],32);await BookProjection(socket,32,true);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)2,f.Account.Selected.Level);
            await Send(socket,30,[3,0],32);await BookProjection(socket,32,false);Check.Equal(100UL,f.Account.Selected.Gameplay.Progression.Experience);
            await Send(socket,30,[3,0],33);Check.Bytes([0,0,0],(await Expected(socket,1,30,33)).Body);await Expected(socket,0,488,33);
        }
        await using(var f=await Fixture.Create(folder,path,experienceCatalog:catalog,items:catalog))
        {using var socket=await f.Open();await Enter(socket);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(0,LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Length);}
    }
    private static async Task BookProjection(System.Net.Sockets.Socket socket,ushort seq,bool used)
    {
        Check.Bytes(used?Convert.FromHexString("010300006400000000000000"):[0,0,0],(await Expected(socket,1,30,seq)).Body);
        await Expected(socket,0,2,seq);var actor=await Expected(socket,0,2,seq);Check.Equal(100UL,BinaryPrimitives.ReadUInt64LittleEndian(actor.Body.AsSpan(23)));
        await Expected(socket,0,19,seq);await Expected(socket,0,356,0);await Expected(socket,0,561,seq);await Expected(socket,0,21,seq);
        Check.ConsumableSlot((await Expected(socket,0,14,seq)).Body,3,1034,0);
    }
}
