using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAuctionTransferBoundaryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction finite trade state cannot bypass its counter through cross-account player mail",Mail);
        yield return("Auction finite trade state cannot bypass its counter through direct player trade",Trade);
    }
    private static LocalItemAsset Item(int completed)=>LocalPlayerTradeTests.Item(2) with
    {
        Template=LocalPlayerTradeTests.Stack with {TradePolicy=new(1,false,new string('A',64))},
        Attributes=new(0,0){TradeState=new(completed,1,false,new string('A',64))}
    };
    private static Task Mail()
    {
        var recipient=LocalPlayerTradeTests.Participant(2,"cloud:2",0);
        foreach(int completed in new[]{0,1})
        {
            var source=Item(completed);var sender=LocalPlayerTradeTests.Participant(1,"cloud:1",10000,source);
            var request=new LocalPlayerMailSendCommand(1,recipient.Account.Selected!.Name,0,[new(0,121,110,1)],"");
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.PlanToRecipient(sender.Account,sender.Assets!,
                recipient.Account,2,request,new LocalPlayerTradeTests.Policy(),1770000000,Guid.NewGuid()));
            var sameAccount=sender.Account with {Characters=[sender.Account.Selected!,recipient.Account.Selected]};
            var same=LocalPlayerMailRules.Plan(sameAccount,sender.Assets!,request,new LocalPlayerTradeTests.Policy(),1770000000,Guid.NewGuid());
            Check.Equal(source.Attributes.TradeState,same.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Attributes.TradeState);
            Check.Equal(1U,same.Assets.Items.Single().Count);
            Check.Equal(2U,sender.Assets!.Items.Single().Count);
        }
        return Task.CompletedTask;
    }
    private static Task Trade()
    {
        var recipient=LocalPlayerTradeTests.Participant(2,"cloud:2",0);
        foreach(int completed in new[]{0,1})
        {
            var source=Item(completed);var sender=LocalPlayerTradeTests.Participant(1,"cloud:1",10000,source);
            var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,source,1)],[],0,0,1770000000);
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(sender,recipient,proof,new LocalPlayerTradeTests.Policy()));
            Check.Equal(completed,sender.Assets!.Items.Single().Attributes.TradeState!.Completed);
            Check.Equal(completed==0?"此道具有交易次数限制，暂不支持玩家交易。":"此道具的交易次数已用完。",
                LocalPlayerTradeRules.OfferRejection(source,1,new LocalPlayerTradeTests.Policy(),proof.PlannedAt));
        }
        return Task.CompletedTask;
    }
}
