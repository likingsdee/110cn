using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBackgroundEntitlement(byte Group,ushort Id,int ExpiresAt);
public sealed record LocalBackgroundState(ImmutableArray<LocalBackgroundEntitlement> Owned,byte SelectedGroup=0,ushort SelectedId=0)
{public static LocalBackgroundState Empty {get;}=new([]);}
public sealed partial record LocalAccountSnapshot
{public LocalBackgroundState Backgrounds {get;init;}=LocalBackgroundState.Empty;}
public sealed partial record LocalAssetsSnapshot
{public LocalBackgroundState Backgrounds {get;init;}=LocalBackgroundState.Empty;}

public static partial class LocalBackgroundRules
{
    public static void ValidateState(LocalBackgroundState state)
    {
        if(state is null||state.Owned.IsDefault||state.Owned.Length>64||state.SelectedGroup>1||state.SelectedId>short.MaxValue
            ||state.Owned.Any(row=>row is null||row.Group!=1||row.Id>short.MaxValue||row.ExpiresAt!=0)
            ||state.Owned.Select(row=>row.Id).Distinct().Count()!=state.Owned.Length
            ||!state.Owned.Select(row=>row.Id).SequenceEqual(state.Owned.Select(row=>row.Id).Order())
            ||state.SelectedGroup==1&&!state.Owned.Any(row=>row.Group==1&&row.Id==state.SelectedId))
            throw new InvalidDataException("Background account state is malformed or uses an unsupported expiry policy");
    }
    public static bool Same(LocalBackgroundState left,LocalBackgroundState right)
        =>left.SelectedGroup==right.SelectedGroup&&left.SelectedId==right.SelectedId&&left.Owned.SequenceEqual(right.Owned);
}
