using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryHostTests
{
    private const uint LoginLightSword = 101040193;

    private static async Task ActualLoginSkillOrder()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        using var effective = EffectiveConfiguration.Load(Program.Root);
        using var resources = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var items = new LocalPvfItemTemplates(resources);
        items.Prepare([LoginLightSword]);
        var weapon = items.Get(LoginLightSword) ?? throw new InvalidDataException("The PVF light sword is missing.");
        Check.True(weapon.WeaponQualification.Verified);
        ushort skill = weapon.WeaponQualification.Jobs.Single(row => row.Job == 0).Skill;
        var locks = Enumerable.Repeat((byte)255, 512).ToArray();
        locks[186] = locks[187] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(locks.AsSpan(256), skill);
        var characterTemplates = new LocalCharacterTemplates(resources);
        characterTemplates.Prepare();

        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var storage = await PrepareHostStorage(fixture, Hash(effective.PvfPath), token);
        long generation = storage.BootstrapGeneration + 1;
        await using (var lease = await MySqlWriteLease.AcquireAsync(fixture.Factory, storage.DatabaseId, token))
        {
            Check.Equal(generation, lease.Generation);
            var store = new MySqlStateStore(lease);
            await SeedLightSword(store, fixture.Factory, characterTemplates.Get(0)!, weapon, skill, locks, token);
        }

        string root = Path.Combine(Program.Work, "login order host");
        string channelScript = Path.GetFullPath(effective.Settings["Gameplay:ChannelScript"]!, Program.Root);
        var (_, stop) = PrepareEntryHostRoot(root, storage, channelScript, effective.PvfPath, effective.PvfProbe, effective.ClientProfilePath);
        using var host = BatTests.Start(Path.Combine(root, "START_SERVER.bat"),
            FormattableString.Invariant($"--expected-storage {storage.DatabaseId:D} {generation}"), root, storage.Environment);
        var output = new ConcurrentQueue<string>();
        Task capture = Capture(host.StandardOutput, output);
        Task<string> errors = host.StandardError.ReadToEndAsync();
        try
        {
            while (!output.Any(line => line.Contains("FoundationReady", StringComparison.Ordinal)))
            {
                if (host.HasExited)
                    throw new InvalidOperationException(storage.Safe(string.Join('\n', output) + await errors));
                await Task.Delay(50, token);
            }
            using var ready = JsonDocument.Parse(await File.ReadAllBytesAsync(ClientLaunchPreparation.ReadyPath(root), token));
            Check.Equal(storage.DatabaseId, ready.RootElement.GetProperty("DatabaseId").GetGuid());
            Check.Equal(storage.PvfSha256, ready.RootElement.GetProperty("PvfSha256").GetString());
            Check.Equal(Program.Build.HostOutputAssemblies.Single(row => row.Project == "Serve100.Host").Sha256,
                ready.RootElement.GetProperty("HostSha256").GetString());
            int port = ready.RootElement.GetProperty("GamePort").GetInt32();
            Check.True(port > 0 && port != 10019);

            using (var first = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                await ReadNativeLogin(first, port);
                LocalEntryTests.AssertRoster(await AnnualRoster(first), 1, "LOGINSWORD");
                await AssertLoginGearOrder(first, 143, 10, skill, locks);
                await LocalEntryTests.Send(first, 7, [], 20);
                await ReadLoginReply(first, 7, 20);
                await AssertLoginGearOrder(first, 120, 30, skill, locks);
                await LocalEntryTests.Send(first, 3, [0], 40);
                await ReadLoginReply(first, 3, 40);
            }
            using var reconnect = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await ReadNativeLogin(reconnect, port);
            LocalEntryTests.AssertRoster(await AnnualRoster(reconnect), 1, "LOGINSWORD");
            await AssertLoginGearOrder(reconnect, 120, 10, skill, locks);
            await LocalEntryTests.Send(reconnect, 3, [0], 20);
            await ReadLoginReply(reconnect, 3, 20);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Login projection failed before cleanup, pid={Environment.ProcessId}, UTC={DateTimeOffset.UtcNow:O}, stop requested={File.Exists(stop)}, Host exited={host.HasExited}. {error}");
            throw;
        }
        finally
        {
            if (!host.HasExited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stop)!);
                await File.WriteAllTextAsync(stop, $"login projection test pid={Environment.ProcessId} UTC={DateTimeOffset.UtcNow:O}\n");
                try { await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12)); }
                catch (TimeoutException) { host.Kill(entireProcessTree: true); await host.WaitForExitAsync(); }
            }
            await capture;
            await File.WriteAllLinesAsync(Path.Combine(root, "host.stdout.jsonl"), output.Select(storage.Safe));
            await File.WriteAllTextAsync(Path.Combine(root, "host.stderr.log"), storage.Safe(await errors));
        }
        Check.Equal(0, host.ExitCode);
    }

    private static async Task SeedLightSword(MySqlStateStore store, MySqlConnectionFactory database,
        LocalCharacterTemplate template, LocalItemTemplate weapon, ushort skill, byte[] locks, CancellationToken token)
    {
        LocalAccountSnapshot account;
        using (var login = await store.PrepareLoginAsync(Guid.NewGuid(), token))
        { login.Commit(); account = login.Proposed; }
        using (var list = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, token))
        { list.Commit(); account = list.Proposed; }
        template = template with { Gameplay = template.Gameplay with { Skills = [new(skill, 1, 102)], CommandLocks = [.. locks] } };
        using (var create = await store.PrepareCreateAsync(account, "LOGINSWORD", template, 1, token))
        { create.Commit(); account = create.Proposed; }
        ushort characterId = account.Characters.Single().Id;
        // Only seed level in this fresh test schema. The real weapon grant and move use normal prepared writes.
        await using (var connection = await database.OpenAsync(token, dedicated: true))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE local_entry_characters SET level=@level WHERE id=@character";
            command.Parameters.AddWithValue("@level", weapon.MinimumLevel);
            command.Parameters.AddWithValue("@character", characterId);
            Check.Equal(1, await command.ExecuteNonQueryAsync(token));
        }
        account = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        using (var select = await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, token))
        { select.Commit(); account = select.Proposed; }
        var before = await store.ReadAssetsAsync(account, token);
        var granted = LocalAssetsRules.PlanGrant(account, before, new LocalAssetGrant(weapon, 1, new(123456, weapon.MaximumDurability)));
        using (var write = await store.PrepareGameplayChangeAsync(account, before, account.Selected!, granted, token))
        { write.Commit(); account = write.ProposedAccount; before = write.ProposedAssets; }
        var sword = before.Weapons.Single();
        var move = new LocalAssetMove(1, 0, sword.Slot, LoginLightSword, 0, 3, 12, 0, 0, uint.MaxValue, 0, 0);
        using (var write = await store.PrepareAssetsAsync(account, before, LocalAssetsRules.Plan(account, before, move).Next, token))
        { write.Commit(); Check.Equal(LoginLightSword, write.ProposedAssets.Equipped!.TemplateId); }
        await store.ReleaseOwnerAsync(account.OwnerGuid, token);
    }

    private static async Task AssertLoginGearOrder(Socket socket, ushort syncOpcode, ushort sequence, ushort skill, byte[] locks)
    {
        await LocalEntryTests.Send(socket, 4, [0, 0], sequence);
        var select = await ReadLoginReply(socket, 4, sequence);
        Check.Equal((byte)1, select.Body[0]);
        sequence++;
        await LocalEntryTests.Send(socket, syncOpcode, syncOpcode == 143 ? new byte[6] : [], sequence);
        await ReadLoginReply(socket, syncOpcode, sequence);
        var frames = new List<WirePacket>();
        ushort barrier = checked((ushort)(sequence + 1));
        await LocalEntryTests.Send(socket, 1715, new byte[17], barrier);
        while (frames.Count < 96)
        {
            var frame = await LocalEntryTests.Read(socket);
            frames.Add(frame);
            if (frame is { Class: 1, Opcode: 1715 } && frame.Sequence == barrier)
                break;
        }
        Check.True(frames[^1].Class == 1 && frames[^1].Opcode == 1715 && frames[^1].Sequence == barrier);
        int lockIndex = frames.FindIndex(frame => frame is { Class: 0, Opcode: 376, Body.Length: 516 });
        int skillIndex = frames.FindIndex(frame => frame is { Class: 0, Opcode: 19 });
        int bagIndex = frames.FindIndex(frame => frame is { Class: 0, Opcode: 13, Body: [0, ..] });
        int wornIndex = frames.FindIndex(frame => frame is { Class: 0, Opcode: 14 } && ContainsLightSword(frame.Body));
        Check.True(lockIndex >= 0 && lockIndex < skillIndex && skillIndex < bagIndex && bagIndex < wornIndex,
            $"C{syncOpcode} must send saved N376 and N19 before ordinary N13/N14. Observed indexes: {lockIndex}, {skillIndex}, {bagIndex}, {wornIndex}.");
        Check.Bytes(locks, frames[lockIndex].Body[4..]);
        var auctionStates = frames.Where(frame => frame is { Class: 0, Opcode: 183 } && frame.Sequence == sequence).ToArray();
        Check.Equal(2, auctionStates.Length);
        Check.Bytes([0, 1], auctionStates[0].Body);
        Check.Bytes([1, 1], auctionStates[1].Body);
        var trees = LengthPrefixedProto(frames[skillIndex].Body).Where(field => field.Number == 2).ToArray();
        Check.Equal(2, trees.Length);
        foreach (var tree in trees)
            Check.True(Proto(tree.Message).Where(field => field.Number == 3).Select(field => Proto(field.Message))
                .Any(row => row.Any(value => value.Number == 2 && value.Scalar == skill) && row.Any(value => value.Number == 3 && value.Scalar > 0)),
                "N19 must include the learned skill required by the projected light sword in both trees.");
        await LocalEntryTests.Send(socket, 120, [], ++barrier);
        await ReadLoginReply(socket, 120, barrier);
    }

    private static bool ContainsLightSword(byte[] body)
    {
        if (body.Length < 3 || body[0] != 3 || body.Length != 3 + BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)) * 153)
            return false;
        for (int offset = 3; offset < body.Length; offset += 153)
            if (BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset)) == 12
                && BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset + 2)) == LoginLightSword)
                return true;
        return false;
    }

    private static async Task<WirePacket> ReadLoginReply(Socket socket, ushort opcode, ushort sequence)
    {
        for (int i = 0; i < 96; i++)
        {
            var frame = await LocalEntryTests.Read(socket);
            if (frame.Class == 1 && frame.Opcode == opcode && frame.Sequence == sequence)
                return frame;
        }
        throw new InvalidDataException($"Missing ACK{opcode} for sequence {sequence}.");
    }
}
