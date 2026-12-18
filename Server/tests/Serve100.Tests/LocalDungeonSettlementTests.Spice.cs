using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task AganzoSpiceTcp(bool playerReported)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        var quest=LocalQuestCatalog.Parse(3213,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","53529\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n26 -1\n[/dungeon info]\n");
        var room=new LocalDungeonRoom(3,0,53529,[new(2004,32,3){AiScriptIndex=0}]);
        await using var f=await Seed("aganzo-spice",room,quests:new LocalGameplayRulesTests.QuestCatalog(quest),owner:owner.Id,token:deadline.Token);
        f.Run=f.Run with {Definition=new(26,29,2,3,0,room){Rooms=[room],ResourceHash=new('C',64),QuestConnections=[3213]},
            Gate=4,InitializedRooms=ImmutableHashSet.Create(((byte)3,(byte)0))};
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            await LocalEntryTests.Send(client,117,Confirmation(402,f.Account.Selected!.Id).CompleteBody.ToArray(),1);
            Check.Bytes([1,0,0x92,1],(await LocalEntryTests.ReadExpected(client,0,115,1)).Body);
            Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            var body=Death(402,playerReported?f.Account.Selected!.Id:ushort.MaxValue,rows:2).CompleteBody.ToArray();
            Convert.FromHexString("11010100030000000000000002001101990101000000000000000100").CopyTo(body,31);
            body[68]=0x80;
            await LocalEntryTests.Send(client,39,body,2);
            Check.Bytes([0x92,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,2)).Body);
            var character=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(0U,character.Gameplay.Quests.Active[3213].Remaining[0]);
            Check.True(assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,room,402)));
            var projections=LocalQuestsModule.ProjectionPackets(character,assets,f.Quests,inDungeon:true).ToArray();
            Check.True(projections.Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,21,356}));
            foreach(var projection in projections)
                Check.Bytes(projection.Body,(await LocalEntryTests.ReadExpected(client,0,projection.Opcode,projection.Opcode==356?(ushort)0:(ushort)2)).Body);
            Check.Bytes([1,1,0x92,1],(await LocalEntryTests.ReadExpected(client,0,115,2)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,2)).Body);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(run.DungeonCleared);Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!,run));
            Check.Equal(0U,LocalDungeonSettlementRules.RewardWeight(owner.Snapshot.Get<LocalAccountSnapshot>()!,owner.Snapshot.Get<LocalAssetsSnapshot>()!,run));
            Check.Equal(0UL,character.Gameplay.Progression.Experience);Check.True(run.GroundDrops.IsEmpty);
            await LocalEntryTests.Send(client,120,[],3);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,3)).Body);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
        }
        catch(Exception error)
        {
            throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome.Contains("Reject",StringComparison.Ordinal)||t.Exception is not null)
                .Select(t=>$"{t.Opcode} {t.Outcome} {t.Detail} {t.Exception}")),error);
        }
        finally{client.Dispose();await server.DisposeAsync();}
    }
}
