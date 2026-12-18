namespace Serve100.Game;

internal static class LocalGoldenAmplificationBooks
{
    // Exact identities from the 100CN stackable index; translated names can be shared by distinct items.
    // The client patch raises only explicit single-copy limits. Other native limits are retained.
    internal static bool Contains(uint id)=>id is
        8238 or 2683325 or 2683801 or 10008751 or 10008792 or 10147774 or 10316656 or 10319311 or
        490013881 or 490013884 or 490013944 or 490013976 or 490014109 or 490014179 or 490014494 or 490014567 or
        490016358 or 490016364 or 490016452 or 490016502 or 490016534 or 490016585 or 490017081 or 490017170 or
        490017668 or 490017938 or 490018511 or 490018891 or 490019066 or 490019316 or 490019397 or 490019804 or
        490019878 or 490019956 or 490020104 or 490020111 or 490020519 or 490020544 or 490020566 or 490020749 or
        490020776 or 490021291 or 490021297 or 490021362 or 490021696 or 490021953 or 490022048 or 490022147 or
        490022153 or 490022723 or 490022946 or 490022988 or 490023018 or 490023120 or 490023412 or 490023441 or
        490023484 or 490023576 or 490023582 or 490023636 or 490701647 or 490704586 or 490705124 or 490705229 or
        490705410 or 490705411 or 490705434 or 490705692 or 490706024 or 490706305 or 490706438 or 490706508 or
        490706540 or 490706731 or 490706781 or 490706847 or 490707058 or 490707206 or 490707207 or 490707236 or
        490707586 or 490707756 or 490707924 or 490707979 or 490707984 or 490707986 or 490707993 or 490708643 or
        490708823 or 490708897 or 490708979 or 490709169 or 490709312 or 490709385 or 490709418 or 490709503 or
        490709656 or 490709675 or 490709678 or 490709679;

    internal static Dictionary<Guid,uint> Pack(IEnumerable<LocalItemAsset> candidates)
    {
        var changed=new Dictionary<Guid,uint>();
        var partial=new List<LocalItemAsset>();
        foreach(var source in candidates)
        {
            if(source.Attributes.Locked||!Contains(source.Template.TemplateId)||source.Template.Kind!=LocalItemKind.Stackable)continue;
            uint left=source.Count;
            for(int i=0;i<partial.Count&&left>0;i++)
            {
                var target=partial[i];
                if(target.Count==target.Template.StackLimit||!LocalItemRules.Stack(target,source))continue;
                uint take=Math.Min(left,target.Template.StackLimit-target.Count);
                uint count=target.Count+take;
                changed[target.InstanceId]=count;
                partial[i]=target with{Count=count};
                left-=take;
            }
            if(left!=source.Count)changed[source.InstanceId]=left;
            if(left>0&&left<source.Template.StackLimit)partial.Add(source with{Count=left});
        }
        return changed;
    }
}
