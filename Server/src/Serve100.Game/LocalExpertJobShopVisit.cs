namespace Serve100.Game;

// Per-connection quotation. Closing/reopening changes ShopId and invalidates existing visits.
public sealed record LocalExpertJobShopVisit(Guid Owner,long Epoch,ushort Character,Guid Keeper,Guid ShopId,uint Fee):IModuleState;
