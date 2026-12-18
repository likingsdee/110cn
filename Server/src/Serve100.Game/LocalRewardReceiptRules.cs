namespace Serve100.Game;

public static class LocalRewardReceiptRules
{
    // Ordinary business inputs retain their existing character limit. A joint
    // entry freezes every actual member in each permanent receipt, so only its
    // exact canonical namespace uses the separately bounded UTF8 contract.
    public static bool BoundedInput(string key,string input)=>input is not null
        &&(LocalRaidSharedAdmissionRules.IsReceiptKey(key)
            ?LocalRaidSharedAdmissionRules.BoundedReceiptInput(input)
            :LocalBlackExileRewardRules.IsReceiptKey(key)
                ?LocalBlackExileRewardRules.BoundedReceiptInput(input):input.Length<=65536);
}
