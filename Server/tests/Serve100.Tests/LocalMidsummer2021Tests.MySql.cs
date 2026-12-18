using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalMidsummer2021Tests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Midsummer MySQL freezes draw proof and atomically rolls back ticket reward and account state; cold owner sees sixteen slots and one claim",Storage);
        yield return("Midsummer actual C1910 owner commits before send failure and opaque-prefix replay never consumes a second ticket",Handler);
        yield return("Midsummer initial N2090 follows the existing entry asset projection with its committed shared account state",Projection);
    }
    private static async Task<(QuestCinematicTests.Fixture Fixture,Catalog Catalog)> CreateSummer()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new Catalog();
        try
        {
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(catalog.Get().Ticket,20,DateTimeOffset.UtcNow));
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,catalog);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task<string> SummerFacts(QuestCinematicTests.Fixture f)
    {
        await using var db=await f.OpenMySqlAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT summer2021_mask,summer2021_chance,summer2021_claimed,asset_revision,(SELECT COUNT(*) FROM local_asset_uid_registry) FROM local_entry_accounts WHERE account=@account";
        sql.Parameters.AddWithValue("@account",f.Account.Account);await using var row=await sql.ExecuteReaderAsync();Check.True(await row.ReadAsync());
        var values=new object[row.FieldCount];row.GetValues(values);
        return System.Text.Json.JsonSerializer.Serialize(values)+await f.ReadFactsAsync();
    }
    private static async Task Sql(QuestCinematicTests.Fixture f,string text)
    {await using var db=await f.OpenMySqlAsync();using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync();}
    private static async Task Storage()
    {
        var(f,catalog)=await CreateSummer();await using var cleanup=f;var summer=(ILocalMidsummer2021Store)f.AssetsStore;
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();var before=f.Assets;
        var first=LocalMidsummer2021Rules.Plan(f.Account,before,new(1,0),catalog,now,_=>0);string facts=await SummerFacts(f);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,first.Character,first.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var denied=await summer.PrepareMidsummer2021Async(f.Account,before,first with {Assets=first.Assets with {Summer2021=new(4)}},default);});
        Check.Equal(facts,await SummerFacts(f));
        await Sql(f,"CREATE TRIGGER fail_summer_update BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF NEW.summer2021_mask<>OLD.summer2021_mask THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic summer account failure'; END IF; END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var denied=await summer.PrepareMidsummer2021Async(f.Account,before,first,default);});
        Check.Equal(facts,await SummerFacts(f));Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await Sql(f,"DROP TRIGGER fail_summer_update");
        var oldAccount=f.Account;
        using(var write=await summer.PrepareMidsummer2021Async(f.Account,before,first,default))
        {Check.Equal(before.Summer2021,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Summer2021);write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(2u,f.Assets.Summer2021.ClaimedMask);Check.Equal((byte)1,f.Assets.Summer2021.Chance);
        Check.Equal(before.AccountRevision+1,f.Assets.AccountRevision);Check.Equal(before.Revision+1,f.Assets.Revision);
        Check.Equal(19u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.TicketId).Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var denied=await summer.PrepareMidsummer2021Async(oldAccount,before,first,default);});
        var cold=await f.ColdMySqlStoreAsync();Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));
        var abandoned=LocalMidsummer2021Rules.Plan(f.Account,f.Assets,new(2,0),catalog,now,_=>0);oldAccount=f.Account;var oldAssets=f.Assets;
        await f.Reconnect(Guid.NewGuid());Check.Equal(oldAssets.Summer2021,f.Assets.Summer2021);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var denied=await summer.PrepareMidsummer2021Async(oldAccount,oldAssets,abandoned,default);});
        for(ushort index=2;index<=16;index++)
        {
            var plan=LocalMidsummer2021Rules.Plan(f.Account,f.Assets,new(index,0),catalog,now,_=>0);
            using var write=await summer.PrepareMidsummer2021Async(f.Account,f.Assets,plan,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.Equal(LocalMidsummer2021Rules.FullMask,f.Assets.Summer2021.ClaimedMask);Check.True(!f.Assets.Summer2021.CompleteClaimed);
        Check.Equal(4u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.TicketId).Count);
        var complete=LocalMidsummer2021Rules.Plan(f.Account,f.Assets,new(100,1),catalog,now);before=f.Assets;facts=await SummerFacts(f);
        await Sql(f,"CREATE TRIGGER fail_summer_reward BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic late summer reward failure'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var denied=await summer.PrepareMidsummer2021Async(f.Account,before,complete,default);});
        Check.Equal(facts,await SummerFacts(f));Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await Sql(f,"DROP TRIGGER fail_summer_reward");
        using(var write=await summer.PrepareMidsummer2021Async(f.Account,before,complete,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.True(f.Assets.Summer2021.CompleteClaimed);Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.CompleteRewardId).Count);
        facts=await SummerFacts(f);Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(f.Account,f.Assets,new(101,1),catalog,now));
        await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Summer2021.CompleteClaimed);Check.Equal(f.Account.Summer2021,f.Assets.Summer2021);Check.Equal(facts,await SummerFacts(f));
    }
    private sealed record BootstrapOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticSummer";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SummerBoot"}?ValueTask.FromResult(new CommandEffect("SummerBoot",new BootstrapOutcome(fixture.Account,fixture.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private static WirePacket Packet(ushort sequence,int action,byte prefix)
    {var raw=Enumerable.Repeat(prefix,17).ToArray();BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(13),action);return PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1910,sequence,raw),TransportKind.Game,PacketDirection.ClientToServer);}
    private static async Task Handler()
    {
        var(f,catalog)=await CreateSummer();await using var cleanup=f;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalMidsummer2021Executor(f.AssetsStore,catalog)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("SummerBoot"));
        var handler=LocalMidsummer2021Module.Routes([]).Single(row=>row.Key.Opcode==1910).Value;
        bool fail=true;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("synthetic send failure");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(Packet(1910,0,0xAC),context,default));
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(19u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.TicketId).Count);
        Check.True(f.Assets.Summer2021.ClaimedMask!=0);var committed=f.Assets;string facts=await SummerFacts(f);
        fail=false;await handler.HandleAsync(Packet(1910,0,0x37),context,default);
        Check.Equal(4,frames.Count);Check.Equal((ushort)13,frames[0].Opcode);Check.Equal((ushort)13,frames[1].Opcode);
        Check.Equal((ushort)1910,frames[2].Opcode);Check.Bytes([1],frames[2].Body);Check.Equal((ushort)2090,frames[3].Opcode);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(frames[3].Body));Check.Equal(10,frames[3].Body.Length);
        Check.Equal(facts,await SummerFacts(f));Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        frames.Clear();await handler.HandleAsync(Packet(1911,2,0x18),context,default);Check.Equal(1,frames.Count);Check.Bytes(Convert.FromHexString("00040004000000"),frames[0].Body);Check.Equal(facts,await SummerFacts(f));
    }
    private sealed class ProjectExecutor(LocalAccountSnapshot account,LocalAssetsSnapshot assets):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("SyntheticProjection",new BootstrapOutcome(account with
                {OwnerGuid=context.SessionId,Phase=command is ObserveFrameCommand {Name:"Selected"}?LocalEntryPhase.Selected:LocalEntryPhase.TownLoading},
                assets with {Owner=context.SessionId})));
    }
    private sealed class AssetFirstEntry:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new ObserveFrameCommand("Loading"),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                LocalAssetsModule.BagPacket(context.Session.Snapshot.Get<LocalAssetsSnapshot>()!)),token);
            return new("LocalEntryTownLoading");
        }
    }
    private static async Task Projection()
    {
        var(account,assets,_)=Seed();var state=new LocalMidsummer2021State(34,3,false);account=account with {Summer2021=state};assets=assets with {Summer2021=state};
        await using var owner=new GameSession(8,new ProjectExecutor(account,assets));await owner.SubmitAsync(new ObserveFrameCommand("Selected"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var route=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new AssetFirstEntry());
        var handler=LocalMidsummer2021Module.Routes([route]).First().Value;
        await handler.HandleAsync(Packet(120,0,0),context,default);
        Check.Equal(2,frames.Count);Check.Equal((ushort)13,frames[0].Opcode);Check.Equal((ushort)2090,frames[1].Opcode);
        Check.Bytes(Convert.FromHexString("FFFFFFFF032200000000"),frames[1].Body);
    }
}
