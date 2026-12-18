namespace Serve100.Game;

public sealed record LocalGuildCertificationIdentity(string Account,Guid Owner,long Epoch,ushort Character,string Name)
{
    public static LocalGuildCertificationIdentity Capture(LocalAccountSnapshot account)
        =>account.Selected is {} character?new(account.Account,account.OwnerGuid,account.Epoch,character.Id,character.Name)
            :throw new InvalidDataException("Guild certification requires a selected character");
    public bool Matches(LocalAccountSnapshot? account)=>account is {Selected:{} character}
        &&account.Account==Account&&account.OwnerGuid==Owner&&account.Epoch==Epoch&&character.Id==Character&&character.Name==Name;
}

// One bounded, original-session-owned invitation. A completed consent remains
// valid only for these identities and this checked name/introduction.
public sealed record LocalGuildCertification(Guid Nonce,LocalGuildCertificationIdentity? Creator,
    LocalGuildCertificationIdentity? Witness,string Name,string Introduction,long Expires,bool Accepted,bool Ended):IModuleState
{
    public static LocalGuildCertification Empty {get;}=new(Guid.Empty,null,null,"","",0,false,true);
    public bool Active=>Nonce!=Guid.Empty&&!Ended;
    public bool Pending(long now)=>Active&&Witness is not null&&!Accepted&&Expires>now;
    public LocalGuildCertification Finish()=>this with{Ended=true,Accepted=false};
}
