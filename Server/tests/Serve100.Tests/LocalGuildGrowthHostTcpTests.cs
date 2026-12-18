using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildGrowthHostTcpTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild hall over TCP loads all eight facilities, charges one promotion and restores its timer on reopen",Guardian);
        yield return("Guild donation and member expansion real TCP chat commit exact gold and points once replay complete frames and preserve ordinary chat",Donation);}
    private sealed record Seed(LocalSocialParticipant Participant):SessionCommand;
    private sealed record Catalog(LocalGuildGrowthDefinition Definition):ILocalGuildGrowthCatalog;
    private sealed class Templates:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class Executor:ICommandExecutor
    {
        public ICommandExecutor? Growth;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("GuildGrowthTcpSeed",new LocalSocialOutcome("Seeded",
                [seed.Participant.Account,seed.Participant.Assets!,new LocalChannelState(LocalChannelKind.Town,true)])));
            return Growth!.ExecuteAsync(command,context,token);
        }
    }
    private sealed record GuildCatalog(LocalGuildDefinition Definition):ILocalGuildCatalog;

    private static async Task Guardian()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        var executor=new Executor();
        await using var session=new GameSession(16,executor);
        await using var f=await LocalGuildGrowthMySqlTests.Fixture.Create(token,owner:session.Id);
        var definition=LocalGuildGrowthCatalog.Parse(LocalGuildGrowthTests.GuildText,LocalGuildGrowthTests.GuardianReformText);
        executor.Growth=new LocalGuildExecutor(f.Store,f.Store,new GuildCatalog(LocalGuildMembershipMySqlTests.Definition),
            new LocalGuildGrowthExecutor(f.Store,f.Store,new Catalog(definition),new FoundationExecutor()));
        await session.SubmitAsync(new Seed(f.Participant),token);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,MaximumConnections=1,ReceiveQueueCapacity=16,SendQueueCapacity=16,SessionQueueCapacity=16},
            new RouteRegistry(LocalGuildModule.Routes().Concat(LocalGuildGrowthModule.Routes())),new MemorySink(),NullLogger.Instance,()=>session,socialTownPresence:false);
        await server.StartAsync(token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
        await Check.Eventually(()=>server.ActiveConnections==1);
        await Query(339,20,0);
        var request=new byte[69];
        Array.Fill(request,(byte)0xAD,0,13);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(13),1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(17),400001060);
        await LocalEntryTests.Send(socket,1762,request,21);
        var denied=await LocalEntryTests.ReadExpected(socket,1,1762,21);
        Check.Equal(9,denied.Body.Length);
        Check.True(BitConverter.ToUInt32(denied.Body,5)!=0);
        await LocalEntryTests.ReadExpected(socket,0,488,21);
        Check.Equal(0L,await f.Count("SELECT COUNT(*) FROM local_guild_progress_receipts"));
        await f.Sql("UPDATE local_guild_progress SET state_json=JSON_SET(CONVERT(state_json USING utf8mb4),'$.PublicFunds',100000,'$.GuildCrystal',1,'$.Experience',1350000)");
        long earliest=DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds();
        await LocalEntryTests.Send(socket,1762,request,22);
        Check.Bytes([1,1,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1762,22)).Body);
        await LocalEntryTests.ReadExpected(socket,0,70,22);
        var table=await LocalEntryTests.ReadExpected(socket,0,1819,22);
        int until=BitConverter.ToInt32(table.Body,8);
        Check.True(until>=earliest&&until<=DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds());
        await Query(1761,23,until);
        Check.Equal(1L,await f.Count("SELECT COUNT(*) FROM local_guild_progress_receipts"));
        var state=await f.Read();
        Check.Equal(0U,state.Progress.PublicFunds);
        Check.Equal(0U,state.Progress.GuildCrystal);
        Check.True(session.Snapshot.Active);
        await server.StopAsync();

        async Task Query(ushort opcode,ushort sequence,int expectedDeadline)
        {
            await LocalEntryTests.Send(socket,opcode,[],sequence);
            await LocalEntryTests.ReadExpected(socket,0,70,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,0,127,sequence)).Body);
            var table=(await LocalEntryTests.ReadExpected(socket,0,1819,sequence)).Body;
            Check.Equal(128,table.Length);
            for(int i=0;i<8;i++)
            {
                Check.Equal(400001060U+(uint)i,BitConverter.ToUInt32(table,16*i));
                Check.Equal(1,BitConverter.ToInt32(table,16*i+4));
                Check.Equal(i==0?expectedDeadline:0,BitConverter.ToInt32(table,16*i+8));
                Check.Equal(0,BitConverter.ToInt32(table,16*i+12));
            }
        }
    }
    private static async Task Donation()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        var executor=new Executor();await using var session=new GameSession(16,executor);
        await using var f=await LocalGuildGrowthMySqlTests.Fixture.Create(token,owner:session.Id);
        var definition=LocalGuildGrowthCatalog.Parse(LocalGuildGrowthTests.GuildText,LocalGuildGrowthTests.GuardianReformText);
        executor.Growth=new LocalGuildGrowthExecutor(f.Store,f.Store,new Catalog(definition),
            new LocalChatExecutor(f.Store,f.Store,new Templates(),new FoundationExecutor()));
        await session.SubmitAsync(new Seed(f.Participant),token);long gold=f.Assets.Gold;var before=await f.Read();
        await using var world=new LocalPartyWorld();var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,MaximumConnections=1,ReceiveQueueCapacity=16,SendQueueCapacity=16,SessionQueueCapacity=16},
            new RouteRegistry(LocalGuildGrowthModule.Routes(new LocalChatModule(world,f.Store).Routes())),sink,NullLogger.Instance,()=>session,socialTownPresence:false);
        await server.StartAsync(token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
        await Check.Eventually(()=>server.ActiveConnections==1);
        byte[] body=LocalGuildGrowthHostTests.ChatBody("/公会捐献 1000");
        await LocalEntryTests.Send(socket,17,body,17);await Success(17);
        Sync();var first=await f.Read();Check.Equal(gold-1000,f.Assets.Gold);Check.Equal(before.Progress.LegacyGoldFund+1000,first.Progress.LegacyGoldFund);
        Check.Equal(before.Progress.PublicFunds,first.Progress.PublicFunds);Check.Equal(before.Progress.GuildPoints,first.Progress.GuildPoints);
        Check.Equal(1L,await f.Count("SELECT COUNT(*) FROM local_guild_progress_receipts"));string committed=await f.Facts();
        await LocalEntryTests.Send(socket,17,body,17);await Success(17);Sync();Check.Equal(committed,await f.Facts());
        await LocalEntryTests.Send(socket,17,LocalGuildGrowthHostTests.ChatBody("/公会捐献 2000"),17);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,17,17)).Body);
        await LocalEntryTests.ReadExpected(socket,0,488,17);Sync();Check.Equal(committed,await f.Facts());
        await LocalEntryTests.Send(socket,17,LocalGuildGrowthHostTests.ChatBody("Hello"),18);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,17,18)).Body);
        await LocalEntryTests.ReadExpected(socket,0,12,0);Sync();Check.Equal(committed,await f.Facts());
        var personal=f.Assets;var account=f.Account;uint points=(await f.Read()).Progress.GuildPoints;
        byte[] expansion=LocalGuildGrowthHostTests.ChatBody("/公会扩容 500",6);
        await LocalEntryTests.Send(socket,17,expansion,19);await Expanded(19);Sync();
        var expanded=await f.Read();Check.Equal((ushort)500,expanded.Progress.MemberCapacity);
        Check.Equal(points-definition.Contents[16].Price,expanded.Progress.GuildPoints);
        Check.True(LocalItemRules.SameAssets(personal,f.Assets));Check.Equal(personal.Revision,f.Assets.Revision);
        Check.True(LocalAssetsRules.SameAccountFacts(account,f.Account));
        Check.Equal(2L,await f.Count("SELECT COUNT(*) FROM local_guild_progress_receipts"));committed=await f.Facts();
        await LocalEntryTests.Send(socket,17,expansion,19);await Expanded(19);Sync();Check.Equal(committed,await f.Facts());
        await LocalEntryTests.Send(socket,17,LocalGuildGrowthHostTests.ChatBody("/公会扩容 700",6),19);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,17,19)).Body);
        await LocalEntryTests.ReadExpected(socket,0,488,19);Sync();Check.Equal(committed,await f.Facts());
        Check.True(session.Snapshot.Active);await server.StopAsync();
        async Task Expanded(ushort sequence)
        {
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,17,sequence)).Body);
            await LocalEntryTests.ReadExpected(socket,0,70,sequence);
            var notice=await LocalEntryTests.ReadExpected(socket,0,488,sequence);var reader=new PacketReader(notice.Body);
            Check.Equal((byte)0,reader.U8());string text=System.Text.Encoding.GetEncoding(936).GetString(reader.Block(4096));
            Check.True(text.Contains("当前会员容量：500人",StringComparison.Ordinal));
            Check.True(text.Contains("公会点余额："+(points-definition.Contents[16].Price),StringComparison.Ordinal));
        }
        async Task Success(ushort sequence)
        {
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,17,sequence)).Body);
            await LocalEntryTests.ReadExpected(socket,0,70,sequence);
            await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            await LocalEntryTests.ReadExpected(socket,0,488,sequence);
        }
        void Sync()=>f.Participant=new(session.Snapshot.Get<LocalAccountSnapshot>()!,session.Snapshot.Get<LocalAssetsSnapshot>()!);
    }
}
