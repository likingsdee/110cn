using DNF100.CloudLauncher;
if (await LauncherUpdateHandoff.TryRunHelperAsync(args) || await LauncherHandoffVerification.TryRunFixtureAsync(args)) return;
int count = 0;
await LauncherHandoffVerification.RunAsync((ok, name) =>
{
    if (!ok) throw new InvalidOperationException("FAILED " + name);
    Console.WriteLine("PASS " + name); count++;
});
Console.WriteLine($"Launcher handoff verification passed ({count} checks).");
