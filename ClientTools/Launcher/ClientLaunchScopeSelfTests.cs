internal static class ClientLaunchScopeSelfTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("Client launch scope failed: " + name);
            checks++;
        }
        try
        {
            const string client = @"E:\DNF\100\DNF100";
            Check(ClientLaunchScope.Matches(@"E:\DNF\100\DNF100\DNF.exe", client), "current client duplicate");
            Check(ClientLaunchScope.Matches(@"e:\dnf\100\dnf100\dnf.EXE", client), "case-insensitive exact image");
            Check(ClientLaunchScope.Matches(@"E:\DNF\100\DNF100\Sub\..\DNF.exe", client), "normalized exact image");
            Check(!ClientLaunchScope.Matches(@"D:\DNF\A21-LocalTest\Client\DNF.exe", client), "reported unrelated client must not block");
            Check(!ClientLaunchScope.Matches(@"E:\DNF\100\DNF100-other\DNF.exe", client), "sibling prefix is unrelated");
            Check(!ClientLaunchScope.Matches(@"E:\DNF\100\DNF100\Sub\DNF.exe", client), "nested client is unrelated");
            Check(!ClientLaunchScope.Matches(@"E:\DNF\100\DNF100\DNF100Launcher.exe", client), "launcher is not client");
            Check(!ClientLaunchScope.Matches("DNF.exe", client), "relative path is unverified");
            Check(!ClientLaunchScope.Matches(null, client), "unknown process path must not block");
            Check(!ClientLaunchScope.Matches("", client), "empty process path must not block");
            Check(ClientLaunchScope.ReadImagePath(0) is null, "invalid PID has no identity");
            Check(string.Equals(ClientLaunchScope.ReadImagePath(Environment.ProcessId), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase), "real limited-query process handle returns full image path");
            Console.WriteLine($"CLIENT_SCOPE_SELF_TEST PASS checks={checks}; game=NOT_STARTED");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
