using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDamageFontTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN C507 action200 publishes damage fonts and persists one debit on MySQL",Client110FontStorage);
        yield return("Damage-font MySQL203 atomically debits and owns; late failure rolls back profile; cold selection and unknown JSON survive",Storage);
        yield return("Damage-font203 committed send failure cannot consume twice and1565 publishes only character-owned selection",Handler);
        yield return("Damage-font initial1545 ownership precedes1546 selection and follows committed entry inventory",Projection);
    }
    private static async Task<(QuestCinematicTests.Fixture Fixture,Catalog Catalog)> CreateFont()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();var definition=Definition();
        try
        {
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(definition.Template,2,DateTimeOffset.UtcNow));
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,new(definition));
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task Sql(QuestCinematicTests.Fixture f,string sql)
    {await using var db=await f.OpenMySqlAsync();using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();}
    private static async Task Storage()
    {
        var(f,catalog)=await CreateFont();await using var cleanup=f;var store=(ILocalDamageFontStore)f.AssetsStore;
        var source=f.Assets.Items.Single(row=>row.Template.TemplateId==490708638);var before=f.Assets;long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var plan=LocalDamageFontRules.Use(f.Account,before,new(1,source.Slot),catalog,new Towns(),now);string facts=await f.ReadFactsAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareDamageFontAsync(f.Account,before,plan with {Assets=plan.Assets with {Gold=1}},default);});
        await Sql(f,"CREATE TRIGGER fail_font_source BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic late font source failure'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await store.PrepareDamageFontAsync(f.Account,before,plan,default);});
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await Sql(f,"DROP TRIGGER fail_font_source");
        using(var cancel=new CancellationTokenSource())
        {cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var rejected=await store.PrepareDamageFontAsync(f.Account,before,plan,cancel.Token);});}
        Check.Equal(facts,await f.ReadFactsAsync());var old=f.Account;
        using(var write=await store.PrepareDamageFontAsync(f.Account,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(before.Revision+1,f.Assets.Revision);Check.Equal(before.AccountRevision,f.Assets.AccountRevision);
        Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==490708638).Count);
        Check.Equal(source.InstanceId,f.Assets.Items.Single(row=>row.Template.TemplateId==490708638).InstanceId);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{_=await f.AssetsStore.ReadAssetsAsync(old,default);});
        var selected=LocalDamageFontRules.Select(f.Account,f.Assets,new(2,400000035),now);
        using(var write=await store.PrepareDamageFontAsync(f.Account,f.Assets,selected,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        facts=await f.ReadFactsAsync();var noop=LocalDamageFontRules.Select(f.Account,f.Assets,new(3,400000035),now);
        using(var write=await store.PrepareDamageFontAsync(f.Account,f.Assets,noop,default))
        {Check.Equal(f.Assets.Revision,write.ProposedAssets.Revision);write.Commit();}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Sql(f,"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.FutureFontAdjacent',17)");
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(400000035u,LocalDamageFontRules.State(f.Account.Selected!.Gameplay).Selected);
        var reset=LocalDamageFontRules.Select(f.Account,f.Assets,new(4,1),now);
        using(var write=await store.PrepareDamageFontAsync(f.Account,f.Assets,reset,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal("17",Convert.ToString(await f.ReadMySqlScalarAsync("SELECT JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.FutureFontAdjacent') FROM local_entry_characters"))!);
        var pending=LocalDamageFontRules.Select(f.Account,f.Assets,new(5,400000035),now);var oldAccount=f.Account;var oldAssets=f.Assets;
        await f.Reconnect(Guid.NewGuid());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareDamageFontAsync(oldAccount,oldAssets,pending,default);});
        var cold=await f.ColdMySqlStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalDamageFontRules.State(account.Selected!.Gameplay).Owned.SequenceEqual(new uint[]{400000035}));
        Check.Equal(1u,LocalDamageFontRules.State(account.Selected.Gameplay).Selected);
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(f.Account,f.Assets,new(6,source.Slot),catalog,new Towns(),now));
    }
    private static async Task Client110FontStorage()
    {
        bool previous=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            using var provider=new PvfResourceProvider(Client110FontArchive("font-110-storage"),budgetPolicy:ResourceBudgetPolicy.Client110);
            var catalog=new LocalDamageFontCatalog(provider);
            var template=new LocalPvfItemTemplates(provider).Get(Client110SourceId)!;
            await using var f=await QuestCinematicTests.Fixture.CreateMySql();
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UtcNow));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var source=f.Assets.Items.Single(row=>row.Template.TemplateId==Client110SourceId);
            var executor=new LocalDamageFontExecutor(f.AssetsStore,(ILocalDamageFontStore)f.AssetsStore,catalog,new Towns(),new FoundationExecutor());
            await using var owner=new GameSession(8,new Bootstrap(f,executor));
            await f.Reconnect(owner.Id);
            await owner.SubmitAsync(new ObserveFrameCommand("FontBoot"));
            var notices=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_) =>
            {
                notices.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var handler=Client110FestivalItemsModule.Routes([]).Single(route=>route.Key.Opcode==507).Value;
            var dto=new LocalQuestTicketDto(source.Slot,0,0,200,0,0);
            var body=new PacketWriter(19).U16(source.Slot).U8(0).U32(0).U32(200).U32(0).U32(0).Bytes();
            var result=await handler.HandleAsync(Request(507,1,body),context,default);
            Check.Equal("Client110DamageFontUsed",result.Outcome);
            Check.True(notices.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1545,507,14}));
            Check.Bytes(LocalDamageFontPackets.Owned([Client110FontSkin]),notices[0].Body);
            Check.Bytes(LocalQuestTicketPackets.Accepted(dto),notices[1].Body);
            string facts=await f.ReadFactsAsync();
            notices.Clear();
            result=await handler.HandleAsync(Request(507,2,body),context,default);
            Check.Equal("Client110DamageFontRejected",result.Outcome);
            Check.Bytes(LocalQuestTicketPackets.Rejected(dto),notices.Single().Body);
            Check.Equal(facts,await f.ReadFactsAsync());
            await f.Reconnect(Guid.NewGuid());
            Check.True(LocalDamageFontRules.State(f.Account.Selected!.Gameplay).Owned.SequenceEqual(new[]{Client110FontSkin}));
            var remaining=f.Assets.Items.Single(row=>row.Template.TemplateId==Client110SourceId);
            Check.Equal(source.InstanceId,remaining.InstanceId);
            Check.Equal(1u,remaining.Count);
        }
        finally {LocalFixedExpirationPolicy.DisableFixedExpirations=previous;}
    }
    private sealed record BootOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"FontSynthetic";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"FontBoot"}?ValueTask.FromResult(new CommandEffect("FontBoot",new BootOutcome(fixture.Account,fixture.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class NoUse:IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>throw new InvalidOperationException("Font request escaped its native handler");}
    private static WirePacket Request(ushort opcode,ushort sequence,byte[] raw)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,raw),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task Handler()
    {
        var(f,catalog)=await CreateFont();await using var cleanup=f;
        var executor=new LocalDamageFontExecutor(f.AssetsStore,(ILocalDamageFontStore)f.AssetsStore,catalog,new Towns(),new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("FontBoot"));
        var source=f.Assets.Items.Single(row=>row.Template.TemplateId==490708638);
        var routes=LocalDamageFontModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new NoUse())]).ToArray();
        var use=routes.Single(route=>route.Key.Opcode==507).Value;var select=routes.Single(route=>route.Key.Opcode==1565).Value;
        var body=new PacketWriter(19).U16(source.Slot).U8(0).U32(0).U32(203).U32(0).U32(0).Bytes();
        bool fail=true;var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
            {
                var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
                if(fail&&frame.Opcode==14)
                {
                    Check.ConsumableSlot(frame.Body,source.Slot,source.Template.TemplateId,1);
                    throw new IOException("synthetic font send failure");
                }
                frames.Add(frame);return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await use.HandleAsync(Request(507,1,body),context,default));
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==490708638).Count);string facts=await f.ReadFactsAsync();
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1545,507}));
        frames.Clear();fail=false;await use.HandleAsync(Request(507,1,body),context,default);
        Check.Equal(1,frames.Count);Check.Bytes(LocalQuestTicketPackets.Rejected(new(source.Slot,0,0,203,0,0)),frames[0].Body);Check.Equal(facts,await f.ReadFactsAsync());
        frames.Clear();var apply=Convert.FromHexString("020000002384D717"+new string('0',72));
        await select.HandleAsync(Request(1565,2,apply),context,default);Check.Equal(1,frames.Count);Check.Bytes(new byte[]{1}.Concat(apply).ToArray(),frames[0].Body);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(400000035u,LocalDamageFontRules.State(f.Account.Selected!.Gameplay).Selected);facts=await f.ReadFactsAsync();
        frames.Clear();await select.HandleAsync(Request(1565,3,Convert.FromHexString("020000002484D717"+new string('0',72))),context,default);
        Check.Bytes(LocalDamageFontPackets.Rejected(),frames.Single().Body);Check.Equal(facts,await f.ReadFactsAsync());
        frames.Clear();var defaultSkillCutIn=Convert.FromHexString("0100000030750000"+new string('0',72));
        var defaultSelection=await select.HandleAsync(Request(1565,4,defaultSkillCutIn),context,default);
        Check.Equal("LocalSkillCutInUnchanged",defaultSelection.Outcome);
        var ack=frames.Single();Check.Equal((byte)1,ack.Class);Check.Equal((ushort)1565,ack.Opcode);Check.Equal((ushort)4,ack.Sequence);
        Check.Bytes(new byte[]{1}.Concat(defaultSkillCutIn).ToArray(),ack.Body);
        Check.Equal(400000035u,LocalDamageFontRules.State(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay).Selected);
        Check.Equal(facts,await f.ReadFactsAsync());
    }
    private sealed class Project(LocalAccountSnapshot account,LocalAssetsSnapshot assets):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("FontProjection",new BootOutcome(account with {OwnerGuid=context.SessionId,
                Phase=command is ObserveFrameCommand {Name:"FontSelected"}?LocalEntryPhase.Selected:LocalEntryPhase.TownLoading},assets with {Owner=context.SessionId})));
    }
    private sealed class Entry:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new ObserveFrameCommand("FontLoading"),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(context.Session.Snapshot.Get<LocalAssetsSnapshot>()!)),token);
            return new("LocalEntryTownLoading");
        }
    }
    private static async Task Projection()
    {
        var(account,assets,_)=Seed();var c=account.Selected! with {Gameplay=account.Selected!.Gameplay with {DamageFonts=new([400000035],400000035)}};
        account=account with {Selected=c,Characters=[c]};await using var owner=new GameSession(8,new Project(account,assets));await owner.SubmitAsync(new ObserveFrameCommand("FontSelected"));
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var route=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Entry());
        await LocalDamageFontModule.Routes([route]).First().Value.HandleAsync(Request(120,4,[]),context,default);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{13,1545,1546}));
        Check.Bytes(LocalDamageFontPackets.Owned([400000035]),frames[1].Body);Check.Bytes(LocalDamageFontPackets.Selected(400000035),frames[2].Body);
    }
}
