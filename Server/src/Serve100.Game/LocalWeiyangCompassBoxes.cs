using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeiyangCompassBoxDefinition(string Path,string Hash,LocalGiftBoxDefinition Gift);
public interface ILocalWeiyangCompassBoxCatalog
{
    LocalWeiyangCompassBoxDefinition? GetBox(uint template);
    bool Owns(uint template)=>LocalWeiyangCompassBoxRules.Owns(template)||GetBox(template) is not null;
}
public sealed record LocalWeiyangCompassBoxRecipe(string Policy,uint BoxTemplate,string BoxPath,string BoxHash,
    int SelectedIndex,ImmutableArray<LocalWeiyangRandomSample> Samples,LocalWeiyangCompassPlan Compass)
{
    public ImmutableArray<LocalWeiyangCompassBoxDraw> AdditionalDraws {get;init;}=[];
    public ImmutableArray<LocalWeiyangCompassBoxDraw> Draws()=>[new(SelectedIndex,Samples,Compass),..AdditionalDraws];
}
public sealed record LocalWeiyangCompassBoxDraw(int SelectedIndex,ImmutableArray<LocalWeiyangRandomSample> Samples,LocalWeiyangCompassPlan Compass);
public sealed record LocalWeiyangCompassBoxPlan(LocalCashPackageOpenCommand Command,LocalItemAsset Source,
    LocalWeiyangCompassBoxRecipe Recipe,DateTimeOffset At,ImmutableArray<LocalAssetDebit> Debits,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalRewardReceipt Receipt,ushort ResultSlot)
{
    public LocalChannelTownScene? TownScene {get;init;}
    public ImmutableArray<ushort> AdditionalResultSlots {get;init;}=[];
    public ImmutableArray<ushort> ResultSlots()=>[ResultSlot,..AdditionalResultSlots];
}
