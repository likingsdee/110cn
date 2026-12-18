using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Diagnostics;
using DNF100.CloudLauncher;

internal static class CloudPipeVerification
{
    internal static async Task VerifyElevatedAsync(string desktopPipe, string nonce)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
            || identity.Owner == identity.User)
            throw new InvalidOperationException("The helper must exercise an elevated token with a different TokenOwner.");
        CloudStartupVerification.Verify(desktopPipe, nonce, true, false);
        string inheritedResult = Path.Combine(AppContext.BaseDirectory, "inherited-" + Guid.NewGuid().ToString("N") + ".txt");
        var arguments = new List<string>();
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            arguments.Add(typeof(CloudPipeVerification).Assembly.Location);
        arguments.AddRange(["--inherited-elevation-client", inheritedResult]);
        var inheritedStart = NativeCloudLaunch.CreateResourceStartInfo(Environment.ProcessPath!, AppContext.BaseDirectory, arguments);
        if (inheritedStart.UseShellExecute || inheritedStart.Verb.Length != 0)
            throw new InvalidOperationException("Game helper must inherit elevation without a shell elevation request.");
        try
        {
            using var inherited = Process.Start(inheritedStart) ?? throw new InvalidOperationException("Inherited helper did not start.");
            using var inheritedDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await inherited.WaitForExitAsync(inheritedDeadline.Token);
            if (inherited.ExitCode != 0 || await File.ReadAllTextAsync(inheritedResult) != "PASS")
                throw new InvalidOperationException("The helper did not inherit the elevated desktop token.");
        }
        finally { if (File.Exists(inheritedResult)) File.Delete(inheritedResult); }

        // An elevated desktop must still grant only its user, not every administrator.
        await using var elevatedDesktop = new CloudAttestation(new("42", DateTimeOffset.UtcNow.AddMinutes(1),
            false, "127.0.0.1", Convert.ToBase64String(new byte[96]), new string('A', 64), CloudDirectPorts.Current));
        using (var probe = new NamedPipeClientStream(".", elevatedDesktop.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await probe.ConnectAsync(timeout.Token);
            var security = probe.GetAccessControl();
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
            if (security.GetOwner(typeof(SecurityIdentifier)) != identity.User
                || rules.Length != 1 || rules[0].IdentityReference != identity.User
                || rules[0].AccessControlType != AccessControlType.Allow
                || rules[0].PipeAccessRights != PipeAccessRights.FullControl)
                throw new InvalidOperationException("Elevated desktop pipe ownership or ACL is not scoped to its user.");
        }

        // Reject an administrator-owned impostor before disclosing the challenge.
        var foreignSecurity = new PipeSecurity();
        foreignSecurity.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        foreignSecurity.SetAccessRuleProtection(true, false);
        foreignSecurity.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        string foreignName = "DNF100.Cloud." + Guid.NewGuid().ToString("N");
        using var foreign = NamedPipeServerStreamAcl.Create(foreignName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, foreignSecurity);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task connection = foreign.WaitForConnectionAsync(deadline.Token);
        bool rejected = false;
        try { CloudStartupVerification.Verify(foreignName, nonce, true, false); }
        catch (UnauthorizedAccessException) { rejected = true; }
        await connection;
        byte[] challenge = new byte[1];
        int received = await foreign.ReadAsync(challenge, deadline.Token);
        if (!rejected || received != 0)
            throw new InvalidOperationException("Foreign pipe owner accepted or challenge disclosed before owner verification.");
    }
}
