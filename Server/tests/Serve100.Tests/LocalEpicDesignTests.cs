using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEpicDesignTests
{
    private const long Now=1794370000;
    private sealed class Catalog:ILocalEpicDesignCatalog
    {
        public LocalEpicDesignDefinition Definition=new(new(490708785,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64))
            {PvfGiftItem=true,ResourceExpiration=2000000000},ImmutableDictionary<uint,uint>.Empty.Add(100,101),1);
        public LocalEpicDesignTarget Input=new(new(100,LocalItemKind.Equipment,9,64,14,1,45,95,ushort.MaxValue,new('B',64)){WornSlotIsNative=true},"`[sealing]`");
        public LocalEpicDesignTarget Output=new(new(101,LocalItemKind.Equipment,9,64,14,1,50,100,ushort.MaxValue,new('C',64)){WornSlotIsNative=true},"`[trade]`");
        public LocalEpicDesignDefinition? Source(uint id)=>id==Definition.Source.TemplateId?Definition:null;
        public LocalEpicDesignTarget? Target(uint id)=>id==100?Input:id==101?Output:null;
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog) Fixture()
    {
        var c=new Catalog();var character=new LocalCharacter(1,0,"EPIC",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new('D',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=250}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var grant=LocalGiftBoxRules.Grant(c.Definition.Source,2,DateTimeOffset.FromUnixTimeSeconds(Now));
        var source=new LocalItemAsset(Guid.NewGuid(),c.Definition.Source,2,0,65,grant.Attributes,grant.Raw119,[]);
        var raw=Core(c.Input.Template.TemplateId,9,new(123456789,37,12));
        var target=new LocalItemAsset(Guid.NewGuid(),c.Input.Template,1,0,9,new(123456789,37,12),raw.ToImmutableArray(),[0x45,0x50,0x49,0x43,0xFF]);
        return(account,new(account.OwnerGuid,1,1,0,[]){Items=[source,target]},c);
    }
    private static LocalEpicDesignCommand Request()=>new(507,65,0,9);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Epic design136 preserves equipment UID every opaque byte and its own permanent output deadline",Rules);
        yield return("Epic design136 rejects changed source target sealed timed unsupported and forged plans",Guards);
        yield return("Epic design136 native selected-target request and common success failure ACK vectors",Wire);
        yield return("Epic design Host507 routes only136 and projects committed equipment with exact replay refusal",HostProjection);
        yield return("Epic design unknown COMMIT before or after storage retires owner without publishing or reapplying",UnknownCommit);
    }
    private static Task Rules()
    {
        var(a,b,c)=Fixture();var old=b.Items.Single(x=>x.Slot==9);var plan=LocalEpicDesignRules.Plan(a,b,Request(),c,Now);
        var changed=plan.Assets.Items.Single(x=>x.InstanceId==old.InstanceId);
        Check.Equal(c.Output.Template,changed.Template);Check.Equal(old.Attributes,changed.Attributes);
        Check.Bytes(ReplacedCore(old,101),changed.Raw119.ToArray());Check.True(LocalItemRules.Bytes(old.Detail,changed.Detail));
        Check.Equal(old.Slot,changed.Slot);Check.Equal(old.Location,changed.Location);Check.Equal(1u,plan.Assets.Items.Single(x=>x.Slot==65).Count);
        Check.True(changed.Attributes.ExpiresAt is null);Check.True(changed.Template.ResourceExpiration is null);
        LocalEpicDesignRules.ValidatePlan(a,b,plan);
        var worn=b with {Items=b.Items.Select(x=>x.InstanceId==old.InstanceId?x with {Location=3,Slot=14}:x).ToImmutableArray()};
        var wornPlan=LocalEpicDesignRules.Plan(a,worn,Request() with {TargetList=3,TargetSlot=14},c,Now);
        Check.Equal(old.InstanceId,wornPlan.Assets.Worn.Single().InstanceId);
        return Task.CompletedTask;
    }
    private static byte[] Core(uint template,ushort slot,LocalItemAttributes attributes)
    {
        var raw=new byte[119];BinaryPrimitives.WriteUInt16LittleEndian(raw,slot);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),template);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),attributes.QualitySeed);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),attributes.Durability);
        raw[10]=attributes.Reinforcement;raw[60]=2;BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(61),2500000);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(65),2500001);raw[75]=0xA5;
        return raw;
    }
    private static byte[] ReplacedCore(LocalItemAsset target,uint template)
    {
        var expected=target.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(expected,target.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),template);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),target.Attributes.QualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(11),target.Attributes.Durability);return expected;
    }
    private static Task Guards()
    {
        var(a,b,c)=Fixture();var target=b.Items.Single(x=>x.Slot==9);var source=b.Items.Single(x=>x.Slot==65);
        foreach(var request in new[]{Request() with {List=1},Request() with {Reserved=1},Request() with {Action=65},Request() with {TargetList=2},Request() with {TargetSlot=65536}})
            Check.Throws<InvalidDataException>(()=>LocalEpicDesignRules.Plan(a,b,request,c,Now));
        foreach(var changed in new[]{target with {Attributes=target.Attributes with {Locked=true}},target with {Attributes=target.Attributes with {Binding=1}},
            target with {Attributes=target.Attributes with {ExpiresAt=Now+100}},target with {Template=target.Template with {ResourceHash=new('E',64)}},
            target with {Raw119=target.Raw119.SetItem(10,13)},target with {Raw119=target.Raw119.SetItem(13,1)}})
            Check.Throws<InvalidDataException>(()=>LocalEpicDesignRules.Plan(a,b with {Items=[source,changed]},Request(),c,Now));
        Check.Throws<InvalidDataException>(()=>LocalEpicDesignRules.Plan(a,b,Request(),c,2000000000));
        var plan=LocalEpicDesignRules.Plan(a,b,Request(),c,Now);
        var altered=plan.Assets with {Items=plan.Assets.Items.Select(x=>x.InstanceId==target.InstanceId?x with {Detail=[]}:x).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalEpicDesignRules.ValidatePlan(a,b,plan with {Assets=altered}));
        c.Output=c.Output with {Template=c.Output.Template with {RelativeLifetimeSeconds=86400}};
        Check.Throws<InvalidDataException>(()=>LocalEpicDesignRules.Plan(a,b,Request(),c,Now));
        c.Output=c.Output with {Template=c.Output.Template with {RelativeLifetimeSeconds=0,MaximumDurability=36}};
        Check.Throws<InvalidDataException>(()=>LocalEpicDesignRules.Plan(a,b,Request(),c,Now));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        var dto=LocalQuestTicketPackets.Read(Convert.FromHexString("4100000000000088000000030000000E000000"));
        Check.Equal((ushort)65,dto.Slot);Check.Equal(136u,dto.Action);Check.Equal(3u,dto.Argument0);Check.Equal(14u,dto.Argument1);
        Check.Bytes(Convert.FromHexString("0141000088000000"),LocalQuestTicketPackets.Accepted(dto));
        Check.Bytes(Convert.FromHexString("00000041000088000000"),LocalQuestTicketPackets.Rejected(dto));
        return Task.CompletedTask;
    }
}
