namespace Serve100.Tests;

internal static class ReleaseDatabaseSeedTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Release Host refuses the legacy SQLite creation command without creating a file",Command);
    }
    private static string NewRoot()=>Path.Combine(Program.Work,"release 初始账号 "+Guid.NewGuid().ToString("N"));
    private static async Task Command()
    {
        string root=NewRoot();string[] args=["--root",root,"--create-release-database"];
        Check.Equal(1,await Host.Program.Main(args));
        Check.True(!Directory.Exists(root));
        string mixed=NewRoot();Check.Equal(1,await Host.Program.Main(["--root",mixed,"--create-release-database","--request-stop"]));
        Check.True(!Directory.Exists(mixed));
    }
}
