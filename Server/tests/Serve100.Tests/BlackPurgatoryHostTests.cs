using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class BlackPurgatoryEntryTests
{
    public static IEnumerable<(string,Func<Task>)> HostCases()
    {
        yield return("Black Purgatory party departure permits the captured waiting to recruiting move without admitting an ungrouped player",()=>DepartureRoom(false));
        yield return("Black Purgatory kick from a waiting party returns only the kicked player without a client move",()=>DepartureRoom(false,automatic:true));
        yield return("Black Purgatory solo close restores its admitted scene exactly once",SoloLobbyRecovery);
        yield return("Black Purgatory active challenge closure separates the departing member from their remaining party",()=>DepartureRoom(true));
        yield return("Black Purgatory real TCP preserves native countdown loading and five revival budget",NativeHost);
        yield return("Black Purgatory four real TCP members see the shared revival budget and its exhaustion",()=>NativeRevivalBudget(4,0));
        yield return("Black Purgatory solo real TCP sees the revival budget and its exhaustion",()=>NativeRevivalBudget(1,6));
        yield return("Black Purgatory movie claim and replay each project one committed inventory before rewards over TCP",MovieClaimProjection);
        yield return("Black Purgatory solo entry restores registered buff equipment after the final actor update",()=>BuffEntry(1,6));
        yield return("Black Purgatory four-person entry restores every member's registered buff equipment",()=>BuffEntry(4,0));
        yield return("Black Purgatory solo boss TCP keeps the captured C18 refusal on the same connection",()=>BossEmptyConsumption(1,6));
        yield return("Black Purgatory four-person boss TCP keeps a follower connected after empty C18",()=>BossEmptyConsumption(4,0));
        yield return("Black Purgatory solo preserves personal preference through shared room and reward commits",()=>SharedPreference(1,6));
        yield return("Black Purgatory four-person preserves follower preference through shared room and reward commits",()=>SharedPreference(4,0));
        yield return("Black Purgatory boss transition C707 keeps its typed merchant refusal and live connection",StageCounts);
        yield return("Black Purgatory boss transition native kind1 cinematic start finish and invalid state preserve the run",StageCinematic);
    }

    private static async Task BuffEntry(int count,ushort mode)
    {
        await using var f=await RuntimeFixture.Create(count,mode);
        var weapon=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('A',64));
        foreach(var player in f.Base.Players)
        {
            await BlackExileHostTests.WirePlayer(player,f.Base.Store);
            var saved=f.Base.Store.Accounts[player.Account.Account];
            var grant=LocalAssetsRules.PlanGrant(player.Account,saved.Assets,new LocalAssetGrant(weapon,1,new(77,45)));
            var item=LocalItemRules.All(grant).Single() with {InstanceId=Guid.NewGuid()};
            var assets=LocalItemRules.WithItems(grant,[item]);
            await player.Change(c=>c with {Gameplay=c.Gameplay with {Skills=[new(12,1,0)],
                BuffRegistration=new(12,System.Collections.Immutable.ImmutableDictionary<byte,Guid>.Empty.Add(12,item.InstanceId))}},f.Base.Store);
            f.Base.Store.Accounts[player.Account.Account]=new(player.Account,assets);
            await player.Publish(assets);
        }
        var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
        var entered=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId));
        Check.True(entered.Accepted,entered.Reason??"entry rejected");Check.Equal(count,entered.Members.Length);
        foreach(var member in entered.Members)
        {
            var native=new BuffRegistrationTests.NativeView();
            var context=new RouteContext(member.Identity.Session,(raw,_)=>{
                var wire=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
                if(wire.Opcode==2&&wire.Body[0]==1)
                {native.Items.Clear();native.Skill=LocalEntryTests.WalkActor(wire.Body,1,channel:73).BuffSkill;}
                if(wire.Opcode is 1360 or 1361)native.Apply(wire.Opcode,wire.Body);
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=73,NativeChannelInformation=true,NativePartyNotices=true};
            await LocalDungeonFlow.SendSharedEntryAsync((LocalDungeonOutcome)member.Outcome,context,0,false,default);
            Check.Equal((ushort)12,native.Skill);
            Check.True(native.Items.TryGetValue(12,out var slot)&&slot==((byte)0,(ushort)9),"Entry lost the registered weapon");
        }
    }

    private sealed class StageFateCatalog : ILocalFateCatalog
    {public LocalFateDefinition Definition {get;}=FateRulesTests.Definition();}

    private static async Task BossEmptyConsumption(int count,ushort mode)
    {
        await using var f=await RuntimeFixture.Create(count,mode,stageClient:true);
        var leader=f.Base.Leader;var member=f.Base.Players[^1];
        async Task Load()
        {
            foreach(var player in f.Base.Players)
                Check.True((await f.Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        }
        var armed=await f.Coordinator.ExecuteAsync(leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
        Check.True((await f.Coordinator.ExecuteAsync(leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId))).Accepted);
        await Load();
        ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(leader)!.Run);
        byte[] death=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),leader.Character);death[30]=1;
        Check.True((await f.Coordinator.ExecuteAsync(leader,new LocalDungeonDeathCommand(actor,leader.Character,[..death]))).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(leader,new LocalDungeonMoveCommand(1,0))).Accepted);
        await Load();
        var run=member.Session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(mode==6?100002663U:100000521U,run.Definition!.Id);
        Check.True(run.BlackPurgatoryEntry!.Matches(run));Check.Equal(count,run.BlackPurgatoryEntry.MemberCharacters.Length);
        Check.Equal(run.Definition.BossX,run.Room!.X);Check.Equal(run.Definition.BossY,run.Room.Y);
        var snapshots=f.Base.Players.Select(p=>p.Session.Snapshot.Modules).ToArray();int writes=f.Store.Commits;
        var routes=LocalFateModule.Routes(LocalCommerceModule.Routes(),new StageFateCatalog());
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){{73,0}}};
        var sink=new MemorySink();
        await using var server=new TcpServer(options,new RouteRegistry(routes),sink,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,()=>member.Session,nativeChannelInformation:true);
        await server.StartAsync();using var client=await BlackExileHostTests.Connect(server.GameChannelPort(73));
        foreach(ushort sequence in new ushort[]{301,302})
        {
            await LocalEntryTests.Send(client,18,Convert.FromHexString("040000001000200000"),sequence);
            Check.Bytes(Convert.FromHexString("0000000400000008001800"),(await LocalEntryTests.ReadExpected(client,1,18,sequence)).Body);
        }
        Check.Equal(writes,f.Store.Commits);Check.Equal(0,sink.Count("RejectedProtocol"));
        for(int i=0;i<f.Base.Players.Count;i++)
            Check.True(snapshots[i]!.SequenceEqual(f.Base.Players[i].Session.Snapshot.Modules!));
    }

    private static async Task NativeRevivalBudget(int count, ushort mode)
    {
        await using var f = await RuntimeFixture.Create(count, mode);
        var players = f.Base.Players;
        foreach (var player in players)
        {
            await BlackExileHostTests.WirePlayer(player, f.Base.Store);
            var saved = f.Base.Store.Accounts[player.Account.Account];
            var funded = saved.Assets with { Coin = 10 };
            f.Base.Store.Accounts[player.Account.Account] = saved with { Assets = funded };
            await player.Publish(funded);
        }

        var exCatalog = ExileResourceTests.Catalog();
        var ex = new LocalExileCoordinator(f.Base.World, f.Base.Store, f.Base.Store,
            new ExileCoordinatorTests.AtomicStore(f.Base.Store), exCatalog, _ => throw new NotSupportedException());
        var module = new LocalBlackExileModule(f.Base.World, ex, f.Coordinator, exCatalog, f.Catalog,
            new BlackExileHostTests.Quests(), f.Base.Store, f.Base.Clock);
        var nextOwner = new Queue<GameSession>(players.Select(p => p.Session));
        var sink = new MemorySink();
        await using var server = BlackExileHostTests.Server(73, players[0].Session, f.Base.World, module, sink, nextOwner.Dequeue);
        var sockets = new List<System.Net.Sockets.Socket>();
        await server.StartAsync();
        try
        {
            foreach (var player in players)
            {
                sockets.Add(await BlackExileHostTests.Connect(server.GameChannelPort(73)));
                await Check.Eventually(() => server.OnlineGameContexts().Any(context => context.Session == player.Session));
            }

            async Task<List<WirePacket>[]> ReadBudget(byte phase, int used)
            {
                var batches = await Task.WhenAll(sockets.Select(client => BlackExileHostTests.CollectUntil(client, 0, 2002)));
                foreach (var state in batches.Select(batch => batch[^1]))
                {
                    Check.Equal(phase, state.Body[0]);
                    Check.Equal(0, state.Body[1]);
                    Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(22)));
                    Check.Equal(used, BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(26)));
                }
                return batches;
            }

            ushort sequence = 201;
            await LocalEntryTests.Send(sockets[0], 1851, [], sequence++);
            await ReadBudget(1, 0);
            f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
            await module.TickAsync(server.OnlineGameContexts().Single(context => context.Session == players[0].Session), default);
            var entry = await ReadBudget(2, 0);
            Check.True(entry.All(batch => batch.Any(packet => packet is { Class: 0, Opcode: 29 })));
            foreach (var client in sockets)
            {
                await LocalEntryTests.Send(client, 37, new byte[8], sequence++);
                await ReadBudget(2, 0);
            }

            for (int used = 0; used <= 5; used++)
            {
                int index = count - 1 - used % count;
                var player = players[index];
                var client = sockets[index];
                ushort actor = player.Identity.Character;
                var death = new PacketWriter().U16(10).U16(20).U16(actor).Bytes();
                var revive = new PacketWriter().U16(actor).Bytes();
                long coin = player.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin;
                if (used == 0 && count > 1)
                {
                    var queued = new List<(RouteContext Recipient, IReadOnlyList<byte[]> Frames, Func<bool> Current)>();
                    var wrappers = server.OnlineGameContexts().Select(original => original with
                    {
                        TrySendBatch = (frames, current) =>
                        {
                            queued.Add((original, frames, current));
                            return true;
                        }
                    }).ToArray();
                    var source = wrappers.Single(context => context.Session == player.Session) with { OnlinePeers = () => wrappers };
                    var packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 40, sequence++, death),
                        TransportKind.Game, PacketDirection.ClientToServer);
                    await module.HandleAsync(packet, source, default);
                    var peer = players[0];
                    var peerBatches = queued.Where(batch => batch.Recipient.Session == peer.Session).ToArray();
                    var life = peerBatches.Single(batch => batch.Frames.Any(raw =>
                        PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient) is { Class: 0, Opcode: 32 }));
                    var progress = peerBatches.Single(batch => batch.Frames.Any(raw =>
                        PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient) is { Class: 0, Opcode: 2002 }));
                    var currentRun = peer.Session.Snapshot.Get<LocalDungeonState>()!;
                    Check.True(life.Current() && progress.Current());
                    await peer.Publish(LocalDungeonState.Empty);
                    Check.True(!life.Current() && progress.Current());
                    var currentRoom = currentRun.Room!;
                    await peer.Publish(currentRun with { Room = currentRoom with { MapId = currentRoom.MapId + 1 } });
                    Check.True(!life.Current() && progress.Current());
                    await peer.Publish(currentRun);
                    foreach (var batch in queued) Check.True(batch.Recipient.TrySendBatch!(batch.Frames, batch.Current));
                }
                else await LocalEntryTests.Send(client, 40, death, sequence++);
                var deaths = await ReadBudget(2, used);
                foreach (var batch in deaths)
                    Check.Bytes(LocalRevivalPackets.State(actor, false), batch.Single(packet => packet is { Class: 0, Opcode: 32 }).Body);
                await LocalEntryTests.Send(client, 40, death, sequence++);
                var deathReplay = await ReadBudget(2, used);
                Check.True(deathReplay.All(batch => batch.All(packet => packet.Opcode != 32)));
                await LocalEntryTests.Send(client, 41, revive, sequence++);

                if (used == 5)
                {
                    Check.Bytes(LocalRevivalPackets.Rejected(), (await BlackExileHostTests.Until(client, 1, 41)).Body);
                    await BlackExileHostTests.Until(client, 0, 488);
                    Check.Equal(coin, player.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
                    break;
                }

                var responses = await ReadBudget(2, used + 1);
                var payer = responses[index];
                Check.True(payer.Any(packet => packet is { Class: 1, Opcode: 41 } && packet.Body.SequenceEqual(LocalRevivalPackets.Accepted(actor))));
                Check.True(payer.Any(packet => packet.Opcode == 14 && packet.Body.SequenceEqual(LocalRevivalPackets.Coin(checked((uint)(coin - 1))))));
                foreach (var batch in responses)
                    Check.Bytes(LocalRevivalPackets.State(actor, true), batch.Single(packet => packet is { Class: 0, Opcode: 32 }).Body);
                Check.True(responses.Where((_, peer) => peer != index).All(batch =>
                    batch.All(packet => packet.Opcode != 14 && packet is not { Class: 1, Opcode: 41 })));
                await LocalEntryTests.Send(client, 41, revive, sequence++);
                var reviveReplay = await ReadBudget(2, used + 1);
                Check.Bytes(LocalRevivalPackets.Rejected(), reviveReplay[index].Single(packet => packet is { Class: 1, Opcode: 41 }).Body);
                Check.True(reviveReplay.All(batch => batch.All(packet => packet.Opcode is not (14 or 32))));
                Check.Equal(coin - 1, player.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);

                if (used == 0)
                {
                    await LocalEntryTests.Send(sockets[0], 72, [1, 2, 1], sequence++);
                    await ReadBudget(2, 1);
                    foreach (var participant in players)
                        await BlackExileHostTests.ConfirmRecovery(participant, f.Base.Store);
                    await LocalEntryTests.Send(sockets[0], 16, BlackExileHostTests.Entry(f.Catalog.Mode.DungeonId, 2), sequence++);
                    var resumed = await ReadBudget(2, 1);
                    Check.True(resumed.All(batch => batch.Any(packet => packet is { Class: 0, Opcode: 29 })));
                    foreach (var peer in sockets)
                    {
                        await LocalEntryTests.Send(peer, 37, new byte[8], sequence++);
                        await ReadBudget(2, 1);
                    }
                }
            }
            Check.Equal(5, f.Coordinator.For(f.Base.Leader)!.CoinsUsed);
            Check.Equal(0, sink.Count("ConnectionFailure"));
        }
        finally
        {
            foreach (var client in sockets) client.Dispose();
        }
    }

    private static async Task NativeHost()
    {
        var materialMode=new MemoryCatalog(2);
        var materials=LocalAwakeningMaterialDropCatalog.Parse(AwakeningMaterialResourceTests.Source(),"[independent drop]\n[/independent drop]",
            new uint[]{3051,3052}.Select(id=>new LocalItemTemplate(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64))),
            ExileResourceTests.Catalog().Modes.SelectMany(mode=>mode.Dungeons).Select(row=>row.Dungeon),blackPurgatory:materialMode.Modes);
        await using var f=await RuntimeFixture.Create(1,2,materials:materials);
        await BlackExileHostTests.WirePlayer(f.Base.Players[0],f.Base.Store);
        var exCatalog=ExileResourceTests.Catalog();
        var ex=new LocalExileCoordinator(f.Base.World,f.Base.Store,f.Base.Store,new ExileCoordinatorTests.AtomicStore(f.Base.Store),
            exCatalog,_=>throw new NotSupportedException());
        var module=new LocalBlackExileModule(f.Base.World,ex,f.Coordinator,exCatalog,f.Catalog,new BlackExileHostTests.Quests(),f.Base.Store,f.Base.Clock);
        var sink=new MemorySink();await using var server=BlackExileHostTests.Server(73,f.Base.Players[0].Session,f.Base.World,module,sink);
        await server.StartAsync();using var client=await BlackExileHostTests.Connect(server.GameChannelPort(73));
        await LocalEntryTests.Send(client,1816,[],1);
        Check.Bytes([0,0,0],(await BlackExileHostTests.Until(client,1,1816)).Body);
        Check.True(f.Coordinator.For(f.Base.Leader) is null,"Wrong native start cannot cancel or create the other raid");
        await LocalEntryTests.Send(client,1851,[],2);
        Check.Bytes([1],(await BlackExileHostTests.Until(client,1,1851)).Body);
        var state=await BlackExileHostTests.Until(client,0,2002);Check.Equal(39,state.Body.Length);
        Check.Equal((byte)1,state.Body[0]);Check.Equal(5,BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(22)));
        Check.Equal(f.Catalog.Mode.Rules.EnterTime,BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(6)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(26)));
        Guid oldChallenge=f.Coordinator.For(f.Base.Leader)!.ChallengeId;
        await LocalEntryTests.Send(client,1735,[],3);
        Check.Bytes([1],(await BlackExileHostTests.Until(client,1,1735)).Body);await BlackExileHostTests.Until(client,0,2002);
        var left=await f.Base.World.LeaveAsync(f.Base.Leader);Check.True(left.Accepted);
        await module.PartyChangedAsync(left,server.OnlineGameContexts().Single(context=>context.ChannelId==73),CancellationToken.None);
        await BlackExileHostTests.Until(client,0,2002);
        Check.True(f.Coordinator.ForSession(f.Base.Leader.Session.Id) is null);
        Check.True((await f.Base.World.SetAsync(f.Base.Leader,LocalPartyPreferences.Default with
            {SemiRaidType=8,SemiRaidMode=2,Difficulty=5,Capacity=1})).Accepted);
        await LocalEntryTests.Send(client,1851,[],4);
        Check.Bytes([1],(await BlackExileHostTests.Until(client,1,1851)).Body);await BlackExileHostTests.Until(client,0,2002);
        Check.True(f.Coordinator.For(f.Base.Leader)!.ChallengeId!=oldChallenge);
        f.Base.Clock.Advance(TimeSpan.FromMilliseconds(4999));
        await LocalEntryTests.Send(client,16,BlackExileHostTests.Entry(f.Catalog.Mode.DungeonId,2),9);
        await LocalEntryTests.Send(client,1851,[],10);
        var pending=await BlackExileHostTests.CollectUntil(client,1,1851);
        Check.True(pending.Any(packet=>packet.Class==1&&packet.Opcode==16&&packet.Sequence==9
            &&packet.Body.SequenceEqual(LocalDungeonPackets.EntryRejected())),"Early entry needs a matching rejection");
        Check.True(!pending.Any(packet=>packet.Class==0&&packet.Opcode==27));
        state=await BlackExileHostTests.Until(client,0,2002);
        Check.Equal((byte)1,state.Body[0]);Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(6)));
        Check.Equal(0,f.Store.Commits);f.Base.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await module.TickAsync(server.OnlineGameContexts().Single(context=>context.ChannelId==73),CancellationToken.None);
        Check.Equal(47,(await BlackExileHostTests.Until(client,0,27)).Body.Length);
        var admission=await BlackExileHostTests.CollectUntil(client,0,2002);
        Check.True(admission.Any(packet=>packet.Class==0&&packet.Opcode==28));
        Check.True(admission.Any(packet=>packet.Class==0&&packet.Opcode==29));
        Check.True(!admission.Any(packet=>packet.Class==1&&packet.Opcode==16));
        state=admission[^1];Check.Equal((byte)2,state.Body[0]);
        Check.Equal(f.Catalog.Mode.Rules.PlayTimeSeconds,BinaryPrimitives.ReadInt32LittleEndian(state.Body.AsSpan(6)));
        Check.Equal(1,f.Store.Commits);Check.Equal((ushort)30,f.Base.Players[0].Account.Selected!.Gameplay.Progression.Fatigue);
        await LocalEntryTests.Send(client,1851,[],3);
        Check.Bytes([1],(await BlackExileHostTests.Until(client,1,1851)).Body);
        await BlackExileHostTests.Until(client,0,2002);Check.Equal(1,f.Store.Commits);
        await LocalEntryTests.Send(client,37,new byte[8],4);
        Check.Bytes([1],(await BlackExileHostTests.Until(client,1,37)).Body);await BlackExileHostTests.Until(client,0,2002);
        Check.Equal(LocalDungeonPhase.Ready,f.Base.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        var admitted=f.Coordinator.For(f.Base.Leader)!.Run;ushort actor=LocalDungeonNavigation.ActorBase(admitted);
        byte[] death=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Base.Leader.Character);death[30]=1;
        await LocalEntryTests.Send(client,39,death,41);
        var killed=await BlackExileHostTests.CollectUntil(client,0,2002);
        Check.True(killed.Any(packet=>packet.Class==0&&packet.Opcode==38),"Prepared world materials must not block a real Black Purgatory death");
        Check.True(!killed.Any(packet=>packet.Class==0&&packet.Opcode==488));
        var committed=f.Base.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        string deathKey=LocalDungeonCombatRules.DeathKey(admitted,admitted.Room!,actor);
        Check.True(committed.Receipts.TryGetValue(deathKey,out var deathReceipt)&&deathReceipt.Revision>0);
        var proof=System.Text.Json.JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(deathReceipt!.Result)!.MaterialPolicy!;
        Check.Equal(materials.Hash,proof.MaterialHash);
        int deathWrites=f.Store.Commits;
        await LocalEntryTests.Send(client,39,death,42);await BlackExileHostTests.Until(client,0,2002);
        Check.True(deathWrites==f.Store.Commits,"A repeated death must reuse its material proof");
        await LocalEntryTests.Send(client,72,[1,2,1],5);
        Check.Bytes([1,1,2],(await BlackExileHostTests.Until(client,1,72)).Body);await BlackExileHostTests.Until(client,0,2002);
        Check.Equal(LocalBlackPurgatoryPhase.Retreated,f.Coordinator.For(f.Base.Leader)!.Phase);
        uint dungeon=f.Catalog.Mode.DungeonId;int writes=f.Store.Commits;
        await LocalEntryTests.Send(client,16,BlackExileHostTests.Entry(dungeon,2),6);
        Check.Equal((byte)0,(await BlackExileHostTests.Until(client,1,16)).Body[0]);await BlackExileHostTests.Until(client,0,488);
        await BlackExileHostTests.ConfirmRecovery(f.Base.Players[0],f.Base.Store);
        await LocalEntryTests.Send(client,16,BlackExileHostTests.Entry(dungeon,2),7);
        Check.Equal(47,(await BlackExileHostTests.Until(client,0,27)).Body.Length);
        Check.Equal((byte)1,(await BlackExileHostTests.Until(client,1,16)).Body[0]);await BlackExileHostTests.Until(client,0,2002);
        await LocalEntryTests.Send(client,16,BlackExileHostTests.Entry(dungeon,2),8);
        var replay=await BlackExileHostTests.CollectUntil(client,0,2002);
        Check.True(replay.Any(packet=>packet.Class==1&&packet.Opcode==16&&packet.Body[0]==1));
        Check.True(!replay.Any(packet=>packet.Class==0&&packet.Opcode==27));Check.Equal(writes,f.Store.Commits);
        await LocalEntryTests.Send(client,37,new byte[8],9);
        var resumed=await BlackExileHostTests.CollectUntil(client,0,2002);
        var removed=resumed.Where(packet=>packet.Class==0&&packet.Opcode==38).ToArray();
        Check.True(removed.Length==1,"Resumed native room must remove its previously committed dead actor");
        Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],removed[0].Body);
        Check.True(resumed.FindIndex(packet=>packet.Class==1&&packet.Opcode==37)
            <resumed.FindIndex(packet=>packet.Class==0&&packet.Opcode==38),"Restore death only after the room loaded");
        Check.Equal(writes,f.Store.Commits);
        Check.Equal(deathReceipt,f.Base.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts[deathKey]);
        await LocalEntryTests.Send(client,37,new byte[8],10);
        var loadReplay=await BlackExileHostTests.CollectUntil(client,0,2002);
        Check.True(!loadReplay.Any(packet=>packet.Class==0&&packet.Opcode==38),"Load replay must not publish another room restore");
        Check.Equal(0,sink.Count("ConnectionFailure"));await server.StopAsync();
    }
}
