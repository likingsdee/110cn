using System.Buffers.Binary;
using System.Diagnostics;

internal static partial class Program
{
    private static int RunLoaderOptionsTests()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new LoaderException(12, "Loader option tests require Windows x64.");
        int passed = 0;
        void Check(string name, bool condition)
        {
            if (!condition) throw new InvalidDataException($"Loader option self-test failed: {name}");
            passed++;
            Console.WriteLine($"PASS {name}");
        }
        void Reject(string name, int code, Action action)
        {
            try { action(); }
            catch (LoaderException e) when (e.Code == code) { Check(name, true); return; }
            throw new InvalidDataException($"Loader option self-test accepted invalid input: {name}");
        }
        Options manual = Options.Parse([]);
        Check("portable client default uses the loader directory", SamePath(manual.ClientDir, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)));
        string explicitClient = Path.Combine(AppContext.BaseDirectory, "explicit-client");
        Check("explicit client directory overrides the portable default", SamePath(Options.Parse(["--client-dir", explicitClient]).ClientDir, explicitClient));
        Reject("relative client directory", 2, () => Options.Parse(["--client-dir", "relative-client"]));
        Check("manual defaults retain discovery, copy, and log follow", manual.Pid is null && manual.CreatedFileTime is null &&
            !manual.InPlace && !manual.NoFollow && manual.Dll is null && !manual.VerifyOnly);
        string testDll = Path.Combine(AppContext.BaseDirectory, DllName);
        Options automatic = Options.Parse(["--pid", "4294967295", "--created-filetime", "9223372036854775807",
            "--dll", testDll, "--in-place", "--no-follow"]);
        Check("full unsigned PID and signed FILETIME ranges parse without truncation", automatic.Pid == uint.MaxValue && automatic.CreatedFileTime == long.MaxValue);
        Check("automatic in-place and no-follow flags parse", automatic.InPlace && automatic.NoFollow && SamePath(automatic.Dll!, testDll));
        Options staticOnly = Options.Parse(["--verify-only", "--pid", "123", "--created-filetime", "456"]);
        Check("verify-only accepts exact identity without requesting a process", staticOnly.VerifyOnly && staticOnly.Pid == 123 && staticOnly.CreatedFileTime == 456);
        Options exactManual = Options.Parse(["--pid", "123", "--created-filetime", "456"]);
        Check("exact identity also retains default copying and following", !exactManual.NoFollow && !exactManual.InPlace);
        Options inPlaceManual = Options.Parse(["--in-place", "--dll", testDll]);
        Check("in-place can retain manual target discovery and following", inPlaceManual.Pid is null && !inPlaceManual.NoFollow);
        Reject("PID requires FILETIME", 2, () => Options.Parse(["--pid", "123"]));
        Reject("FILETIME requires PID", 2, () => Options.Parse(["--created-filetime", "456"]));
        Reject("zero PID", 2, () => Options.Parse(["--pid", "0", "--created-filetime", "456"]));
        Reject("negative PID", 2, () => Options.Parse(["--pid", "-1", "--created-filetime", "456"]));
        Reject("PID overflow", 2, () => Options.Parse(["--pid", "4294967296", "--created-filetime", "456"]));
        Reject("signed PID text", 2, () => Options.Parse(["--pid", "+123", "--created-filetime", "456"]));
        Reject("PID whitespace", 2, () => Options.Parse(["--pid", " 123", "--created-filetime", "456"]));
        Reject("zero FILETIME", 2, () => Options.Parse(["--pid", "123", "--created-filetime", "0"]));
        Reject("negative FILETIME", 2, () => Options.Parse(["--pid", "123", "--created-filetime", "-1"]));
        Reject("FILETIME overflow", 2, () => Options.Parse(["--pid", "123", "--created-filetime", "9223372036854775808"]));
        Reject("nondecimal FILETIME", 2, () => Options.Parse(["--pid", "123", "--created-filetime", "0x123"]));
        Reject("missing PID value", 2, () => Options.Parse(["--pid"]));
        Reject("missing FILETIME value", 2, () => Options.Parse(["--pid", "123", "--created-filetime"]));
        Reject("duplicate PID", 2, () => Options.Parse(["--pid", "123", "--pid", "123", "--created-filetime", "456"]));
        Reject("duplicate FILETIME", 2, () => Options.Parse(["--pid", "123", "--created-filetime", "456", "--created-filetime", "456"]));
        Reject("duplicate no-follow", 2, () => Options.Parse(["--no-follow", "--no-follow"]));
        Reject("duplicate in-place", 2, () => Options.Parse(["--in-place", "--in-place", "--dll", testDll]));
        Reject("in-place requires explicit DLL", 2, () => Options.Parse(["--in-place"]));
        Reject("relative in-place DLL", 2, () => Options.Parse(["--in-place", "--dll", DllName]));
        Reject("self-test remains exclusive", 2, () => Options.Parse(["--self-test", "--no-follow"]));
        Reject("help remains exclusive", 2, () => Options.Parse(["--help", "--pid", "123", "--created-filetime", "456"]));
        Reject("unknown option", 2, () => Options.Parse(["--auto-load"]));

        string foreignDll = Path.Combine(AppContext.BaseDirectory, "another-directory", "dnf100quicktest.DLL");
        Reject("same DLL name in another directory rejects duplicate installation", 21,
            () => RejectLoadedPlugin([new Module((nint)1, 1, foreignDll)], testDll));
        string renamed = Path.Combine(AppContext.BaseDirectory, "renamed-test.dll");
        Reject("exact source path also rejects duplicate installation", 21,
            () => RejectLoadedPlugin([new Module((nint)1, 1, renamed)], renamed));
        RejectLoadedPlugin([new Module((nint)1, 1, renamed)], testDll);
        Check("unrelated modules do not block installation", true);
        VerifyInstalledResult(new WindowLoadResult(1, 1, 1, 0, (nint)1));
        Check("installation success requires installed and both feature switches off", true);
        Reject("failed native install cannot become loader success", 31,
            () => VerifyInstalledResult(new WindowLoadResult(0x102, 0x102, 0, 0, (nint)1)));
        Reject("uninstalled companion cannot become loader success", 31,
            () => VerifyInstalledResult(new WindowLoadResult(1, 0, 1, 0, (nint)1)));
        Reject("missing quick-test installed bit cannot become loader success", 31,
            () => VerifyInstalledResult(new WindowLoadResult(1, 1, 0, 0, (nint)1)));
        Reject("enabled kill switch is not reported as default off", 31,
            () => VerifyInstalledResult(new WindowLoadResult(1, 1, 3, 0, (nint)1)));
        Reject("enabled speed switch is not reported as default off", 31,
            () => VerifyInstalledResult(new WindowLoadResult(1, 1, 5, 0, (nint)1)));
        Reject("unknown quick-test status flags cannot become loader success", 31,
            () => VerifyInstalledResult(new WindowLoadResult(1, 1, 9, 0, (nint)1)));
        Reject("callback error cannot become loader success", 31,
            () => VerifyInstalledResult(new WindowLoadResult(1, 1, 1, 5, (nint)1)));

        // Only the current independently invoked self-test process is opened. There is no DNF discovery.
        using Process self = Process.GetCurrentProcess();
        string host = Environment.ProcessPath ?? throw new InvalidDataException("Cannot identify the test host.");
        long created = self.StartTime.ToUniversalTime().ToFileTimeUtc();
        uint ownPid = (uint)Environment.ProcessId;
        string ownHash = Hash(host);
        using (Target exact = Target.OpenExact(ownPid, created, t => t.VerifyImage(host, ownHash)))
            Check("exact PID, FILETIME, path, and image hash accept only this test process", exact.Pid == ownPid && exact.Created == created);
        Reject("exact PID with wrong FILETIME is rejected", 27,
            () => { using Target ignored = Target.OpenExact(ownPid, checked(created + 1), t => t.VerifyImage(host, ownHash)); });
        Reject("exact PID with wrong path is rejected", 27,
            () => { using Target ignored = Target.OpenExact(ownPid, created, t => t.VerifyImage(host + ".missing", ownHash)); });
        Reject("exact PID with wrong executable hash is rejected", 13,
            () => { using Target ignored = Target.OpenExact(ownPid, created, t => t.VerifyImage(host, new string('0', 64))); });
        Reject("production exact target refuses the foreign self-test executable", 13,
            () => { using Target ignored = Target.OpenExact(ownPid, created, host); });
        Reject("exact target rejects zero PID before OpenProcess", 2,
            () => { using Target ignored = Target.OpenExact(0, created, host); });
        Reject("exact target rejects invalid FILETIME before OpenProcess", 2,
            () => { using Target ignored = Target.OpenExact(ownPid, 0, host); });
        int verified = 0;
        // This invalid process-ID sentinel exercises only OpenProcess refusal, never process discovery.
        Reject("unopenable explicit PID fails without invoking verifier or discovery", 20,
            () => { using Target ignored = Target.OpenExact(uint.MaxValue, created, _ => verified++); });
        Check("failed explicit PID has no fallback target", verified == 0);

        string resultPath = Path.Combine(AppContext.BaseDirectory, $"loader-result-test-{Guid.NewGuid():N}.bin");
        try
        {
            EnsureWindowResultAbsent(resultPath);
            Check("fresh result path must be absent before requesting installation", ReadWindowResult(resultPath) is null);
            byte[] bytes = new byte[40];
            void W32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, 4), value);
            W32(0, 0x32544851); W32(4, 2); W32(8, ownPid); W32(12, 123456); W32(16, 1); W32(20, 1); W32(24, 1);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(32, 8), 0x123456780);
            File.WriteAllBytes(resultPath, bytes);
            File.SetCreationTimeUtc(resultPath, DateTime.UtcNow.AddHours(-1));
            Check("regression fixture has a creation timestamp older than the request", File.GetCreationTimeUtc(resultPath) < DateTime.UtcNow.AddMinutes(-30));
            byte[] actual = ReadWindowResult(resultPath) ?? throw new InvalidDataException("Valid result with coarse/retained timestamp was rejected.");
            WindowLoadResult parsed = ParseWindowResult(actual, ownPid, 123456);
            Check("matching 40-byte PID/nonce result is accepted regardless of creation timestamp", parsed.InstallCode == 1 && parsed.Module.ToInt64() == 0x123456780L);
            Reject("preexisting result file still blocks a new request", 32, () => EnsureWindowResultAbsent(resultPath));
            Reject("old result with another PID is rejected", 32, () => ParseWindowResult(actual, ownPid + 1, 123456));
            Reject("old result with another nonce is rejected", 32, () => ParseWindowResult(actual, ownPid, 123457));
            Reject("truncated result protocol is rejected", 32, () => ParseWindowResult(actual[..39], ownPid, 123456));
            byte[] wrongVersion = (byte[])actual.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(wrongVersion.AsSpan(4, 4), 1);
            Reject("old result protocol version is rejected", 32, () => ParseWindowResult(wrongVersion, ownPid, 123456));
            File.WriteAllBytes(resultPath, actual[..39]);
            Check("partial callback output is not consumed", ReadWindowResult(resultPath) is null);
        }
        finally { File.Delete(resultPath); }

        string lockPath = Path.Combine(AppContext.BaseDirectory, $"loader-lock-test-{Guid.NewGuid():N}.dll");
        string movedPath = lockPath + ".moved";
        try
        {
            File.WriteAllBytes(lockPath, [1, 2, 3, 4]);
            string expectedHash = Hash(lockPath);
            using (var pinned = new PinnedDll(lockPath))
            {
                pinned.Verify(expectedHash);
                Check("pinned source allows hash and canonical path verification", true);
                void DenyMutation(string name, Action mutation)
                {
                    try { mutation(); }
                    catch (IOException) { Check(name, true); return; }
                    throw new InvalidDataException($"Pinned DLL allowed mutation: {name}");
                }
                DenyMutation("FileShare.Read denies a source write", () => File.WriteAllBytes(lockPath, [9]));
                DenyMutation("FileShare.Read denies source deletion", () => File.Delete(lockPath));
                DenyMutation("FileShare.Read denies source rename", () => File.Move(lockPath, movedPath));
                pinned.Verify(expectedHash);
                Reject("pinned source rejects a mismatched expected hash", 22, () => pinned.Verify(new string('0', 64)));
            }
            File.WriteAllBytes(lockPath, [5, 6]);
            Check("source lock is released after disposal", File.ReadAllBytes(lockPath).SequenceEqual(new byte[] { 5, 6 }));
        }
        finally
        {
            File.Delete(lockPath);
            File.Delete(movedPath);
        }
        Console.WriteLine($"LOADER_OPTIONS_SELF_TEST: {passed} argument, duplicate-module, exact-identity, result-freshness, and pinned-file checks passed. Only this test process was opened; no DNF process was searched or accessed, and no DLL was loaded.");
        return 0;
    }

}
