namespace Serve100.Game;

// Server operation policy, not a PVF duration. Fixed dates survive process restarts.
public sealed record LocalBattlePassSchedule(long StartsAt,long EndsAt)
{
    public static LocalBattlePassSchedule Disabled {get;}=new(0,0);
    public static LocalBattlePassSchedule Permanent {get;}=new(0,0){IsPermanent=true};
    public bool IsPermanent {get;init;}
    // N108 already permits an absent event-specific time tail. Permanent mode
    // has no deadline; never disguise the signed-2038 limit as an infinite date.
    public uint? ActivityEndsAt
    {
        get {Validate();return IsPermanent||this==Disabled?null:checked((uint)EndsAt);}
    }
    public void Validate()
    {
        if(IsPermanent)
        {
            if(StartsAt!=0||EndsAt!=0)throw new InvalidDataException("Permanent Battle Pass cannot also specify dates");
            return;
        }
        if(this==Disabled)return;
        if(StartsAt<=0||EndsAt<=StartsAt||EndsAt>int.MaxValue)
            throw new InvalidDataException("Battle Pass requires ordered native signed Unix-second dates");
    }
    public bool Active(DateTimeOffset now)=>IsPermanent||StartsAt>0&&now.ToUnixTimeSeconds()>=StartsAt&&now.ToUnixTimeSeconds()<EndsAt;
    public void RequireActive(DateTimeOffset now)
    {
        Validate();
        if(!Active(now))throw new InvalidDataException("Battle Pass season is outside its configured opening period");
    }
}
