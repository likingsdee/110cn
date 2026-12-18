namespace Serve100.Game;

/// <summary>Mounting is frozen domain metadata; native raw80/raw84 carry only type and value bytes.</summary>
public sealed record LocalWeiyangOddOption(byte TypeId,int Value,byte MountingId);

/// <summary>Four native option positions. Power is derived; unexplained raw88..8F bytes are not invented fields.</summary>
public sealed record LocalWeiyangOddState(LocalWeiyangOddOption? First=null,LocalWeiyangOddOption? Second=null,
    LocalWeiyangOddOption? Third=null,LocalWeiyangOddOption? Fourth=null)
{
    public IEnumerable<LocalWeiyangOddOption> EnumerateOptions()
    {
        if(First is not null)yield return First;
        if(Second is not null)yield return Second;
        if(Third is not null)yield return Third;
        if(Fourth is not null)yield return Fourth;
    }
}
