using System.ComponentModel;

internal static class DiscoveryIdentitySelfTests
{
    internal static void Run(Action<bool,string> check, Action<Action,string> refuses)
    {
        int images=0;
        var dead=Native.ReadIdentity(()=>(42,1000,1400),()=>{images++;throw new Win32Exception(5);});
        check(dead.Exited==1400 && dead.Image=="" && images==0,"已退出候选不查询路径也不获得缓存身份");
        int reads=0;
        var raced=Native.ReadIdentity(()=>(42,1000,++reads==1?0:1400),()=>throw new Win32Exception(5));
        check(raced.Exited==1400 && raced.Image=="" && reads==2,"候选在路径查询期间退出后忽略该候选");
        var failure=new Win32Exception(5);Exception? actual=null;
        try { Native.ReadIdentity(()=>(42,1000,0),()=>throw failure); } catch(Exception e){actual=e;}
        check(ReferenceEquals(actual,failure),"存活候选权限失败保留原异常");
        foreach(bool pidChanged in new[]{true,false})
        {
            reads=0;
            refuses(()=>Native.ReadIdentity(()=>++reads==1?(42,1000,0):(pidChanged?43:42,pidChanged?1000:1001,1400),
                ()=>throw new Win32Exception(5)),"退出复核仍拒绝候选PID或创建时间漂移");
        }
        reads=0;
        refuses(()=>Native.ReadIdentity(()=>++reads==1?(42,1000,0):(43,1000,0),()=>@"C:\client\DNF.exe"),
            "路径读取成功也必须复核同一进程");
        reads=0;
        var late=Native.ReadIdentity(()=>(42,1000,++reads==1?0:1400),()=>@"C:\client\helper.exe");
        check(late.Exited==1400,"路径读取后退出按最终寿命返回，不能作为存活候选");
        var live=Native.ReadIdentity(()=>(42,1000,0),()=>@"C:\client\DNF.exe");
        check(live.Created==1000 && live.Exited==0 && live.Image==@"C:\client\DNF.exe","存活候选保留完整路径与创建时间");
    }
}
