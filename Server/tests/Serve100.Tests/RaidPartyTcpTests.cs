namespace Serve100.Tests;

internal static class RaidPartyTcpTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()=>RaidRecruitTcpTests.PartyCases();
}
