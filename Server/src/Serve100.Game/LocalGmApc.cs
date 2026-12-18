using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public enum LocalGmApcFaction : byte { Friendly,Neutral,Enemy }
public sealed record LocalGmApcDefinition(uint Code,string Hash);
public sealed record LocalGmApcSpawn(ushort Actor,uint Code,byte Level,LocalGmApcFaction Faction,byte X,byte Y,uint Map,string ResourceHash);

public static class LocalGmApcRules
{
    public const string Usage="用法：//apc 编号 [等级(-1跟随角色)] [友方/中立/敌方或0/1/2]";
    public static bool Parse(string[] words,out LocalGmRequest? request,out string? reason)
    {
        request=null;reason=Usage;
        if(words.Length is <2 or >4||!uint.TryParse(words[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint code)
            ||code is 0 or >80000)return false;
        int level=-1;var faction=LocalGmApcFaction.Friendly;
        if(words.Length>=3&&(!int.TryParse(words[2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out level)
            ||level is not (-1 or >=1 and <=100)))return false;
        if(words.Length==4)
        {
            faction=words[3].ToLowerInvariant() switch
            {"0" or "友方" or "friendly" or "friend"=>LocalGmApcFaction.Friendly,
             "1" or "中立" or "neutral"=>LocalGmApcFaction.Neutral,
             "2" or "敌方" or "enemy"=>LocalGmApcFaction.Enemy,_=>(LocalGmApcFaction)255};
            if(!Enum.IsDefined(faction))return false;
        }
        request=new(LocalGmOperation.Apc,code){Level=level,Faction=faction};reason=null;return true;
    }
    public static bool InRoom(LocalGmApcSpawn apc,LocalDungeonState run)=>!run.InCinematicLayer
        &&run.Room is {} room&&run.InitializedRooms.Contains((room.X,room.Y))
        &&run.InitializedRooms.Contains((apc.X,apc.Y))
        &&(apc.X==room.X&&apc.Y==room.Y&&apc.Map==room.MapId
            ||apc.Faction==LocalGmApcFaction.Friendly
                &&run.Definition?.Rooms.Any(r=>r.X==apc.X&&r.Y==apc.Y&&r.MapId==apc.Map)==true);
    public static IEnumerable<LocalGmApcSpawn> Followers(LocalDungeonState run)=>
        run.Phase==LocalDungeonPhase.Ready
            ?run.GmApcs.Where(apc=>apc.Faction==LocalGmApcFaction.Friendly
                &&!run.DeadActors.Contains(apc.Actor)&&InRoom(apc,run))
            :[];
    public static LocalGmOutcome Spawn(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonActorSpace? space,LocalGmRequest request,LocalGmApcDefinition? definition)
    {
        if(definition is null||definition.Code!=request.Id||definition.Hash.Length!=64||!definition.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("APC编号不存在或资源未准备完成");
        if(run.GmApcs.Length>=32)throw new InvalidDataException("本次副本已达到32个GM召唤上限，请重新进入副本");
        byte level=checked((byte)(request.Level==-1?account.Selected!.Level:request.Level));
        if(level is <1 or >100)throw new InvalidDataException("APC等级必须为1至100，或-1跟随角色");
        if(space is null)throw new InvalidDataException("副本对象编号空间尚未初始化");
        var allocation=space.Reserve(account.OwnerGuid,run.Definition!,1);
        var room=run.Room!;
        var apc=new LocalGmApcSpawn(allocation.First,request.Id,level,request.Faction,room.X,room.Y,room.MapId,definition.Hash);
        return new(LocalGmStatus.ApcSpawned,account,assets,LocalGmOperation.Apc,request.Id,1,Apply:true)
        {Apc=apc,ApcRun=run with {GmApcs=run.GmApcs.Add(apc)},ApcSpace=allocation.Next};
    }
}
