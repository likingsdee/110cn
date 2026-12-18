using System.Collections.Immutable;

namespace Serve100.Game;

public abstract record LocalRuneSocketCommand(ushort Sequence,ushort Socket):SessionCommand;
public sealed record LocalRuneEquipCommand(ushort Sequence,ushort Socket,ushort SourceSlot,uint TemplateId):LocalRuneSocketCommand(Sequence,Socket);
public sealed record LocalRuneUnequipCommand(ushort Sequence,ushort Socket):LocalRuneSocketCommand(Sequence,Socket);

public static class LocalRuneStoneRules
{
    internal static bool TryReturnSocketedRunes(List<LocalSpecialAsset> rows,ushort wornSlot,long now)
    {
        int firstSocket=320+3*(wornSlot-LocalRuneAssetsRules.FirstWornSlot);
        var stones=rows.Where(r=>r.Location==46&&r.Slot>=firstSocket&&r.Slot<firstSocket+3).OrderBy(r=>r.Slot).ToArray();
        if(stones.Length==0)return true;
        if(stones.Any(r=>r.Attributes.Locked||r.Attributes.ExpiresAt<=now))
            return false;
        var occupied=rows.Where(r=>r.Location==46).Select(r=>(int)r.Slot).ToHashSet();
        var free=Enumerable.Range(LocalRuneAssetsRules.FirstRuneBagSlot,
            LocalRuneAssetsRules.LastRuneBagSlot-LocalRuneAssetsRules.FirstRuneBagSlot+1)
            .Where(slot=>!occupied.Contains(slot)).Take(stones.Length).ToArray();
        if(free.Length!=stones.Length)return false;
        for(int i=0;i<stones.Length;i++)rows[rows.IndexOf(stones[i])]=stones[i] with {Slot=(ushort)free[i]};
        return true;
    }
    public static bool ValidTemplate(LocalSpecialTemplate template)=>template is {Kind:LocalSpecialItemKind.RuneStone,WornSlot:320,MaximumDurability:0,
        RuneStone:{Job:<=16,Rarity:<=3,Camp:>=1 and <=5,SkillIndex:>0 and <=ushort.MaxValue,GrowTypes:>0 and <64} stone}
        &&template.UsableJobs==(stone.Job<16?(ushort)(1<<stone.Job):ushort.MaxValue)&&template.MinimumLevel==(stone.Rarity==3?100:95)
        &&(stone.Job is 9 or 10?stone.GrowTypes==1:(stone.GrowTypes&1)==0);
    public static bool Valid(LocalSpecialAsset row)=>ValidTemplate(row.Template)&&row.RuneStone is not null
        &&row.Attributes.QualitySeed==1&&row.Attributes.Durability==0&&row.Core153.Length==153;
    public static LocalSpecialAssetGrant Create(LocalSpecialTemplate template,LocalItemAttributes attributes,ImmutableArray<byte> core)
    {
        var detail=new LocalRuneStoneDetail(Guid.Empty);
        var probe=new LocalSpecialAsset(Guid.Empty,template,46,0,attributes,core){RuneStone=detail};
        if(!Valid(probe))throw new InvalidDataException("Rune stone acquisition requires one complete native instance");
        return new(template,attributes,core){RuneStone=detail};
    }
    public static LocalAssetMove Request(LocalGameplayProfile profile,LocalRuneSocketCommand command)
    {
        if(command.Socket is <320 or >328)throw new InvalidDataException("Rune socket is outside native320..328 endpoints");
        var rows=profile.SpecialAssets.Items;
        var socket=rows.SingleOrDefault(r=>r.Location==46&&r.Slot==command.Socket);
        if(command is LocalRuneEquipCommand equip)
        {
            if(equip.SourceSlot is <LocalRuneAssetsRules.FirstRuneBagSlot or >328||equip.SourceSlot==equip.Socket||equip.TemplateId is 0 or uint.MaxValue)
                throw new InvalidDataException("Rune source is outside distinct shared bag and socket endpoints");
            return new(command.Sequence,46,equip.SourceSlot,equip.TemplateId,1,46,command.Socket,socket?.Template.TemplateId??0,socket is null?0u:1u,uint.MaxValue,0,0);
        }
        if(socket is null)throw new InvalidDataException("Rune socket is empty");
        int free=Enumerable.Range(LocalRuneAssetsRules.FirstRuneBagSlot,240).FirstOrDefault(n=>rows.All(r=>r.Location!=46||r.Slot!=n),-1);
        if(free<0)throw new InvalidDataException("Rune bag has no free slot for removal");
        return new(command.Sequence,46,command.Socket,socket.Template.TemplateId,1,46,(ushort)free,0,0,uint.MaxValue,0,0);
    }
    public static (LocalGameplayProfile Next,LocalAssetMoveResult Result) Plan(LocalAccountSnapshot account,LocalGameplayProfile profile,LocalAssetMove request)
    {
        LocalSpecialAssetsRules.Validate(profile.SpecialAssets);
        if(request.SourceList!=46||request.DestinationList!=46||request.SourceSlot is <80 or >328||request.DestinationSlot is <80 or >328
            ||request.SourceSlot==request.DestinationSlot||request.SourceSlot<320&&request.DestinationSlot<320
            ||request.Count!=1||request.DestinationStack>1||request.ActorIndex!=uint.MaxValue||request.State0!=0||request.State1!=0)
            throw new InvalidDataException("Rune socket move is outside its native complete-instance route");
        var rows=profile.SpecialAssets.Items.ToList();
        var source=rows.SingleOrDefault(r=>r.Location==46&&r.Slot==request.SourceSlot);
        var target=rows.SingleOrDefault(r=>r.Location==46&&r.Slot==request.DestinationSlot);
        if(source is null||source.Template.Kind!=LocalSpecialItemKind.RuneStone||source.Template.TemplateId!=request.SourceTemplate
            ||(target?.Template.TemplateId??0)!=request.DestinationTemplate||target is not null&&target.Template.Kind!=LocalSpecialItemKind.RuneStone)
            throw new InvalidDataException("Rune move does not match its complete endpoint instances");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        void Check(LocalSpecialAsset row)
        {if(row.Attributes.Locked||row.Attributes.ExpiresAt is {} expiry&&expiry<=now)throw new InvalidDataException("Rune instance is locked or expired");}
        Check(source);if(target is not null)Check(target);
        void Wear(LocalSpecialAsset row,ushort socket)
        {
            ushort worn=(ushort)(34+(socket-320)/3);
            if(!rows.Any(r=>r.Location==3&&r.Slot==worn&&r.Template.Kind==LocalSpecialItemKind.RuneTotem))
                throw new InvalidDataException("Rune equipment requires the corresponding worn talisman");
            var stone=row.Template.RuneStone!;var wearer=account.Selected!;
            if(stone.Job!=wearer.Job||(stone.GrowTypes&(1<<(profile.Progression.GrowType&15)))==0||wearer.Level<row.Template.MinimumLevel)
                throw new InvalidDataException("Rune does not match the wearer's level or profession");
        }
        if(request.DestinationSlot>=320)Wear(source,request.DestinationSlot);
        if(target is not null&&request.SourceSlot>=320)Wear(target,request.SourceSlot);
        rows[rows.IndexOf(source)]=source with {Slot=request.DestinationSlot};
        if(target is not null)rows[rows.IndexOf(target)]=target with {Slot=request.SourceSlot};
        var next=profile with {SpecialAssets=profile.SpecialAssets with {Items=rows.ToImmutableArray()}};
        LocalSpecialAssetsRules.ValidateSpecialTransition(profile,next);
        return(next,new(46,request.SourceSlot,1,46,request.DestinationSlot));
    }
}
