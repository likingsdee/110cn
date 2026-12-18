using System.Text.Json;

// The native QuestNavigation marker precedes other launcher installations.
// External resource ownership needs a handoff after the last installation,
// bound to both retained process identities rather than a previous log line.
internal static class LauncherStartupReadiness
{
    internal sealed record Proof(int Schema, int LauncherPid, long LauncherCreated,
        int ClientPid, long ClientCreated, string ClientImage);

    internal static string PathFor(string project) => Path.Combine(project, "runtime", "logs", "launcher-startup-ready.json");

    internal static void Publish(string project, Proof proof)
    {
        Validate(proof);
        string path = PathFor(project), pending = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, proof);
                stream.Flush(true);
            }
            // ReplaceFile preserves atomic replacement while a polling reader
            // retains a delete-sharing handle to the previous record.
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    internal static bool RunWhenReady(string project, Proof expected, Action install)
    {
        Validate(expected);
        FileStream stream;
        try { stream = new FileStream(PathFor(project), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        // ReplaceFile can briefly deny a new open even with delete sharing.
        // This is still pending, so the existing startup poll retries without
        // entering installation. Malformed records and other I/O errors fail.
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33) { return false; }
        using (stream)
        {
            if (stream.Length > 4096) throw new InvalidDataException("启动器完成记录长度异常。");
            Proof proof = JsonSerializer.Deserialize<Proof>(stream) ?? throw new InvalidDataException("启动器完成记录为空。");
            Validate(proof);
            if (proof.Schema != expected.Schema || proof.LauncherPid != expected.LauncherPid ||
                proof.LauncherCreated != expected.LauncherCreated || proof.ClientPid != expected.ClientPid ||
                proof.ClientCreated != expected.ClientCreated ||
                !string.Equals(proof.ClientImage, expected.ClientImage, StringComparison.OrdinalIgnoreCase)) return false;
        }
        // A completed handoff does not replace any native signature, page,
        // allocation, transaction or live process identity validation.
        install();
        return true;
    }

    private static void Validate(Proof proof)
    {
        if (proof.Schema != 1 || proof.LauncherPid <= 0 || proof.ClientPid <= 0 || proof.LauncherPid == proof.ClientPid ||
            proof.LauncherCreated <= 0 || proof.ClientCreated < proof.LauncherCreated ||
            string.IsNullOrEmpty(proof.ClientImage) || !Path.IsPathFullyQualified(proof.ClientImage))
            throw new InvalidDataException("启动器完成记录身份不合法。");
    }
}
