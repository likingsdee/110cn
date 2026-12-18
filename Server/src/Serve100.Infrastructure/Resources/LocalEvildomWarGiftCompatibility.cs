namespace Serve100.Infrastructure.Resources;

internal static class LocalEvildomWarGiftCompatibility
{
    public static string Jobs(uint id,GiftResourceScript source)
    {
        string jobs=source.Section("usable job");
        // These two shipped rewards put their account attachment in the job block.
        // Explicit local compatibility: acquire/open them for all jobs. Preserve
        // the original PVF bytes/hash and keep every other unknown label closed.
        bool exactAction=(id,source.Section("action type")) is (10310785,"`[rune random box]` 1 1") or (10310787,"`[rune random box]` 0 1");
        return exactAction&&jobs=="`[account]`"&&source.Section("attach type")=="`[account]`"
            &&source.Section("minimum level")=="1"&&source.Section("rarity")=="3"
            &&source.Section("stackable type")=="`[legacy]` 0"
            ?"`[all]`":jobs;
    }
}
