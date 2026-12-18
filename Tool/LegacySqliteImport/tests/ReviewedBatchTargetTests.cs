using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.LegacySqliteImport;

internal static class ReviewedBatchTargetTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("Reviewed import refuses modified or ambiguous target evidence", ReadAsync);
        yield return ("Reviewed import requires literal schema grants and rejects roles or extra privileges", Grants);
    }

    private static async Task ReadAsync()
    {
        const string connectionVariable = "S9A1_REVIEWED_TARGET_TEST_CONNECTION";
        string? previous = Environment.GetEnvironmentVariable(connectionVariable);
        string path = Path.Combine(ProtectedSqliteWorkspace.Root, "review-" + Guid.NewGuid().ToString("N") + ".json");
        Guid server = Guid.NewGuid(), database = Guid.NewGuid();
        string digest = new('A', 64);
        var manifest = new
        {
            Format = "S9A1-ReviewedBatchTarget/v1", ServerUuid = server, Port = 14419,
            Database = "s9a1_review_fixture", DatabaseId = database, Modules = "foundation,local-entry",
            OriginalSha256 = digest, NormalizedSha256 = digest, User = "reviewer", ConnectionVariable = connectionVariable
        };
        string json = JsonSerializer.Serialize(manifest);
        try
        {
            Environment.SetEnvironmentVariable(connectionVariable,
                "Server=127.0.0.1;Port=14419;Database=s9a1_review_fixture;User ID=reviewer;SSL Mode=Required");
            string reviewedHash = Write(json);
            var review = await ReviewedBatchTarget.ReadAsync(path, reviewedHash, default);
            Check(review.Factory.ServerUuid == server && review.Factory.Port == 14419 && review.DatabaseId == database &&
                review.Modules == manifest.Modules && review.OriginalSha256 == digest, "Target review facts were lost");
            await Reject(new string('0', 64), "approved digest");
            await Reject(Write(json.Insert(1, "\"Port\":14419,")), "malformed");
            await Reject(Write(json.Insert(1, "\"Unreviewed\":true,")), "malformed");
            await Reject(Write(json.Replace("\"Port\":14419", "\"Port\":14420", StringComparison.Ordinal)), "reviewed endpoint");
        }
        finally
        {
            Environment.SetEnvironmentVariable(connectionVariable, previous);
            File.Delete(path);
        }

        string Write(string value)
        {
            File.WriteAllText(path, value, new UTF8Encoding(false));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        }

        async Task Reject(string expectedHash, string reason)
        {
            try { await ReviewedBatchTarget.ReadAsync(path, expectedHash, default); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Expected reviewed target rejection containing {reason}");
        }
    }

    private static Task Grants()
    {
        const string account = "reviewer@localhost";
        const string user = " TO `reviewer`@`localhost`";
        const string database = "s9a1_review";
        const string usage = "GRANT USAGE ON *.*" + user;
        const string literal = " ON `s9a1_review`.*" + user;
        const string escaped = " ON `s9a1\\_review`.*" + user;
        const string permission = "GRANT SELECT, INSERT, UPDATE, TRIGGER";
        Check(ReviewedBatchTarget.HasExactGrant([usage, permission + escaped], database, account, false, true), "Escaped scope refused");
        Check(ReviewedBatchTarget.HasExactGrant([permission + literal, usage], database, account, true, true), "Literal scope refused");
        Check(ReviewedBatchTarget.HasExactGrant([usage, "GRANT SELECT, INSERT, UPDATE" + escaped], database, account, false, false),
            "Foundation-only scope refused");
        Check(!ReviewedBatchTarget.HasExactGrant([usage, permission + literal], database, account, false, true), "Wildcard scope accepted");
        Check(!ReviewedBatchTarget.HasExactGrant([usage, permission + escaped, "GRANT `role`@`%`" + user], database, account, false, true),
            "Role grant accepted");
        Check(!ReviewedBatchTarget.HasExactGrant([usage, permission + ", DROP" + escaped], database, account, false, true), "DROP accepted");
        Check(!ReviewedBatchTarget.HasExactGrant(["GRANT FILE ON *.*" + user, permission + escaped], database, account, false, true),
            "Global privilege accepted");
        Check(!ReviewedBatchTarget.HasExactGrant([usage, permission + escaped + " WITH GRANT OPTION"], database, account, false, true),
            "GRANT OPTION accepted");
        Check(ReviewedBatchTarget.HasExactGrant([usage, "GRANT SELECT, TRIGGER" + escaped], database, account, false, true, readOnly: true),
            "Restored LocalEntry reader was refused");
        Check(ReviewedBatchTarget.HasExactGrant([usage, "GRANT SELECT" + escaped], database, account, false, false, readOnly: true),
            "Restored Foundation reader was refused");
        Check(!ReviewedBatchTarget.HasExactGrant([usage, permission + escaped], database, account, false, true, readOnly: true),
            "Restore verification accepted a DML grant");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
