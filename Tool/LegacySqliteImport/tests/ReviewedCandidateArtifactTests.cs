using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.LegacySqliteImport;

internal static class ReviewedCandidateArtifactTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("Cutover candidate pins package bytes, source identity and configured MySQL resources", VerifyAsync);
    }

    private static async Task VerifyAsync()
    {
        string root = Path.Combine(ProtectedSqliteWorkspace.Root, "candidate " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Serve100.Host.dll"] = "synthetic Host",
            ["Serve100.Host.exe"] = "synthetic apphost",
            ["Serve100.Host.deps.json"] = """{"libraries":{"MySqlConnector/2.6.2":{}}}""",
            ["Data/Pvf/Script.pvf"] = "synthetic PVF",
            ["Licenses/MySqlConnector-MIT.txt"] = "synthetic license fixture",
            ["config/server.json"] = """{"Storage":{"Provider":"MySql"}}""",
            ["config/local.example.json"] = """
                {"Storage":{"MySql":{"Database":"","ServerUuid":"","DatabaseId":"",
                "ConnectionStringEnvironmentVariable":"S9A1_MYSQL_RUNTIME_CONNECTION",
                "MaintenanceConnectionStringEnvironmentVariable":"S9A1_MYSQL_MAINTENANCE_CONNECTION"}}}
                """
        };
        string buildId = Guid.NewGuid().ToString("N");
        string commit = new('a', 40);
        string path = Path.Combine(root, "release-manifest.json");
        try
        {
            foreach (var (name, data) in files)
                Write(name, data);
            string sha = Seal();
            using (var verified = await ReviewedCandidateArtifact.OpenAsync(root, sha.ToLowerInvariant(), default))
            {
                var proof = verified.Proof;
                Require(proof.ManifestSha256 == sha && proof.BuildId == buildId && proof.SourceCommit == commit &&
                    proof.HostAssemblySha256 == Hash(files["Serve100.Host.dll"]) && proof.PvfSha256 == Hash(files["Data/Pvf/Script.pvf"]) &&
                    proof.Files == files.Count + 1, "Candidate evidence omitted a verified identity");
                Write("surprise.dll", "extra");
                try
                {
                    verified.RequireCurrentPaths(default);
                    throw new InvalidOperationException("Unexpected file was accepted");
                }
                catch (InvalidDataException) { }
                File.Delete(Path.Combine(root, "surprise.dll"));
            }
            await Reject(new string('0', 64), "reviewed digest");
            Write("Serve100.Host.dll", "tampered same path");
            await Reject(sha, "Serve100.Host.dll");
            Write("Serve100.Host.dll", files["Serve100.Host.dll"]);
            await Reject(Seal("serve100.host.dll"), "duplicate path");
            await Reject(Seal("../escaped.dll"), "invalid or duplicate");
            Write("unrelated.db-wal", "sensitive sidecar fixture");
            await Reject(Seal(), "private");
            File.Delete(Path.Combine(root, "unrelated.db-wal"));

            files["Serve100.Host.deps.json"] = """{"libraries":{"MySqlConnector/2.6.2":{},"Microsoft.Data.Sqlite/10.0.9":{}}}""";
            Write("Serve100.Host.deps.json", files["Serve100.Host.deps.json"]);
            await Reject(Seal(), "dependency graph");
            files["Serve100.Host.deps.json"] = """{"libraries":{"MySqlConnector/2.6.2":{}}}""";
            Write("Serve100.Host.deps.json", files["Serve100.Host.deps.json"]);
            files["config/server.json"] = """{"Storage":{"Provider":"MySql","Database":"old.db"}}""";
            Write("config/server.json", files["config/server.json"]);
            await Reject(Seal(), "configuration template");
        }
        finally { Directory.Delete(root, recursive: true); }

        void Write(string name, string data)
        {
            string output = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, data, new UTF8Encoding(false));
        }

        string Seal(string? extra = null)
        {
            var list = files.Select(pair => new { Path = pair.Key, Bytes = Encoding.UTF8.GetByteCount(pair.Value), SHA256 = Hash(pair.Value) });
            if (extra is not null)
                list = list.Append(new { Path = extra, Bytes = 0, SHA256 = Hash("") });
            string json = JsonSerializer.Serialize(new
            {
                Schema = 1, Rid = "win-x64", SelfContained = true, SourceCommit = commit, SourceDigest = new string('B', 64),
                BuildId = buildId, SourceDirty = false, StorageProvider = "MySql", InitialAccountPolicy = "release-local-account/v1",
                Files = list
            });
            File.WriteAllText(path, json, new UTF8Encoding(false));
            return Hash(json);
        }

        async Task Reject(string expectedSha256, string reason)
        {
            try { using var ignored = await ReviewedCandidateArtifact.OpenAsync(root, expectedSha256, default); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
            throw new InvalidOperationException($"Expected candidate rejection containing {reason}");
        }

        static string Hash(string data) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
