using System.Security.Cryptography;
using System.Text;
using DNF100.CloudLauncher;

internal static class RememberedCredentialVerification
{
    internal static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "credentials-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "credential.bin");
        const string origin = "https://cloud.example:7443", account = "Synthetic42", password = "合成 Pass!\"42";
        try
        {
            bool missingParentCleared = true;
            try { new RememberedCredentialStore(Path.Combine(root, "not-created", "credential.bin")).Clear(); }
            catch (IOException) { missingParentCleared = false; }
            check(missingParentCleared, "first opt-out succeeds when no credential directory has been created");
            var store = new RememberedCredentialStore(file);
            check(store.TryRead(origin, account) is null && !File.Exists(file), "remember password defaults to no saved credential");
            store.SaveAuthenticated(origin, account, password);
            check(new RememberedCredentialStore(file).TryRead(origin, account) == password,
                "current-user DPAPI credential survives a store restart");
            byte[] encrypted = File.ReadAllBytes(file);
            check(!Contains(encrypted, Encoding.UTF8.GetBytes(password)) && !Contains(encrypted, Encoding.Unicode.GetBytes(password)),
                "saved credential contains no plaintext password encoding");
            check(encrypted.Length > 32 && encrypted[0] != (byte)'{'
                && !Contains(encrypted, Encoding.UTF8.GetBytes("\"Password\"")),
                "DPAPI output is binary ciphertext rather than a plaintext credential document");
            check(store.TryRead("https://other.example:7443", account) is null
                && store.TryRead("https://cloud.example:7444", account) is null
                && store.TryRead(origin, "Other42") is null && store.TryRead(origin, "synthetic42") is null,
                "saved credential never fills a different gateway origin or account");
            check(store.TryRead("https://CLOUD.example:7443/", account) == password,
                "equivalent HTTPS origin preserves the credential binding");
            int authenticated = 0;
            Action save = () => { authenticated++; store.SaveAuthenticated(origin, account, password); };
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (var session in new[]
            {
                new CloudBackend.LoginSession("", "42", now.AddMinutes(1)),
                new CloudBackend.LoginSession("synthetic-token", "0", now.AddMinutes(1)),
                new CloudBackend.LoginSession("synthetic-token", "42", now)
            })
            {
                bool rejected = false;
                try { CloudBackend.ValidateLoginSession(session, now, save); }
                catch (InvalidOperationException) { rejected = true; }
                check(rejected && authenticated == 0 && store.TryRead(origin, account) == password,
                    "rejected login never saves or erases the prior authenticated credential");
            }
            CloudBackend.ValidateLoginSession(new("synthetic-token", "42", now.AddMinutes(1)), now, save);
            check(authenticated == 1 && store.TryRead(origin, account) == password,
                "successful HTTP authentication saves before native game startup is required");
            store.Clear();
            check(!File.Exists(file) && store.TryRead(origin, account) is null, "unchecking removes the encrypted saved credential immediately");
            store.SaveAuthenticated(origin, account, password);
            File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(64));
            check(store.TryRead(origin, account) is null, "corrupt DPAPI credential safely yields no password");
            File.WriteAllBytes(file, new byte[65537]);
            check(store.TryRead(origin, account) is null, "oversized credential store is refused before decryption");
            store.Clear();
            bool refused = false;
            try { store.SaveAuthenticated("http://cloud.example", account, password); }
            catch (ArgumentException) { refused = true; }
            check(refused && !File.Exists(file), "remembered credentials require a valid HTTPS gateway origin");
        }
        finally
        {
            string resolved = Path.GetFullPath(root);
            if (!resolved.StartsWith(Path.GetFullPath(AppContext.BaseDirectory) + "credentials-", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Credential test cleanup escaped its owned output.");
            Directory.Delete(resolved, true);
        }
    }
    private static bool Contains(byte[] bytes, byte[] value) => bytes.AsSpan().IndexOf(value) >= 0;
}
