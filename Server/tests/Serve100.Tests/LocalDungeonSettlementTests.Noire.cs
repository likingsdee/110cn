using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> NoireFixture(Guid? owner=null)
    {
        var quest=LocalQuestCatalog.Parse(3275,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","hunt monster",StringComparison.Ordinal)
            .Replace("100\n[/int data]","239 -1 70150 1\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n239 -1\n[/dungeon info]\n");
        var other=quest with {Id=3276};
        var monster=new LocalDungeonMonster(70150,41,3){Dummy=true};
        var room=new LocalDungeonRoom(5,0,70168,[monster]){MapAliases=[70171],
            Companions=[new(6517,41,5,0)],CinematicDestroys=[new(0,426,null,new('F',64))],
            CinematicLayer=new(5,0,70171,[monster with {Dummy=false}]){Companions=[new(6517,41,5,0){CreditsPlayerKills=false}]}};
        var f=await Seed("noire-layer",room,quests:new LocalGameplayRulesTests.QuestCatalog(quest,other),owner:owner);
        try
        {
            var definition=new LocalDungeonDefinition(239,1,2,5,0,room){Rooms=[room],QuestConnections=[3275],ResourceHash=new('A',64)};
            f.Run=f.Run with {Definition=definition,Gate=5,Permissions=[239],InitializedRooms=[(5,0)],Visited=[(5,0)]};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task NoireStorage()
    {
        await using var f=await NoireFixture();var report=CinematicReport(f,0);var initial=f.Run;
        var navigation=new LocalDungeonExecutor(f.Store,null!,null!,new FoundationExecutor());
        async Task Navigate(SessionCommand command)=>f.Apply(await navigation.ExecuteAsync(command,f.Context,default));
        CombatRejected(await Combat(f,report),"Final destruction cannot occur in the base room");
        CombatRejected(await Combat(f,Death(402,f.Account.Selected!.Id)),"Control dummy cannot credit a normal kill");
        await Navigate(new LocalDungeonMoveCommand(5,0){Layer=true,Sequence=1});Check.True(f.Run.InCinematicLayer);
        await CombatNoOp(f,report,"Noire final layer loading acknowledgement");
        await Navigate(new LocalDungeonLoadedCommand());Check.True(LocalNoireCinematic.Loaded(f.Run));
        Check.Equal((ushort)402,LocalDungeonNavigation.SceneActorBase(f.Run));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3275].Remaining[0]);
        CombatRejected(await Combat(f,CinematicReport(f,1)),"Layer APC is not the shared boss");
        var loaded=f.Run;f.Run=f.Run with {Epoch=f.Run.Epoch+1};
        await CombatNoOp(f,report,"Noire stale-run acknowledgement");f.Run=loaded;
        await Sql(f,"CREATE TRIGGER noire_final_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='noire rollback'");
        try{CombatRejected(await Combat(f,report),"Final movie rollback");}
        finally{await Sql(f,"DROP TRIGGER noire_final_rollback");}
        Check.True(f.Assets.Receipts.IsEmpty&&!f.Run.DungeonCleared);
        var progress=f.Account.Selected.Gameplay.Progression;
        f.Apply(await Combat(f,report));Check.True(f.Run.DungeonCleared);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3275].Remaining[0]);
        Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[3276].Remaining[0]);
        Check.Equal(progress,f.Account.Selected.Gameplay.Progression);Check.True(f.Run.GroundDrops.IsEmpty);
        Check.Equal(1,f.Assets.Receipts.Count);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await Combat(f,report)).Outcome!).Result);
        var quest=f.Quests.Get(3275)!;
        Check.Equal(initial.RunId,LocalQuestsRules.RequireCompletedNoire(f.Account.Selected,f.Assets,quest,f.Quests,f.Account));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedNoire(f.Account.Selected,
            f.Assets with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty},quest,f.Quests,f.Account));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedNoire(f.Account.Selected,f.Assets,
            quest with {Data=[239,-1,70151,1]},f.Quests,f.Account));
        var cold=await f.ColdStoreAsync();var recovered=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var saved=await cold.ReadAssetsAsync(recovered,default);
        Check.Equal(initial.RunId,LocalQuestsRules.RequireCompletedNoire(recovered.Selected!,saved,quest,f.Quests,recovered));
        LocalDungeonCombatRules.ReadCommittedDeath(recovered,saved,f.Run,f.Run.Room!,402);
        f.Run=LocalDungeonState.Empty;
        var claims=new LocalQuestsExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        var claim=new LocalQuestCompleteCommand(3275);
        f.Apply(await claims.ExecuteAsync(claim,f.Context,default));
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3275]);
        Check.Equal(initial.RunId,System.Text.Json.JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:3275"].Result)!.DungeonRunId);
        var claimed=f.Assets;var replay=await claims.ExecuteAsync(claim,f.Context,default);
        Check.True(replay.Prepared is null);f.Apply(replay);Check.True(LocalItemRules.SameAssets(claimed,f.Assets));
    }
    private static async Task NoireTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);await using var f=await NoireFixture(owner.Id);
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests));
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,
            new LocalDungeonExecutor(f.Store,null!,null!,
                new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            byte[] move=new byte[100];move[0]=5;move[10]=1;
            await LocalEntryTests.Send(client,45,move,1);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,1)).Body);
            var map=(await LocalEntryTests.ReadExpected(client,0,29,1)).Body;
            Check.Equal((byte)1,map[2]);Check.Equal((byte)1,map[13]);
            Check.Equal(70171U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(14)));
            Check.Equal((byte)2,map[18]);Check.Equal((ushort)402,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(25)));
            Check.Equal(70150U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(27)));
            await LocalEntryTests.ReadExpected(client,0,36,1);
            await LocalEntryTests.Send(client,37,new byte[8],2);
            for(int i=0;i<10;i++){if((await LocalEntryTests.Read(client)).Opcode==3)break;}
            await LocalEntryTests.Send(client,39,CinematicReport(f,0).CompleteBody.ToArray(),3);
            await LocalEntryTests.ReadExpected(client,0,38,3);
            // C45 rejection is a queue barrier after the death and its quest updates.
            await LocalEntryTests.Send(client,45,move,1);
            bool barrier=false;
            for(int i=0;i<20&&!barrier;i++)
            {var p=await LocalEntryTests.Read(client);if(p.Class==1&&p.Opcode==45){Check.Bytes([0,4,0],p.Body);barrier=true;}}
            Check.True(barrier&&owner.Snapshot.Active);Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            Check.Equal(0U,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Active[3275].Remaining[0]);
        }
        finally{client.Dispose();await server.DisposeAsync();}
    }
}
