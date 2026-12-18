using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF100.CloudLauncher;
using DNF100.Updates;

internal static class DeltaUpdateVerification
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "dnf100-delta-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] original = Enumerable.Range(0, 65536).Select(i => (byte)(i % 251)).ToArray();
            byte[] target = (byte[])original.Clone();
            target[32000] ^= 42;
            string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
            byte[] patch;
            using (var bytes = new MemoryStream())
            {
                using var writer = new BinaryWriter(bytes, Encoding.UTF8, true);
                writer.Write("DNFDLT01"u8);
                writer.Write((long)original.Length); writer.Write((long)target.Length);
                writer.Write(SHA256.HashData(original)); writer.Write(SHA256.HashData(target));
                writer.Write((byte)0); writer.Write(0L); writer.Write(32000);
                writer.Write((byte)1); writer.Write(1); writer.Write(target[32000]);
                writer.Write((byte)0); writer.Write(32001L); writer.Write(target.Length - 32001);
                writer.Write((byte)255);
                patch = bytes.ToArray();
            }
            object Delta(byte[] payload) => new { algorithm = "dnf-copy-v1", baseSize = original.Length, baseSha256 = Hash(original), size = payload.Length, sha256 = Hash(payload) };
            var handler = new Handler();
            void Manifest(object delta) => handler.Manifest = JsonSerializer.Serialize(new { schema = 1, profile = "s9a1-100cn-v1", version = "delta-test", files = new[] { new { path = "Script.pvf", size = target.Length, sha256 = Hash(target), deltas = new[] { delta } } } });
            Manifest(Delta(patch));
            handler.Blobs[Hash(patch)] = patch;
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://fixture.invalid/") };
            var updater = new ClientUpdater(http, root, () => { });
            string path = Path.Combine(root, "Script.pvf");
            await File.WriteAllBytesAsync(path, original);
            using (updater.Acquire()) await updater.UpdateAsync(null, CancellationToken.None);
            check(File.ReadAllBytes(path).SequenceEqual(target) && handler.Requests.SequenceEqual(new[] { Hash(patch) }), "delta reconstructs verified PVF without requesting full file");
            handler.Blobs[Hash(target)] = target;
            async Task Retry(byte[] installed, byte[] advertisedPatch, byte[] servedPatch, string name, string[] expectedRequests)
            {
                await File.WriteAllBytesAsync(path, installed);
                Manifest(Delta(advertisedPatch));
                handler.Blobs[Hash(advertisedPatch)] = servedPatch;
                handler.Requests.Clear();
                using (updater.Acquire()) await updater.UpdateAsync(null, CancellationToken.None);
                check(File.ReadAllBytes(path).SequenceEqual(target) && handler.Requests.SequenceEqual(expectedRequests), name);
            }
            await Retry(Encoding.UTF8.GetBytes("unrecognized local PVF"), patch, patch, "wrong base skips delta and downloads full PVF", [Hash(target)]);
            await Retry(original, patch, new byte[patch.Length], "corrupt patch safely falls back to full PVF", [Hash(patch), Hash(target)]);
            byte[] outOfBounds = (byte[])patch.Clone();
            BitConverter.GetBytes(long.MaxValue).CopyTo(outOfBounds, 89);
            await Retry(original, outOfBounds, outOfBounds, "authenticated patch with out-of-bounds copy safely falls back", [Hash(outOfBounds), Hash(target)]);
            byte[] excessiveOutput = (byte[])patch.Clone();
            BitConverter.GetBytes(int.MaxValue).CopyTo(excessiveOutput, 97);
            await Retry(original, excessiveOutput, excessiveOutput, "patch command and output limits safely fall back", [Hash(excessiveOutput), Hash(target)]);
            byte[] wrongTarget = (byte[])patch.Clone(); wrongTarget[64] ^= 1;
            await Retry(original, wrongTarget, wrongTarget, "patch header identity mismatch safely falls back", [Hash(wrongTarget), Hash(target)]);
            byte[] wrongLiteral = (byte[])patch.Clone(); wrongLiteral[106] ^= 1;
            await Retry(original, wrongLiteral, wrongLiteral, "reconstructed target hash failure safely falls back", [Hash(wrongLiteral), Hash(target)]);
            byte[] truncated = patch[..^2];
            await Retry(original, truncated, truncated, "truncated patch safely falls back", [Hash(truncated), Hash(target)]);
            byte[] trailing = [.. patch, 0];
            await Retry(original, trailing, trailing, "trailing patch bytes safely fall back", [Hash(trailing), Hash(target)]);
            await File.WriteAllBytesAsync(path, original);
            Manifest(Delta(patch)); handler.Blobs[Hash(patch)] = new byte[patch.Length]; handler.Blobs.Remove(Hash(target));
            bool fallbackFailed = false, fallbackReported = false;
            try
            {
                using var lease = updater.Acquire();
                await updater.UpdateAsync(new Progress(value => fallbackReported |= value.Message.StartsWith("差分更新未完成")), CancellationToken.None);
            }
            catch (HttpRequestException) { fallbackFailed = true; }
            check(fallbackFailed && fallbackReported && File.ReadAllBytes(path).SequenceEqual(original), "failed delta and full fallback report error while preserving original PVF");
            handler.Blobs[Hash(target)] = target;
            await File.WriteAllBytesAsync(path, original);
            Manifest(Delta(patch)); handler.Blobs[Hash(patch)] = patch; handler.Requests.Clear();
            int previousTransactions = Directory.EnumerateDirectories(Path.Combine(root, ".dnf100-updates")).Count();
            using (var cancellation = new CancellationTokenSource())
            {
                bool cancelled = false;
                try
                {
                    using var lease = updater.Acquire();
                    await updater.UpdateAsync(new Progress(value => { if (value.Message.StartsWith("正在重建")) cancellation.Cancel(); }), cancellation.Token);
                }
                catch (OperationCanceledException) { cancelled = true; }
                check(cancelled && File.ReadAllBytes(path).SequenceEqual(original) && handler.Requests.SequenceEqual(new[] { Hash(patch) }), "cancelling delta reconstruction preserves original without starting full download");
                check(Directory.EnumerateDirectories(Path.Combine(root, ".dnf100-updates")).Count() == previousTransactions, "cancelled delta leaves no abandoned patch files");
            }

            // A restart deserializes distinct delta arrays in manifest and journal; compare their values.
            var published = JsonSerializer.Deserialize<DNF100.Updates.UpdateManifest>(handler.Manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            string transaction = Guid.NewGuid().ToString("N");
            string state = Path.Combine(root, ".dnf100-updates");
            Directory.CreateDirectory(Path.Combine(state, transaction, "backup"));
            Directory.CreateDirectory(Path.Combine(state, transaction, "staged"));
            File.Move(path, Path.Combine(state, transaction, "backup", "0"));
            await File.WriteAllBytesAsync(path, target);
            await File.WriteAllTextAsync(Path.Combine(state, "pending.json"), JsonSerializer.Serialize(new { schema = 1, transaction, committed = false, manifest = published, changes = new[] { new { file = published.Files[0], hadOriginal = true } } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            handler.Manifest = "";
            using (updater.Acquire()) await updater.UpdateAsync(null, CancellationToken.None);
            check(File.ReadAllBytes(path).SequenceEqual(original), "restart recovers interrupted PVF delta installation with original bytes");

            var validDelta = published.Files[0].Deltas![0];
            foreach (var invalid in new[]
            {
                validDelta with { Algorithm = "unknown" }, validDelta with { BaseSha256 = "../escape" },
                validDelta with { Sha256 = "../escape" }, validDelta with { BaseSize = 0 },
                validDelta with { BaseSize = 4L * 1024 * 1024 * 1024 + 1 }, validDelta with { Size = target.Length },
                validDelta with { Size = 88 }, validDelta with { BaseSha256 = Hash(target) }
            })
            {
                bool rejected = false;
                try { UpdateRules.Validate(published with { Files = [published.Files[0] with { Deltas = [invalid] }] }); }
                catch (InvalidDataException) { rejected = true; }
                check(rejected, "invalid delta metadata rejected: " + JsonSerializer.Serialize(invalid));
            }
            foreach (var invalidFile in new[] { published.Files[0] with { Path = "patch.dll" }, published.Files[0] with { Deltas = Enumerable.Repeat(validDelta, 9).ToArray() } })
            {
                bool rejected = false;
                try { UpdateRules.Validate(published with { Files = [invalidFile] }); } catch (InvalidDataException) { rejected = true; }
                check(rejected, "delta owner and base-count bounds enforced");
            }

            byte[] largeBase = new byte[2 * 1024 * 1024]; new Random(101).NextBytes(largeBase);
            byte[] inserted = [.. largeBase[..100_000], .. Encoding.UTF8.GetBytes("inserted PVF data shifting every subsequent offset"), .. largeBase[100_000..]];
            string basePath = Path.Combine(root, "generator-base");
            string targetPath = Path.Combine(root, "generator-target");
            string patchPath = Path.Combine(root, "generator-patch");
            string outputPath = Path.Combine(root, "generator-output");
            await File.WriteAllBytesAsync(basePath, largeBase); await File.WriteAllBytesAsync(targetPath, inserted);
            var generated = await DeltaPatch.CreateAsync(basePath, targetPath, patchPath, CancellationToken.None);
            var generatedTarget = new UpdateFile("Script.pvf", inserted.Length, Hash(inserted), [generated]);
            await DeltaPatch.ApplyAsync(basePath, patchPath, outputPath, generatedTarget, generated, CancellationToken.None);
            check(File.ReadAllBytes(outputPath).SequenceEqual(inserted) && generated.Size < inserted.Length / 4, "content-defined generator preserves shifted data with small verified delta");
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class Progress(Action<UpdateProgress> action) : IProgress<UpdateProgress>
    { public void Report(UpdateProgress value) => action(value); }

    private sealed class Handler : HttpMessageHandler
    {
        internal string Manifest = "";
        internal readonly Dictionary<string, byte[]> Blobs = [];
        internal readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri!.AbsolutePath.EndsWith("manifest.json"))
                return Task.FromResult(new HttpResponseMessage(Manifest.Length == 0 ? HttpStatusCode.NoContent : HttpStatusCode.OK) { Content = new StringContent(Manifest) });
            string hash = request.RequestUri.Segments[^1];
            Requests.Add(hash);
            return Task.FromResult(Blobs.TryGetValue(hash, out var value)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(value) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
