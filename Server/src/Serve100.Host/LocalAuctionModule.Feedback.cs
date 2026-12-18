namespace Serve100.Host;

public sealed partial class LocalAuctionModule
{
    // Matching 100CN consumers: ordinary 049BBEA0, split 049B8590, gold 03800120.
    // ACK334 has its own texts for several codes (in particular 9A and 9D).
    private static (ushort Code,string? Notice) FailureFeedback(ushort opcode,string reason)=>reason switch
    {
        "Auction self purchase is forbidden"=>(0x9B,null),
        "Auction listing is absent" or "Auction seller is absent" or "Auction listing is unavailable for closing"=>(0x96,null),
        "Auction source is absent" or "Auction source no longer matches the complete held instance"=>(0x94,null),
        "Auction listing quantity exceeds the held stack"=>(0x92,null),
        "Auction active listing limit reached"=>(0x97,null),
        "Auction seller gold is insufficient"=>(0x90,null),
        "Auction buyer gold is insufficient"=>(0x93,null),
        "Auction item is locked"=>(0xD6,null),
        "Auction listing price is invalid"=>(0x98,null),
        "Auction purchase quantity exceeds the quoted stock" when opcode==334=>(0x9D,null),
        "Auction purchase differs from the shown quote" when opcode==334=>(0x98,null),
        "Auction listing source is invalid" or "Auction gold selection is invalid"
            or "Auction cannot prove complete ordinary instance transfer permission"
            or "Auction finite trade has no initial creation proof or is exhausted"
            or "Auction attachment permission differs from the current seal or binding"
            or "Auction shared material cannot be claimed into its native fixed slot"
            or "Auction display does not support selected equipment"
            or "Auction display does not support this item instance field" when opcode==183=>(0x91,null),
        "Auction item lifetime is unsupported or has no matching unexpired deadline"=>(0x99,"该物品的期限不符合拍卖条件。"),
        "Auction buyer CERA is insufficient"=>(0x99,"点券不足，无法购买这笔寄售金币。"),
        "Auction seller CERA limit reached"=>(0x99,"卖家的点券余额将超出上限，无法完成这笔寄售。"),
        "Auction stock changed after the last quoted purchase; search again" or "Auction stock changed after its quoted search; search again"
            or "Auction listing quantity price or lifetime changed" or "Auction purchase differs from the shown quote"
            or "Search the auction listing before purchasing" or "Auction purchase has no current owner-bound search quote"
            or "Auction purchase frame predates the current search; search again"
            or "Auction request is outside this connection's current replay window; search again"
            =>(0x99,"请重新搜索商品，确认最新价格和数量后再购买。"),
        "Mail visible/summary capacity exceeded"=>(0x99,"拍卖邮件无法投递，收件人的邮箱空间不足。"),
        "Auction requires a ready town"=>(0x99,"请在城镇就绪后使用拍卖行。"),
        "Auction is unavailable during player trade"=>(0x99,"请先结束当前玩家交易，再使用拍卖行。"),
        "This auction selector requires unsupported advanced item attributes"=>(0x99,"暂不支持此高级筛选条件，请调整条件后重新搜索。"),
        "Auction purchase rolled back" or "Auction listing transaction rolled back"=>(0x99,"拍卖交易未保存，请稍后重试。"),
        _=>(0x99,null)
    };
}
