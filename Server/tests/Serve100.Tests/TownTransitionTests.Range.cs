using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    // Synthetic definition retains the observed3160 rectangle. No player file
    // or running client is used; its private objective hash and reward are ours.
    private static readonly LocalQuestDefinition ArrivalRange = LocalQuestCatalog.Parse(3160,
        LocalGameplayRulesTests.MeetNpc.Replace("meet npc", "reach the range", StringComparison.Ordinal)
            .Replace("[sub type]\n-1", "[sub type]\n1", StringComparison.Ordinal)
            .Replace("100\n[/int data]", "40 3 1034 180 100 100\n[/int data]", StringComparison.Ordinal));
    private static readonly ILocalQuestCatalog ArrivalCatalog = new LocalGameplayRulesTests.QuestCatalog(ArrivalRange) { Award = 0 };

    internal static IEnumerable<(string, Func<Task>)> RangeCases()
    {
        yield return ("110CN production town route saves arrival on unchanged reports and C33 only sends its ACK", Client110RangeSamePosition);
        yield return ("110CN production town bootstrap restores a saved arrival after the active quest list", Client110RangeTownSync);
        yield return ("110CN production town replays recover only stored arrival after the recovery barrier", Client110RangeReplay);
        yield return ("Town range real TCP early33 then35 or623 saves arrival once and claims after leaving without full projection loops", RangeMotionTcp);
        yield return ("Town range real TCP reconnect and server restart retain arrival proof without sending duplicate progress", RangeRestartTcp);
        yield return ("Town range MySQL exact bounds regions stale objective hash and forged zero never grant an unproven claim", RangeRefusals);
        yield return ("Town range MySQL prepared disposal cancellation and prepare or pre-COMMIT failure roll back both position and proof", RangeTransactions);
        yield return ("Town range real TCP replacement owner disposes its predecessor arrival and alone commits the next progress", RangeOwnerReplacement);
    }

    private static LocalTownRoutes RangeRoutes()
    {
        const string empty = "[town movable area]\n[/town movable area]";
        var towns = new Dictionary<ushort, string>
        {
            [38] = "[area]\n0 `map/range/outdoor.map`\n[/area]\n[area]\n1 `map/range/seria_room.map`\n`[gate]` 450 234\n[/area]",
            [40] = "[area]\n1 `map/range/other_area.map`\n[/area]\n[area]\n3 `map/range/goal.map`\n[/area]",
            [39] = "[area]\n3 `map/range/other_town.map`\n[/area]"
        };
        return LocalTownRoutes.ParseCatalog(towns, new Dictionary<string, string>
        {
            ["map/range/outdoor.map"] = "[town movable area]\n0 0 0 0 38 1\n[/town movable area]",
            ["map/range/seria_room.map"] = "[town movable area]\n858 103 30 300 38 0 433 311 0 0 40 3 859 219 0 0 -1 -1\n[/town movable area]",
            // The street supplies its own Seria door centre. It deliberately
            // stays outside3160's1034..1133 range until the motion under test.
            ["map/range/goal.map"] = "[town movable area]\n839 209 40 20 38 1\n[/town movable area]",
            ["map/range/other_area.map"] = empty, ["map/range/other_town.map"] = empty
        });
    }

    private static LocalGameplayProfile PendingRange(LocalActiveQuest? active = null) =>
        new([], new(0, 13, 0, 0, 156, 156, 0, 100, 80), LocalQuestState.Empty with
        { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3160, active ?? new(ArrivalRange.Hash, [1], ImmutableHashSet<string>.Empty)) }, true);

    private static byte[] RangeCallback() => Convert.FromHexString("2100580C0000");
    private static byte[] RangeClaim() => Convert.FromHexString("2200580CFFFF0100FFFF");
    private static bool Arrival(LocalCharacter c) => c.Gameplay.Quests.Active.TryGetValue(3160, out var active) && LocalQuestTownRange.HasArrival(active, ArrivalRange);

    private static async Task RangeMotionTcp()
    {
        foreach (ushort opcode in new ushort[] { 35, 623 })
        {
            await using var f = await RangeFixture.Create(); using var client = await f.Ready("ARRIVAL" + opcode);
            var before = f.State.Selected!;
            await LocalEntryTests.Send(client, 33, RangeCallback(), 380);
            Check.Bytes(Convert.FromHexString("01580C01000000"), (await LocalEntryTests.ReadExpected(client, 1, 33, 380)).Body);
            await Heartbeat(client, 381); Check.True(!Arrival(f.State.Selected!));
            Check.Equal(1u, f.State.Selected!.Gameplay.Quests.Active[3160].Remaining.Single());
            Check.Equal(before.Revision, f.State.Selected.Revision);
            long revision = f.State.Selected.Revision;
            await LocalEntryTests.Send(client, opcode, opcode == 35 ? LocalEntryTests.Position(1101, 219, 8, 100) : MotionBody(1101, 219, 8, 100), 382);
            await ReadRangeArrival(client, 382); await Heartbeat(client, 383);
            RangePosition(f.State.Selected!, 40, 3, 1101, 219, revision + 1, arrived: true);
            RangePosition((await f.Store.ReadLocalEntryAsync(f.State.OwnerGuid, f.State.Epoch, default)).Selected!, 40, 3, 1101, 219, revision + 1, arrived: true);
            Check.Equal(1, f.Boundary.ArrivalCommits); Check.Equal(1, f.State.Selected!.Gameplay.Quests.Active[3160].Receipts.Count);
            await LocalEntryTests.Send(client, opcode, opcode == 35 ? LocalEntryTests.Position(1101, 219, 8, 100) : MotionBody(1101, 219, 8, 100), 384);
            await Heartbeat(client, 385);
            await LocalEntryTests.Send(client, opcode, opcode == 35 ? LocalEntryTests.Position(1200, 219, 8, 100) : MotionBody(1200, 219, 8, 100), 386);
            await Heartbeat(client, 387);
            Check.True(!LocalQuestTownRange.InRange(f.State.Selected!, ArrivalRange)); Check.True(Arrival(f.State.Selected!));
            Check.Equal(0u, LocalQuestsRules.Remaining(f.State.Selected!, await f.Store.ReadAssetsAsync(f.State, default), ArrivalRange, ArrivalCatalog));
            AssertRangePackets(f, [382, 384, 386], 382);
            await ClaimRange(client, 388); await Heartbeat(client, 389);
            Check.Equal((byte)1, f.State.Selected!.Gameplay.Quests.Cleared[3160]); Check.True(!f.State.Selected.Gameplay.Quests.Active.ContainsKey(3160));
            Check.Equal(0u, f.State.Selected.Gameplay.Progression.Experience);
            var assets = await f.Store.ReadAssetsAsync(f.State, default); Check.Equal(1, assets.Receipts.Count); Check.True(assets.Receipts["quest:3160"].Grants.IsEmpty);
            Check.Equal((ushort)1200, f.State.Selected.X); Check.Equal((ushort)219, f.State.Selected.Y);
        }
    }

    private static async Task RangeRestartTcp()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        MySqlStorageState prior; ushort id; byte[] gameplay; long revision;
        await using (var f = await RangeFixture.Create(database))
        {
            using (var client = await f.Ready("RANGERESTART"))
            {
                id = f.State.Selected!.Id;
                await LocalEntryTests.Send(client, 35, LocalEntryTests.Position(1101, 219, 8, 100), 400); await ReadRangeArrival(client, 400);
                await LocalEntryTests.Send(client, 35, LocalEntryTests.Position(1200, 219, 8, 100), 401); await Heartbeat(client, 402);
                gameplay = await GameplayRow(database,id); revision = f.State.Selected!.Revision;
            }
            await Check.Eventually(() => f.Server.ActiveConnections == 0);
            using var reconnected = await OpenRange(f); await EnterRange(reconnected, id, 1200);
            Check.Bytes(gameplay, await GameplayRow(database,id)); Check.Equal(revision+3, f.State.Selected!.Revision); Check.True(Arrival(f.State.Selected));
            await LocalEntryTests.Send(reconnected, 35, LocalEntryTests.Position(1200, 219, 8, 100), 403); await Heartbeat(reconnected, 404);
            Check.Equal(0, f.Sink.Traces.Count(t => t.Outcome == "Sent" && t.Opcode == 33 && Sequence(t.Raw) == 403));
            gameplay = await GameplayRow(database,id); revision = f.State.Selected!.Revision;
            prior=await ReadStorageState(database);
        }
        await using (var restarted = await RangeFixture.Create(database,prior:prior))
        {
            Check.Equal(prior.WriterGeneration+1,restarted.Lease.Generation);
            using var client = await OpenRange(restarted); await EnterRange(client, id, 1200);
            Check.Bytes(gameplay, await GameplayRow(database,id)); Check.Equal(revision+3, restarted.State.Selected!.Revision); Check.True(Arrival(restarted.State.Selected));
            await LocalEntryTests.Send(client, 623, MotionBody(1200, 219, 8, 100), 405); await Heartbeat(client, 406);
            Check.Equal(0, restarted.Sink.Traces.Count(t => t.Outcome == "Sent" && t.Opcode == 33 && Sequence(t.Raw) == 405));
            await ClaimRange(client, 407); await Heartbeat(client, 408);
            Check.Equal((byte)1, restarted.State.Selected!.Gameplay.Quests.Cleared[3160]);
        }
        await AssertReleased(database);
    }

    private static async Task RangeRefusals()
    {
        foreach (var (town, area, x, y, inside) in new (ushort, ushort, ushort, ushort, bool)[]
        {
            (40,3,1034,180,true),(40,3,1133,279,true),(40,3,1033,219,false),(40,3,1134,219,false),
            (40,3,1101,179,false),(40,3,1101,280,false),(40,1,1101,219,false),(39,3,1101,219,false)
        })
        {
            await using var f = await RangeDirect.Create(new(town, area, 859, 219, 5));
            long revision = f.Account.Selected!.Revision;
            await f.Move(x, y); RangePosition(f.Account.Selected!, town, area, x, y, revision + 1, inside);
            if (!inside) await f.RejectClaim();
        }
        foreach (var active in new[] { new LocalActiveQuest(new string('B', 64), [1], ImmutableHashSet<string>.Empty),
                     new LocalActiveQuest(ArrivalRange.Hash, [0], ImmutableHashSet<string>.Empty) })
        {
            await using var f = await RangeDirect.Create(new(40, 3, 1200, 219, 5), active);
            Check.True(!Arrival(f.Account.Selected!)); await f.RejectClaim();
        }
    }

    private static async Task RangeTransactions()
    {
        await using (var f = await RangeDirect.Create())
        {
            string before = await RangeFacts(f.Database); long revision = f.Account.Selected!.Revision;
            var effect = await f.Entry.ExecuteAsync(new LocalPositionCommand(1101, 219, 8), f.Context(), default);
            Check.True(effect.Prepared is not null);
            using (effect.Prepared!)
            {
                var proposed = ((LocalEntryOutcome)effect.Prepared!.Success.Outcome!).State.Selected!;
                RangePosition(proposed, 40, 3, 1101, 219, revision + 1, true); Check.Equal(before, await RangeFacts(f.Database));
            }
            Check.Equal(before, await RangeFacts(f.Database)); Check.True(!Arrival(f.Account.Selected!));
            int disposed = f.Boundary.DisposedArrivals; f.Boundary.Arm(); using var canceled = new CancellationTokenSource();
            var pending = f.Entry.ExecuteAsync(new LocalPositionCommand(1101, 219, 8), f.Context(), canceled.Token).AsTask();
            await f.Boundary.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); canceled.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async () => await pending);
            Check.Equal(disposed + 1, f.Boundary.DisposedArrivals); Check.Equal(before, await RangeFacts(f.Database));
        }
        foreach (string failure in new[] { "Prepare", "Commit" })
        {
            await using var f = await RangeDirect.Create(); string before = await RangeFacts(f.Database);
            await InstallWriteFault(f.Database,f.Boundary.CommitFault,failure,"NEW.gameplay_json <> OLD.gameplay_json");
            var effect = await f.Entry.ExecuteAsync(new LocalPositionCommand(1101, 219, 8), f.Context(), default);
            if (failure == "Commit")
            {
                Check.True(effect.Prepared is not null); using var prepared = effect.Prepared!;
                RangePosition(((LocalEntryOutcome)prepared.Success.Outcome!).State.Selected!, 40, 3, 1101, 219, f.Account.Selected!.Revision + 1, true);
                effect = prepared.Commit() ?? throw new InvalidOperationException("Failed arrival commit lost its failure outcome");
            }
            var outcome = (LocalEntryOutcome)effect.Outcome!; Check.Equal(LocalEntryStatus.PersistenceFailure, outcome.Status);
            Check.Equal(failure, outcome.FailurePhase); Check.Equal(before, await RangeFacts(f.Database)); Check.True(!Arrival(f.Account.Selected!));
            if (failure == "Commit")
            {
                await AssertCommitDiscarded(f.Database,f.Boundary.CommitFault);
                await f.Move(1101,219);
                Check.Equal(1L,await Scalar(f.Database,"SELECT COUNT(*) FROM town_fault_witness"));
            }
        }
    }

    private static async Task RangeOwnerReplacement()
    {
        await using var f = await RangeFixture.Create(ignoreCancellation: true); using var old = await f.Ready("RANGEOWNER");
        ushort id = f.State.Selected!.Id; var owner = f.Owner; var previous = f.State; string before = await RangeFacts(f.Database);
        f.Boundary.Arm(); await LocalEntryTests.Send(old, 35, LocalEntryTests.Position(1101, 219, 8, 100), 430);
        await f.Boundary.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); using var replacement = await Client(f.Server.GamePort);
        try
        {
            await Check.Eventually(() => !owner.Snapshot.Active); Check.True(!owner.Completion.IsCompleted);
            Check.Equal(before, await RangeFacts(f.Database));
        }
        finally { f.Boundary.Release.TrySetResult(); }
        await LocalEntryTests.ReadLogin(replacement, f.Server.GamePort); await EnterRange(replacement, id, 859);
        var loginFacts=JsonSerializer.Deserialize<JsonElement[][]>(before)!;
        loginFacts[0][7]=JsonSerializer.SerializeToElement(previous.Selected!.Revision+2);
        Check.True(f.State.Epoch > previous.Epoch);Check.Equal(JsonSerializer.Serialize(loginFacts),await RangeFacts(f.Database));Check.True(!Arrival(f.State.Selected!));
        Check.Equal(previous.Selected.RoomReturnPoint,f.State.Selected!.RoomReturnPoint);
        Check.Equal(0, f.Boundary.ArrivalCommits); Check.Equal(1, f.Boundary.DisposedArrivals);
        Check.Equal(0, f.Sink.Traces.Count(t => t.Outcome == "Sent" && t.Opcode == 33 && Sequence(t.Raw) == 430));
        await LocalEntryTests.Send(replacement, 35, LocalEntryTests.Position(1101, 219, 8, 100), 431); await ReadRangeArrival(replacement, 431); await Heartbeat(replacement, 432);
        Check.True(Arrival(f.State.Selected!)); Check.Equal(1, f.Boundary.ArrivalCommits); AssertRangePackets(f, [430, 431], 431);
    }

    private static async Task ReadRangeArrival(System.Net.Sockets.Socket client, ushort sequence) =>
        Check.Bytes(Convert.FromHexString("01580C00000000"), (await LocalEntryTests.ReadExpected(client, 1, 33, sequence)).Body);
    private static void AssertRangePackets(RangeFixture f, ushort[] sequences, ushort arrival)
    {
        var sent = f.Sink.Traces.Where(t => t.Outcome == "Sent" && sequences.Contains(Sequence(t.Raw))).ToArray();
        Check.Equal(1, sent.Length);
        Check.True(sent.All(t => t.Class == 1 && t.Opcode == 33 && Sequence(t.Raw) == arrival), "Movement must emit only its first native range33; no ACK or561/21/356 projection");
    }
    private static async Task<System.Net.Sockets.Socket> OpenRange(RangeFixture f)
    { var client = await Client(f.Server.GamePort); await LocalEntryTests.ReadLogin(client, f.Server.GamePort); return client; }
    private static async Task EnterRange(System.Net.Sockets.Socket client, ushort id, ushort x)
    {
        await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
        await LocalEntryTests.Send(client,1418,[],378);await ReadRoomReturn(client,378,id,859,219,town:40,area:3);
        if(x!=859){await LocalEntryTests.Send(client,35,LocalEntryTests.Position(x,219,8,100),379);await Heartbeat(client,380);}
    }
    private static async Task ClaimRange(System.Net.Sockets.Socket client, ushort sequence)
    {
        await LocalEntryTests.Send(client, 34, RangeClaim(), sequence);
        Check.Bytes(Convert.FromHexString("01580C0000000000000000"), (await LocalEntryTests.ReadExpected(client, 1, 34, sequence)).Body);
        Check.Bytes([0, 0, 0, 0], (await LocalEntryTests.ReadExpected(client, 0, 561, sequence)).Body);
        await LocalEntryTests.ReadExpected(client, 0, 21, sequence);
        var cleared=await LocalEntryTests.ReadExpected(client,0,356,0);Check.True(cleared.Compressed);
        byte[] flags=Compression.Expand(cleared.Body);Check.Equal(30004,flags.Length);
        Check.Equal(30000u,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(flags));Check.Equal((byte)1,flags[3164]);
        await LocalEntryTests.ReadExpected(client, 0, 19, sequence); await LocalEntryTests.ReadExpected(client, 0, 2, sequence);
    }
    private static void RangePosition(LocalCharacter c, ushort town, ushort area, ushort x, ushort y, long revision, bool arrived)
    {
        Check.Equal(town, c.Town); Check.Equal(area, c.Area); Check.Equal(x, c.X); Check.Equal(y, c.Y); Check.Equal(revision, c.Revision);
        Check.Equal(arrived, Arrival(c)); Check.Equal(arrived ? 0u : 1u, c.Gameplay.Quests.Active[3160].Remaining.Single());
    }
    private static Task<string> RangeFacts(MySqlTestDatabase database)=>ReadRows(database,"""
        SELECT town,area,x,y,direction,state,wire_tail,revision,gameplay_json,r.receipts_json,gold,coin
        FROM local_entry_characters c LEFT JOIN local_character_receipts r ON r.character_id=c.id ORDER BY id
        """);
    private static async Task SeedRange(MySqlTestDatabase database, ushort id, LocalTownPoint point, LocalActiveQuest? active = null)
    {
        await using var db = await OpenDatabase(database); using var command = db.CreateCommand();
        command.CommandText = "UPDATE local_entry_characters SET level=25,town=@town,area=@area,x=@x,y=@y,direction=@direction,state=0,gameplay_json=@gameplay WHERE id=@id";
        command.Parameters.AddWithValue("@town", point.Town); command.Parameters.AddWithValue("@area", point.Area);
        command.Parameters.AddWithValue("@x", point.X); command.Parameters.AddWithValue("@y", point.Y); command.Parameters.AddWithValue("@direction", point.Direction);
        command.Parameters.AddWithValue("@gameplay", JsonSerializer.SerializeToUtf8Bytes(PendingRange(active))); command.Parameters.AddWithValue("@id", id);
        Check.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private sealed class ArrivalBoundary(ILocalEntryStore inner, bool ignoreCancellation = false) : ILocalEntryStore
    {
        private int _armed, _commits, _disposed;
        public PreparedCommitFault CommitFault {get;}=new();
        public int ArrivalCommits => Volatile.Read(ref _commits);
        public int DisposedArrivals => Volatile.Read(ref _disposed);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Arm() => Interlocked.Exchange(ref _armed, 1);
        public Task InitializeLocalEntryAsync(CancellationToken token) => inner.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token) => inner.ReadLocalEntryAsync(owner, epoch, token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) => inner.PrepareLoginAsync(owner, token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token) => inner.PrepareCreateAsync(expected, name, template, created, token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken token) => inner.PrepareSaveAsync(expected, next, releaseOwner, token);
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => inner.ReleaseOwnerAsync(owner, token);
        public async ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, ImmutableArray<LocalQuestDefinition> definitions, CancellationToken token)
        {
            var write = new ArrivalWrite(await inner.PrepareTownArrivalAsync(expected, next, definitions, token), this);
            try
            {
                if (Interlocked.Exchange(ref _armed, 0) == 1)
                { Entered.TrySetResult(); if (ignoreCancellation) await Release.Task; else await Release.Task.WaitAsync(token); }
                return CommitFault.Wrap(write);
            }
            catch { write.Dispose(); throw; }
        }
        private sealed class ArrivalWrite(IPreparedLocalEntryWrite inner, ArrivalBoundary owner) : IPreparedLocalEntryWrite
        {
            private int _once;
            public LocalAccountSnapshot Proposed => inner.Proposed;
            public void Commit() { inner.Commit(); Interlocked.Increment(ref owner._commits); }
            public void Dispose() { if (Interlocked.Exchange(ref _once, 1) == 0) { try { inner.Dispose(); } finally { Interlocked.Increment(ref owner._disposed); } } }
        }
    }

    private sealed class RangeFixture : IAsyncDisposable
    {
        public required MySqlStateStore Store { get; init; }
        public required MySqlWriteLease Lease { get; init; }
        public required ArrivalBoundary Boundary { get; init; }
        public required TcpServer Server { get; init; }
        public required LocalEntryModule Module { get; init; }
        public required DiagnosticTap Sink { get; init; }
        public required MySqlTestDatabase Database { get; init; }
        public required bool OwnsDatabase { get; init; }
        public required string TraceDirectory { get; init; }
        public ConcurrentQueue<GameSession> Owners { get; } = new();
        public GameSession Owner => Owners.Last(owner => owner.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot State => Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<RangeFixture> Create(MySqlTestDatabase? database=null,bool ignoreCancellation=false,MySqlStorageState? prior=null)
        {
            string directory = Path.Combine(Program.Work, "town-range-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
            bool ownsDatabase=database is null;
            var target=database??await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            RangeFixture? f=null;
            try
            {
                lease=await AcquireTownLease(target,prior);
                var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
                var boundary = new ArrivalBoundary(store, ignoreCancellation); var sink = new DiagnosticTap(Path.Combine(directory, "frames.jsonl"), null);
                TcpServer? server = null;
                var module = new LocalEntryModule(boundary, Encoding.UTF8.GetBytes(SyntheticChannelScript), () => server!.GamePort);
                var quests = new LocalQuestsModule(ArrivalCatalog, (_, _, _, _, _) => ValueTask.CompletedTask);
                server = new(new() { ChannelPort = 0, GamePort = 0, ReceiveQueueCapacity = 1, SendQueueCapacity = 1, SessionQueueCapacity = 1 },
                    RouteRegistry.Foundation(quests.Routes(module.Routes()), preserveEntryEvidence: false), sink, NullLogger.Instance,
                    () => { var session = new GameSession(1, new ChannelEntryExecutor(new LocalQuestsExecutor(store, ArrivalCatalog,
                        new LocalGameplayRulesTests.ProgressionCatalog(), _ => null, new LocalEntryExecutor(boundary, new LocalEntryTests.SyntheticTemplates(), RangeRoutes(), quests: ArrivalCatalog))));
                        f!.Owners.Enqueue(session); return session; }, module);
                f = new() { Store=store, Lease=lease, Boundary=boundary, Server=server, Module=module, Sink=sink,
                    Database=target, OwnsDatabase=ownsDatabase, TraceDirectory=directory };
                await server.StartAsync();
                return f;
            }
            catch
            {
                if(f is not null)await f.DisposeAsync();
                else await DisposeStorage(lease,target,ownsDatabase);
                throw;
            }
        }
        public async Task<System.Net.Sockets.Socket> Ready(string name)
        {
            ushort id; using (var initial = await OpenRange(this)) { id = await CreateReady(initial, name); }
            await Check.Eventually(() => Server.ActiveConnections == 0); await SeedRange(Database, id, new(40, 3, 859, 219, 5));
            var client = await OpenRange(this); try { await EnterRange(client, id, 859); return client; } catch { client.Dispose(); throw; }
        }
        public async ValueTask DisposeAsync()
        {
            Boundary.Release.TrySetResult();
            try
            {
                try { await Server.DisposeAsync(); } finally { Module.Dispose(); await Sink.DisposeAsync(); }
                Check.True(Owners.All(owner => owner.Completion.IsCompleted && !owner.Snapshot.Active));
                await File.WriteAllTextAsync(Path.Combine(TraceDirectory,"range-receipt.json"),JsonSerializer.Serialize(new
                { Program.Build, Boundary.ArrivalCommits, Boundary.DisposedArrivals, Database=Database.Schema, Lease.Generation,
                    Facts=await RangeFacts(Database), ClientUI="NOT_OBSERVED", Resource="Synthetic3160 range/catalog", PlayerDatabase="NOT_USED" }));
            }
            finally{await DisposeStorage(Lease,Database,OwnsDatabase);}
        }
    }

    private sealed class RangeDirect : IAsyncDisposable
    {
        public required MySqlStateStore Store { get; init; }
        public required MySqlWriteLease Lease { get; init; }
        public required ArrivalBoundary Boundary { get; init; }
        public required MySqlTestDatabase Database { get; init; }
        public required LocalAccountSnapshot Account { get; set; }
        public required LocalAssetsSnapshot Assets { get; set; }
        public LocalEntryExecutor Entry => new(Boundary, new LocalEntryTests.SyntheticTemplates(), RangeRoutes(), quests: ArrivalCatalog);
        public CommandContext Context() => new(Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), Account).Add(typeof(LocalAssetsSnapshot), Assets)));
        public static async Task<RangeDirect> Create(LocalTownPoint? point = null, LocalActiveQuest? active = null,
            Guid? owner = null, LocalEntryPhase phase = LocalEntryPhase.TownReady)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            try
            {
                lease=await AcquireTownLease(database,null);
                var store=new MySqlStateStore(lease);
                await store.InitializeLocalEntryAsync(default);
                var account=await MySqlLocalEntryTests.Roster(store,owner??Guid.NewGuid());
                account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"RangeDirect",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default));
                await SeedRange(database, account.Characters.Single().Id, point ?? new(40, 3, 859, 219, 5), active);
                account = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, default);
                account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,account with
                    {Phase=phase,Selected=account.Characters.Single()},false,default));
                return new() { Store=store, Lease=lease, Boundary=new(store), Database=database,
                    Account=account, Assets=await store.ReadAssetsAsync(account,default) };
            }
            catch
            {
                await DisposeStorage(lease,database,ownsDatabase:true);
                throw;
            }
        }
        public async Task Move(ushort x, ushort y)
        {
            var effect = await Entry.ExecuteAsync(new LocalPositionCommand(x, y, 8), Context(), default); using var prepared = effect.Prepared;
            Check.True(prepared is not null); var outcome = (LocalEntryOutcome)prepared!.Success.Outcome!; Check.True(prepared.Commit() is null);
            Check.Equal(LocalEntryStatus.PositionSaved, outcome.Status); Account = outcome.State; Assets = await Store.ReadAssetsAsync(Account, default);
            var saved = (await Store.ReadLocalEntryAsync(Account.OwnerGuid, Account.Epoch, default)).Selected!;
            RangePosition(saved, Account.Selected!.Town, Account.Selected.Area, x, y, Account.Selected.Revision, Arrival(Account.Selected));
        }
        public async Task RejectClaim()
        {
            string before = await RangeFacts(Database); var executor = new LocalQuestsExecutor(Store, ArrivalCatalog,
                new LocalGameplayRulesTests.ProgressionCatalog(), _ => null, new FoundationExecutor());
            var effect = await executor.ExecuteAsync(new LocalQuestCompleteCommand(3160), Context(), default);
            Check.True(effect.Prepared is null); var outcome = (LocalGameplayOutcome)effect.Outcome!;
            Check.Equal(LocalGameplayStatus.Rejected, outcome.Result); Check.True(outcome.StateChanges.IsEmpty); Check.Equal(before, await RangeFacts(Database));
        }
        public async ValueTask DisposeAsync()
        {
            Boundary.Release.TrySetResult();
            try{await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);}
            finally{await DisposeStorage(Lease,Database,ownsDatabase:true);}
        }
    }
}
