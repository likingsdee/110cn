using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Native;

internal static partial class Program
{
    static string ImageLoadProbeRequest = "";
    const int ImageLoadHeaderSize = 0x80, ImageLoadRecordSize = 0xA0, ImageLoadRecordCount = 1024;
    const int ImageLoadContextSize = 0x29000, ImageLoadCodeSize = 0x1000;
    const ulong ImageLoadMaximumRecords = 1000000;
    const string ImageLoadClientSha = "C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B";
    sealed record ImageLoadSite(int Id, string Name, int Call, string Signature, int Callee, string CalleeSignature, string Stub, bool Indirect = false);
    static readonly ImageLoadSite[] ImageLoadSites = [
        new(1,"worker-owner-frame",0x5111AA4,"E827D5F8FF83F8010F85BC0000004D8DA5A0000000498BCCFF15D63804024D8D",0x509EFD0,"405556574154415541564157488D6C24D94881ECB000000048C745DFFEFFFFFF",ImageLoadObserverStub.WorkerCode),
        new(2,"compressed-read-file",0x517DBBC,"FF15BE79FD014C8B6558488D5550498BCC448BCE4C8BC7E88868B00085C07429",0x7155580,"",ImageLoadObserverStub.ReadFileCode,true),
        new(3,"compressed-zlib",0x517DBD3,"E88868B00085C07429E86F38F9FF488BC8BA02000000E812C7F8FFE85D38F9FF",0x5C84460,"48895C241855564155415641574881EC900000008B1A4533ED418BF14C8BFA4C",ImageLoadObserverStub.ZlibCode)
    ];
    sealed class ImageLoadObservation(ImageLoadSite site, long context, long code, byte[] original)
    {
        public readonly ImageLoadSite Site = site;
        public readonly long Context = context, Code = code;
        public readonly byte[] Original = original;
        public ulong Committed, ContentionDropped, Inflight;
        public bool Disabled;
    }

    static void ImageLoadSave(string path, object value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static object ImageLoadIdentity(Process process, string path) => new
    {
        pid = process.Id,
        created_filetime = process.StartTime.ToUniversalTime().ToFileTimeUtc().ToString(System.Globalization.CultureInfo.InvariantCulture),
        path = Path.GetFullPath(path),
        sha256 = FormulaFileSha(path).ToLowerInvariant()
    };

    static bool ImageLoadSignature(Target target, ImageLoadSite site) =>
        Read(target.Handle, target.Base + site.Call, site.Signature.Length / 2)?.SequenceEqual(Convert.FromHexString(site.Signature)) == true
        && (site.Indirect
            ? Read(target.Handle, target.Base + site.Callee, 8) is { } address && BitConverter.ToInt64(address) > 0
            : Read(target.Handle, target.Base + site.Callee, site.CalleeSignature.Length / 2)?.SequenceEqual(Convert.FromHexString(site.CalleeSignature)) == true);

    static void TryInstallImageLoadObserver(Target target)
    {
        // Target is created only for the new launcher-owned bootstrap/child.
        // This method never discovers or attaches an already-running client.
        if (ImageLoadProbeRequest.Length == 0 || target.ImageLoadObserverChecked) return;
        if (!ImageLoadSites.All(site => ImageLoadSignature(target, site))) return;
        target.ImageLoadObserverChecked = true;
        var prepared = new List<ImageLoadObservation>();
        var changed = new List<ImageLoadObservation>();
        bool published = false;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(ImageLoadProbeRequest));
            var request = document.RootElement;
            if (request.GetProperty("schema").GetInt32() != 1 || request.GetProperty("kind").GetString() != "image-load")
                throw new InvalidDataException("image-load probe request schema");
            int seconds = request.GetProperty("seconds").GetInt32();
            if (seconds is < 1 or > 1200) throw new InvalidDataException("image-load probe TTL must be1..1200seconds");
            string session = Path.GetDirectoryName(Path.GetFullPath(ImageLoadProbeRequest))!;
            string diagnostics = Path.GetFullPath(Path.Combine(Project, "Work", "Diagnostics"));
            if (!string.Equals(Path.GetDirectoryName(session), diagnostics, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("image-load probe request outside direct diagnostic session");
            string client = Path.GetFullPath(Path.Combine(Client, "DNF.exe"));
            if (!string.Equals(target.Process.MainModule?.FileName, client, StringComparison.OrdinalIgnoreCase)
                || new FileInfo(client).Length != 97925648
                || !string.Equals(FormulaFileSha(client), ImageLoadClientSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("image-load probe client identity mismatch");
            target.ImageLoadObserverOutput = Path.Combine(session, "native-image-load");
            Directory.CreateDirectory(target.ImageLoadObserverOutput);
            foreach (var site in ImageLoadSites)
            {
                long context = VirtualAllocEx(target.Handle, IntPtr.Zero, ImageLoadContextSize, 0x3000, 0x04).ToInt64();
                long code = 0;
                if (context == 0) throw new InvalidOperationException("image-load probe context allocation failed");
                try
                {
                    for (long near = (target.Base + 0x20000000 + 0xFFFF) & ~0xFFFFL; near < target.Base + 0x70000000; near += 0x10000)
                    {
                        code = VirtualAllocEx(target.Handle, (IntPtr)near, ImageLoadCodeSize, 0x3000, 0x04).ToInt64();
                        if (code != 0) break;
                    }
                    if (code == 0) throw new InvalidOperationException("image-load probe nearby code allocation failed");
                    if (Math.Abs(code - (target.Base + site.Call + 5)) > int.MaxValue)
                        throw new InvalidOperationException("image-load probe CALL displacement range");
                    byte[] stub = Convert.FromHexString(site.Stub);
                    ReplaceFormulaBinding(stub, 0x1111111111111111, target.Base + site.Callee);
                    ReplaceFormulaBinding(stub, 0x2222222222222222, context);
                    if (stub.Length > ImageLoadCodeSize) throw new InvalidDataException("image-load probe stub length");
                    Write(target.Handle, code, stub);
                    Protect(target.Handle, code, ImageLoadCodeSize, 0x20);
                    if (!FlushInstructionCache(target.Handle, (IntPtr)code, (nuint)stub.Length))
                        throw new IOException("image-load probe instruction flush failed");
                    byte[] header = new byte[ImageLoadHeaderSize];
                    Encoding.ASCII.GetBytes("IMGOBS01").CopyTo(header, 0);
                    BitConverter.GetBytes(ImageLoadMaximumRecords).CopyTo(header, 0x28);
                    BitConverter.GetBytes(1).CopyTo(header, 0x30);
                    BitConverter.GetBytes(ImageLoadHeaderSize).CopyTo(header, 0x34);
                    BitConverter.GetBytes(ImageLoadRecordSize).CopyTo(header, 0x38);
                    BitConverter.GetBytes(ImageLoadRecordCount).CopyTo(header, 0x3C);
                    BitConverter.GetBytes(site.Id).CopyTo(header, 0x40);
                    BitConverter.GetBytes(seconds).CopyTo(header, 0x44);
                    BitConverter.GetBytes(target.Base + site.Call).CopyTo(header, 0x48);
                    BitConverter.GetBytes(target.Base + site.Callee).CopyTo(header, 0x50);
                    BitConverter.GetBytes(code).CopyTo(header, 0x58);
                    BitConverter.GetBytes(target.Base).CopyTo(header, 0x60);
                    Write(target.Handle, context, header);
                    int callLength = site.Indirect ? 6 : 5;
                    prepared.Add(new ImageLoadObservation(site, context, code, Convert.FromHexString(site.Signature).AsSpan(0, callLength).ToArray()));
                }
                catch
                {
                    // No callsite can refer to this unprepared allocation.
                    if (code != 0) VirtualFreeEx(target.Handle, (IntPtr)code, 0, 0x8000);
                    VirtualFreeEx(target.Handle, (IntPtr)context, 0, 0x8000);
                    throw;
                }
            }
            Suspend(target);
            try
            {
                // ReadFile and zlib signature windows overlap. Recheck ALL
                // original windows before changing ANY of the three calls.
                if (!ImageLoadSites.All(site => ImageLoadSignature(target, site)))
                    throw new InvalidDataException("image-load probe signature changed under suspension");
                foreach (var observation in prepared)
                {
                    byte[] patch = Enumerable.Repeat((byte)0x90, observation.Original.Length).ToArray();
                    RelativeCall(target.Base + observation.Site.Call, observation.Code).CopyTo(patch, 0);
                    changed.Add(observation); // Includes a partially-written CALL.
                    WriteCode(target.Handle, target.Base + observation.Site.Call, patch);
                }
                target.ImageLoadObserverDeadline = Clock.ElapsedMilliseconds + seconds * 1000L;
                foreach (var observation in prepared) Write(target.Handle, observation.Context + 8, BitConverter.GetBytes(1));
                // Publish ownership before Resume: if Resume itself fails,
                // installed CALLs must never point at freed allocations.
                published = true;
                target.ImageLoadObservers.AddRange(prepared);
            }
            catch
            {
                var failures = new List<Exception>();
                foreach (var observation in prepared)
                    try { Write(target.Handle, observation.Context + 8, BitConverter.GetBytes(0)); } catch (Exception error) { failures.Add(error); }
                foreach (var observation in changed.AsEnumerable().Reverse())
                    try { WriteCode(target.Handle, target.Base + observation.Site.Call, observation.Original); } catch (Exception error) { failures.Add(error); }
                if (failures.Count != 0)
                {
                    // Never free a code page when callsite rollback is uncertain.
                    published = true;
                    target.ImageLoadObservers.AddRange(prepared);
                    throw new AggregateException("image-load probe rollback incomplete; disabled allocations retained", failures);
                }
                throw;
            }
            finally { Resume(target); }
            using var launcher = Process.GetCurrentProcess();
            string launcherPath = Environment.ProcessPath ?? throw new InvalidDataException("launcher path unavailable");
            ImageLoadSave(Path.Combine(target.ImageLoadObserverOutput, "observer.json"), new
            {
                schema = 1, kind = "image-load", state = "READY", seconds,
                target = ImageLoadIdentity(target.Process, client), launcher = ImageLoadIdentity(launcher, launcherPath),
                imageBase = $"0x{target.Base:X}", headerSize = ImageLoadHeaderSize, recordSize = ImageLoadRecordSize,
                capacity = ImageLoadRecordCount, maxRecordsPerSite = ImageLoadMaximumRecords,
                sites = prepared.Select(x => new
                {
                    siteId = x.Site.Id, name = x.Site.Name,
                    contextAddress = $"0x{x.Context:X}", ringAddress = $"0x{x.Context + ImageLoadHeaderSize:X}", codeAddress = $"0x{x.Code:X}",
                    callsiteAddress = $"0x{target.Base + x.Site.Call:X}", calleeAddress = $"0x{target.Base + x.Site.Callee:X}",
                    callsiteRva = $"0x{x.Site.Call:X}", calleeRva = $"0x{x.Site.Callee:X}", calleeIsIatSlot = x.Site.Indirect,
                    originalContinuationAddress = $"0x{target.Base + x.Site.Call + x.Original.Length:X}",
                    patchedReturnAddress = $"0x{target.Base + x.Site.Call + 5:X}",
                    originalCallBytes = Convert.ToHexString(x.Original), signature = x.Site.Signature, calleeSignature = x.Site.CalleeSignature,
                    stubSha256 = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(x.Site.Stub))).ToLowerInvariant()
                }),
                contract = "One original natural call per wrapper. ReadFile resolves the original IAT slot on every invocation. Preserves all native post-call GPRs, RFLAGS and XMM. No getter calls, buffer copies, resource/stat/packet writes.",
                commit = "Per-site nonblocking post-call writer lock; record seq+00 stored last, committed cursor+10 published afterwards. TID identifies the natural thread. Contention is counted; collector detects ring overwrite.",
                ttl = "Launcher disables context+08 at TTL or record budget; original-call wrappers and allocations remain until normal target exit. No live callsite restoration.",
                signatureBasis = "Pinned97925648-byte client; runtime32-byte callsite and native-entry signatures; all three original windows revalidated together under owned-process suspension.",
                ui_status = "NOT_OBSERVED"
            });
            ImageLoadStatus(target, "READY", null);
            Log($"IMAGE_LOAD_OBSERVER_READY pid={target.Process.Id} seconds={seconds} output={target.ImageLoadObserverOutput}");
        }
        catch (Exception error)
        {
            if (!published)
            {
                foreach (var observation in prepared)
                {
                    VirtualFreeEx(target.Handle, (IntPtr)observation.Code, 0, 0x8000);
                    VirtualFreeEx(target.Handle, (IntPtr)observation.Context, 0, 0x8000);
                }
            }
            else
                try { DisableImageLoadObserver(target, "setup failed: " + error.Message); }
                catch (Exception disableError) { Log("IMAGE_LOAD_OBSERVER_DISABLE_FAILED " + disableError.Message); }
            target.ImageLoadObserverFinished = true;
            if (target.ImageLoadObserverOutput.Length != 0)
                try { ImageLoadStatus(target, "UNAVAILABLE", error.Message); } catch { }
            Log("IMAGE_LOAD_OBSERVER_UNAVAILABLE " + error.Message);
        }
    }

    static void ImageLoadStatus(Target target, string state, string? reason) => ImageLoadSave(Path.Combine(target.ImageLoadObserverOutput, "status.json"), new
    {
        schema = 1, state, reason, pid = target.Process.Id, utc = DateTime.UtcNow,
        sites = target.ImageLoadObservers.Select(x => new { siteId = x.Site.Id, committed = x.Committed, contentionDropped = x.ContentionDropped, inflight = x.Inflight, disabled = x.Disabled }),
        collector = "Separate read-only collector owns observations, ring-overrun accounting and image-load findings.",
        ui_status = "NOT_OBSERVED"
    });

    static void DisableImageLoadObserver(Target target, string? reason, string state = "COMPLETE")
    {
        foreach (var observation in target.ImageLoadObservers.Where(x => !x.Disabled))
        {
            Write(target.Handle, observation.Context + 8, BitConverter.GetBytes(0));
            observation.Disabled = true;
        }
        target.ImageLoadObserverFinished = true;
        ImageLoadStatus(target, state, reason);
    }

    static void PollImageLoadObserver(Target target)
    {
        if (target.ImageLoadObservers.Count == 0 || target.ImageLoadObserverFinished) return;
        bool expired = Clock.ElapsedMilliseconds >= target.ImageLoadObserverDeadline;
        if (!expired && Clock.ElapsedMilliseconds < target.ImageLoadObserverNextPoll) return;
        target.ImageLoadObserverNextPoll = Clock.ElapsedMilliseconds + 250;
        try
        {
            foreach (var observation in target.ImageLoadObservers)
            {
                byte[] header = Read(target.Handle, observation.Context, ImageLoadHeaderSize) ?? throw new IOException("image-load header read unavailable");
                observation.Committed = BitConverter.ToUInt64(header, 0x10);
                observation.ContentionDropped = BitConverter.ToUInt64(header, 0x18);
                observation.Inflight = BitConverter.ToUInt64(header, 0x20);
            }
            bool budget = target.ImageLoadObservers.Any(x => x.Committed >= ImageLoadMaximumRecords);
            if (expired || budget) DisableImageLoadObserver(target, budget ? "record budget reached; partial observations" : "TTL reached");
            else ImageLoadStatus(target, "READY", null);
        }
        catch (Exception error)
        {
            try { DisableImageLoadObserver(target, "observation unavailable: " + error.Message, "PARTIAL"); }
            catch (Exception disableError) { Log("IMAGE_LOAD_OBSERVER_DISABLE_FAILED " + disableError.Message); }
            Log("IMAGE_LOAD_OBSERVER_PARTIAL " + error.Message);
        }
    }

    static void FinishImageLoadObserverOnExit(Target target)
    {
        if (target.ImageLoadObservers.Count == 0 || target.ImageLoadObserverFinished) return;
        target.ImageLoadObserverFinished = true;
        if (target.ImageLoadObserverOutput.Length != 0)
            try { ImageLoadStatus(target, "PARTIAL", "target exited before TTL; no forced exit"); } catch { }
    }
}
