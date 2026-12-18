namespace Serve100.Game;

/// <summary>A single command's immutable scene authority, reused by the normal
/// repair planner and both validations of the same prepared asset transaction.
/// It owns no online state and never opens a store or another transaction.</summary>
public sealed class LocalOculusRepairCatalog : ILocalCommerceCatalog
{
    private readonly ILocalCommerceCatalog _inner;
    private readonly LocalAccountSnapshot _account;
    private readonly LocalAssetsSnapshot _assets;
    private readonly LocalChannelState? _channel;
    private readonly LocalOculusState? _party;
    private readonly LocalDungeonState? _run;
    private readonly LocalTownRecovery? _recovery;
    private readonly ILocalOculusCatalog _oculus;
    private readonly TimeProvider _time;
    public LocalDungeonRepairSource? DungeonRepairSource {get;}

    public LocalOculusRepairCatalog(ILocalCommerceCatalog inner,LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalChannelState? channel,LocalOculusState? party,LocalDungeonState? run,LocalTownRecovery? recovery,
        ILocalOculusCatalog oculus,TimeProvider time)
    {
        _inner=inner;_account=account;_assets=assets;_channel=channel;_party=party;_run=run;_recovery=recovery;_oculus=oculus;_time=time;
        var room=LocalOculusCommerceRules.RequireRoom(account,assets,channel,party,run,recovery,oculus,
            time.GetTimestamp(),time.TimestampFrequency,out var source);
        uint shop=source.Mode==2?400000105U:100000075U;
        inner.RequireDungeonShop(account.Selected!,run!.Definition!,room,source.Merchant,shop);
        DungeonRepairSource=source;
    }

    public void RequireRepair(LocalCharacter character,uint sourceContext)
    {
        // The ordinary ItemShop menu clears the repair-item source to -1.
        // Positive contexts are coupon/item inventory slots, never NPC IDs.
        if(sourceContext!=ushort.MaxValue||character.Id!=_account.Selected!.Id||character.Revision!=_account.Selected.Revision)
            throw new InvalidDataException("Oculus NPC repair requires its original character and default item-source context");
        _=LocalOculusCommerceRules.RequireRoom(_account,_assets,_channel,_party,_run,_recovery,_oculus,
            _time.GetTimestamp(),_time.TimestampFrequency,out var actual);
        if(actual!=DungeonRepairSource)throw new InvalidDataException("Oculus repair scene authority changed");
    }
    public LocalEquipmentRepairDefinition? FindRepair(uint template)=>_inner.FindRepair(template);
    public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw Unavailable();
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw Unavailable();
    public uint SalePrice(uint template)=>throw Unavailable();
    public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw Unavailable();
    public void RequireNpc(LocalCharacter character,uint npc)=>throw Unavailable();
    private static InvalidDataException Unavailable()=>new("A qualified dungeon repair scope cannot authorize another commerce operation");
}
