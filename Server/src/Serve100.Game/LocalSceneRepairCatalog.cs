namespace Serve100.Game;

// Paid shortcut and cleared Delilah service use the same inventory transaction.
// The executor verifies the current room before constructing this command-local scope.
internal sealed class LocalSceneRepairCatalog(ILocalCommerceCatalog resources,LocalAccountSnapshot account,
    LocalDungeonState? run,LocalDungeonRoom? room,bool quick,LocalChannelTownScene? town=null,uint merchant=1000,bool summoned=false,bool oneClick=false):ILocalCommerceCatalog
{
    public bool Ready(LocalAccountSnapshot current)=>room is null
        ?LocalChannelTownScene.ReadyTown(current,town)
        :run!.Current(current) && current.Selected?.Revision==account.Selected!.Revision;
    public bool PaidQuickRepair=>quick;
    public int QuickRepairPercent=>resources.QuickRepairPercent;
    public LocalDungeonRepairSource? DungeonRepairSource {get;}=room is null?null:new(run!.RunId,run.Definition!.Id,
        run.Definition.Difficulty,run.Definition.ResourceHash,run.Definition.ResourceHash,0,room.X,room.Y,merchant,"");
    public void RequireRepair(LocalCharacter character,uint sourceContext)
    {
        if(sourceContext!=ushort.MaxValue || character.Id!=account.Selected!.Id || character.Revision!=account.Selected.Revision)
            throw new InvalidDataException("Equipment repair scene differs from its current owner");
        if(!quick && !oneClick && town is {IsClient110Scene:false})resources.RequireRepair(town.TownCharacter(account),sourceContext);
        else if(room is not null && merchant!=0)
        {
            if(summoned)resources.RequireSummonedDelilah(run!.Definition!,room);
            else if(merchant==1000)resources.RequireDelilahRepair(character,run!.Definition!,room);
            else if(resources.PlacedRepairMerchant(room)!=merchant)
                throw new InvalidDataException("Dungeon repair merchant is absent from the current room");
        }
    }
    public LocalEquipmentRepairDefinition? FindRepair(uint template)=>resources.FindRepair(template);
    public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw Unavailable();
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw Unavailable();
    public uint SalePrice(uint template)=>throw Unavailable();
    public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw Unavailable();
    public void RequireNpc(LocalCharacter character,uint npc)=>throw Unavailable();
    private static InvalidDataException Unavailable()=>new("Repair scene only admits equipment repair");
}
