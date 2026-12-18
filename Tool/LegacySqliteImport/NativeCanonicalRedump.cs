using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Serve100.LegacySqliteImport;

internal sealed record CanonicalRedumpResult(long Bytes, string Sha256);

internal sealed class NativeCanonicalRedump
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);
    private readonly string executable;
    private readonly string credentialsPath;
    private readonly string user;
    private readonly string host;
    private readonly ReviewedRestoreEvidence evidence;

    internal NativeCanonicalRedump(string mySqlBin, string credentialsPath, string user, string host,
        ReviewedRestoreEvidence evidence)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Canonical native verification requires the Windows MySQL 8.4 tools.");
        string bin = ReviewedRestoreEvidence.RequireRegularPath(mySqlBin, directory: true);
        executable = ReviewedRestoreEvidence.RequireRegularPath(Path.Combine(bin, "mysqldump.exe"), directory: false);
        this.credentialsPath = ReviewedRestoreEvidence.RequireRegularPath(credentialsPath, directory: false);
        this.user = user;
        this.host = host;
        this.evidence = evidence;
    }

    internal async Task<CanonicalRedumpResult> DumpAsync(HeldVerificationConnection held, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Canonical native verification requires the Windows MySQL 8.4 tools.");
        if (!held.Account.StartsWith(user + "@", StringComparison.Ordinal))
            throw new InvalidOperationException("The native redump account differs from the reviewed verification session.");
        using var stage = ProtectedSqliteWorkspace.CreatePrivateDirectory(ProtectedSqliteWorkspace.Root, "s9a1-redump-");
        string options = Path.Combine(stage.Path, "mysql.cnf");
        string export = Path.Combine(stage.Path, "snapshot.sql");
        try
        {
            await WriteAuthOnlyOptionsAsync(options, token);
            await RunAsync(BuildStartInfo(stage.Path, options, export, held), token);
            using var result = File.OpenRead(export);
            return new(result.Length, Convert.ToHexString(await SHA256.HashDataAsync(result, token)));
        }
        finally
        {
            File.Delete(export);
            File.Delete(options);
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task WriteAuthOnlyOptionsAsync(string destination, CancellationToken token)
    {
        using var file = File.OpenRead(credentialsPath);
        _ = ReviewedRestoreEvidence.RequireRegularPath(credentialsPath, directory: false);
        var acl = new FileInfo(credentialsPath).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidDataException("Could not identify the MySQL option file owner.");
        var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.DiscretionaryAcl is null || !owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
            acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .OfType<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                    !owner.Equals(rule.IdentityReference)))
            throw new InvalidDataException("The native redump option file must be owner-only.");
        if (file.Length is <= 0 or > 8192)
            throw new InvalidDataException("The native redump option file has an invalid size.");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, token);
        if (file.ReadByte() != -1)
            throw new InvalidDataException("The native redump option file changed while reading.");
        string authOnly;
        try { authOnly = ParseAuthOnly(StrictUtf8.GetString(bytes), user); }
        catch (DecoderFallbackException) { throw new InvalidDataException("The native redump option file must be UTF-8."); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] staged = StrictUtf8.GetBytes(authOnly);
        try { await output.WriteAsync(staged, token); }
        finally { CryptographicOperations.ZeroMemory(staged); }
    }

    internal static string ParseAuthOnly(string text, string user)
    {
        using var lines = new StringReader(text);
        bool section = false, foundUser = false;
        string? password = null;
        while (lines.ReadLine() is string line)
        {
            string entry = line.Trim();
            if (entry.Length == 0 || entry[0] is '#' or ';')
                continue;
            if (!section && entry == "[client]")
            {
                section = true;
                continue;
            }
            int equals = entry.IndexOf('=');
            if (!section || equals <= 0 || entry.Contains('\0'))
                throw new InvalidDataException("The native redump option file must contain only a client user and password.");
            string key = entry[..equals].TrimEnd();
            string value = entry[(equals + 1)..].TrimStart();
            if (key == "user" && !foundUser && (value == user || value == $"\"{user}\""))
                foundUser = true;
            else if (key == "password" && password is null && value.Length > 0)
                password = value;
            else
                throw new InvalidDataException("The native redump option file must contain only the reviewed user and one password.");
        }
        if (!foundUser || password is null)
            throw new InvalidDataException("The native redump option file is missing the reviewed user or password.");
        return $"[client]\nuser={user}\npassword={password}\n";
    }

    private ProcessStartInfo BuildStartInfo(string directory, string options, string export, HeldVerificationConnection held)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        string? systemRoot = Environment.GetEnvironmentVariable("SystemRoot");
        if (!string.IsNullOrEmpty(systemRoot))
            start.Environment["SystemRoot"] = systemRoot;
        start.Environment["TMP"] = start.Environment["TEMP"] = directory;
        string[] arguments =
        [
            "--defaults-file=" + options, "--no-login-paths", "--protocol=TCP", "--host=" + host,
            "--port=" + evidence.Target.Port.ToString(CultureInfo.InvariantCulture), "--ssl-mode=REQUIRED", "--default-character-set=utf8mb4",
            "--init-command=USE " + ImportTable.Quote(evidence.Target.Database), "--init-command-add=" + ConnectionGuard(evidence, held),
            // mysqldump-primary-key/v1, shared with Backup-MySql.ps1 and Restore-MySqlStandalone.ps1.
            "--single-transaction", "--quick", "--set-gtid-purged=OFF", "--no-tablespaces", "--skip-column-statistics",
            "--hex-blob", "--triggers", "--skip-add-locks", "--skip-add-drop-table", "--skip-lock-tables",
            "--skip-comments", "--skip-dump-date", "--order-by-primary", "--skip-extended-insert",
            "--result-file=" + export, evidence.Target.Database
        ];
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    internal static string ConnectionGuard(ReviewedRestoreEvidence evidence, HeldVerificationConnection held)
    {
        string lockOwner = held.LockOwner.ToString(CultureInfo.InvariantCulture);
        string port = evidence.Target.Port.ToString(CultureInfo.InvariantCulture);
        string databaseId = Convert.ToHexString(evidence.Target.DatabaseId.ToByteArray());
        int formatVersion = evidence.Modules.Split(',').Contains("local-entry",StringComparer.Ordinal) ? 2 : 1;
        // An invalid JSON argument deliberately raises an SQL error on this
        // connection if any observed identity or fence check is false or NULL.
        return $"""
            SET @s9a1_restore_verified = IF(
                BINARY @@server_uuid = {Hex(evidence.Target.ServerUuid.ToString("D"))}
                AND @@port = {port}
                AND BINARY DATABASE() = {Hex(evidence.Target.Database)}
                AND BINARY CURRENT_USER() = {Hex(held.Account)}
                AND CURRENT_ROLE() = 'NONE'
                AND IS_USED_LOCK({Hex(held.LockName)}) = {lockOwner}
                AND EXISTS (SELECT 1 FROM s9a1_storage_state
                    WHERE singleton=1 AND format_version={formatVersion} AND database_id=0x{databaseId}
                      AND BINARY modules={Hex(evidence.Modules)} AND BINARY phase='Validated'
                      AND writer_generation=0 AND writer_connection IS NULL AND write_admission_opened=0),
                1, JSON_EXTRACT(CONCAT('S9A1 restore connection mismatch ', CONNECTION_ID()), '$'))
            """;
    }

    private static string Hex(string value) => "0x" + Convert.ToHexString(StrictUtf8.GetBytes(value));

    private static async Task RunAsync(ProcessStartInfo start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the canonical MySQL redump."); }
        catch (Win32Exception) { throw new InvalidOperationException("Could not start the canonical MySQL redump."); }
        using (process)
        {
            try
            {
                process.StandardInput.Close();
                var drained = Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                    process.StandardError.BaseStream.CopyToAsync(Stream.Null));
                await Task.WhenAll(process.WaitForExitAsync(), drained).WaitAsync(Timeout, token);
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"The canonical MySQL redump or its connection guard failed (exit {process.ExitCode}).");
            }
            catch (TimeoutException) { throw new InvalidOperationException("The canonical MySQL redump timed out."); }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    await process.WaitForExitAsync();
                }
            }
        }
    }
}
