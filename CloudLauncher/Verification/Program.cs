using DNF100.CloudLauncher;

if (args is not ([] or ["--credentials-only"] or ["--updates-only"] or ["--launcher-download-tests"]))
{
    Console.Error.WriteLine("Expected --credentials-only, --updates-only or --launcher-download-tests.");
    return 2;
}

int count = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAILED " + name);
    count++;
    Console.WriteLine("PASS " + name);
}

if (args is [] or ["--updates-only"])
{
    await DeltaUpdateVerification.RunAsync(Check);
    await ClientUpdateVerification.RunAsync(Check);
}
if (args is [] or ["--launcher-download-tests"])
    await LauncherSelfUpdateVerification.RunAsync(Check);
if (args is [] or ["--credentials-only"])
    RememberedCredentialVerification.Run(Check);
Console.WriteLine($"Launcher verification passed ({count} checks).");
return 0;
