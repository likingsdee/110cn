using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalAuctionItemResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction resource permissions keep native sealing restrictions and finite trade shape",()=>Run(Permissions));
        yield return("Auction random category selector requires complete bounded resource option IDs",()=>Run(Options));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static void Permissions()
    {
        string hash=new('A',64);
        var sealedItem=LocalAuctionItemCatalog.ParsePermission(110,"[attach type]\n`[sealing]`\n",hash);
        Check.Equal(LocalMailAttachmentRule.Sealed,sealedItem.Rule);Check.Equal(hash,sealedItem.ResourceHash);
        var finite=LocalAuctionItemCatalog.ParsePermission(110,"[attach type]\n`[free]`\n[trade limit]\n1 `[account]`\n",hash);
        Check.Equal(1,finite.TradeLimit);Check.True(finite.AccountAfterTrade);
        var timed=LocalAuctionItemCatalog.ParsePermission(110,"[attach type]\n`[free]`\n[usable period]\n100\n",hash);
        Check.True(timed.LifetimeRestricted);
        const string daily="[attach type]\n`[free]`\n[daily delete item]\n1\n";
        Check.True(LocalAuctionItemCatalog.ParsePermission(10157012,daily,hash).DailyDeletion);
        foreach(string extra in new[]{"[usable period]\n2\n","[daily delete item]\n1\n","[title expiry date]\n`2030-12-12`\n"})
            Check.True(!LocalAuctionItemCatalog.ParsePermission(10157012,daily+extra,hash).DailyDeletion);
        Check.True(!LocalAuctionItemCatalog.ParsePermission(110,daily,hash).DailyDeletion);
        foreach(string attach in new[]{"`[account]`","`[trade]`","`[trade delete]`","`[unknown]`"})
            Check.True(LocalAuctionItemCatalog.ParsePermission(110,"[attach type]\n"+attach+"\n",hash).Rule is LocalMailAttachmentRule.Account or LocalMailAttachmentRule.Unsupported);
        foreach(string bad in new[]{"[attach type]\n`[free]`\n[attach type]\n`[sealing]`\n","[trade limit]\n0 `[account]`\n","[trade limit]\n1 `[mystery]`\n"})
            Check.Throws<InvalidDataException>(()=>LocalAuctionItemCatalog.ParsePermission(110,bad,hash));
    }
    private static void Options()
    {
        var options=LocalAuctionItemCatalog.ParseOptionCategories("[random category]\n-1 `` `basic` 0 1 `strength` `strength desc` 2 5 8\n2 `speed` `speed desc` 1 9\n[/random category]\n");
        Check.Equal(2,options.Count);Check.True(options[1].SetEquals([5,8]));Check.True(options[2].SetEquals([9]));
        foreach(string body in new[]{"1 `a` `b` 2 5","1 `a` `b` 1 256","1 `a` `b` 1 5 1 `a` `b` 1 9"})
            Check.Throws<InvalidDataException>(()=>LocalAuctionItemCatalog.ParseOptionCategories("[random category]\n"+body+"\n[/random category]"));
    }
}
