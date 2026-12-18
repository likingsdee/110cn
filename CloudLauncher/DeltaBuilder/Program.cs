using System.Security.Cryptography;
using System.Text.Json;
using DNF100.Updates;

if (args.Length != 4)
{
    Console.Error.WriteLine("Usage: DeltaBuilder BASE_PVF TARGET_PVF PATCH_OUTPUT METADATA_OUTPUT");
    return 2;
}
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
string verification = args[2] + ".verify-" + Guid.NewGuid().ToString("N");
try
{
    foreach (string path in args)
        UpdateRules.RejectLinks(Path.GetPathRoot(Path.GetFullPath(path))!, Path.GetFullPath(path));
    var delta = await DeltaPatch.CreateAsync(args[0], args[1], args[2], cancellation.Token);
    await using var target = File.OpenRead(args[1]);
    var entry = new UpdateFile("Script.pvf", target.Length, Convert.ToHexString(await SHA256.HashDataAsync(target, cancellation.Token)), [delta]);
    if (delta.Size >= entry.Size)
    {
        Console.Error.WriteLine($"Delta {delta.Size} bytes is not smaller than full PVF {entry.Size}; publish the full file.");
        File.Delete(args[2]);
        return 3;
    }
    UpdateRules.Validate(new(1, UpdateRules.Profile, "delta-build", [entry]));
    await DeltaPatch.ApplyAsync(args[0], args[2], verification, entry, delta, cancellation.Token);
    using var metadata = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write, FileShare.None);
    JsonSerializer.Serialize(metadata, delta, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    metadata.Flush(true);
    Console.WriteLine($"Verified delta: {delta.BaseSha256} -> {entry.Sha256}; {delta.Size}/{entry.Size} bytes ({100d * delta.Size / entry.Size:F2}%).");
    return 0;
}
catch (Exception error) { Console.Error.WriteLine(error); return 1; }
finally { if (File.Exists(verification)) File.Delete(verification); }
