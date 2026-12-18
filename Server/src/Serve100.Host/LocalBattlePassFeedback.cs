namespace Serve100.Host;

// Presentation of an already rejected claim; never changes its business result.
internal static class LocalBattlePassFeedback
{
    internal static string ClaimFailure(string status,string? reason)=>"探险记领奖失败："+(status=="PersistenceFailure"&&reason!="Commit rolled back"?"奖励保存失败，请稍后再试。":reason switch
    {
        "Asset destination category is full"=>"物品栏对应分类空间不足，请整理背包后再领取。",
        "Carried inventory weight would exceed the character limit"=>"领取后会超过角色负重上限。",
        "Carried gold would exceed the prepared level limit"=>"领取后会超过金币携带上限。",
        "Battle Pass reward qualification is not met"=>"尚未达到奖励等级，或未获得对应的高级探险家资格。",
        "Battle Pass reward already claimed or absent"=>"奖励已经领取，或当前没有可领取的奖励。",
        "Battle Pass season is outside its configured opening period"=>"当前不在活动开放时间内。",
        "Battle Pass maximum-level experience is insufficient"=>"尚未满级，或满级奖励所需经验不足。",
        "Battle Pass requires active resources and a ready town" or "Battle Pass resources are unavailable"=>"活动资源不可用，或角色尚未处于可操作的城镇状态。",
        {} detail when detail.StartsWith("Battle Pass requires a ready town:",StringComparison.Ordinal)=>"活动资源不可用，或角色尚未处于可操作的城镇状态。",
        "Battle Pass maximum-level reward is absent"=>"满级奖励配置缺失。",
        "Battle Pass bonus template is unavailable"=>"满级奖励的物品配置不可用。",
        "Battle Pass bonus needs a complete instance planner"=>"满级奖励物品的发放功能尚未接入。",
        "Battle Pass reward template has no verified delivery owner"=>"奖励物品的发放配置尚未接入。",
        "Battle Pass equipment reward needs an explicit instance planner"=>"该装备奖励的完整实例发放尚未接入。",
        "Battle Pass resource season changed; explicit season migration required"=>"活动配置与已保存的赛季不一致，需要服务端处理。",
        "Invalid Battle Pass claim body"=>"领奖请求格式不正确。",
        "Invalid Battle Pass reward key" or "Invalid Battle Pass reward level"=>"奖励等级或类型不正确。",
        "Battle Pass value exceeds native range"=>"奖励数值超出允许范围。",
        "Commit rolled back"=>"保存失败，本次领取已回滚。",
        _=>"暂时无法领取该奖励。"
    });
}
