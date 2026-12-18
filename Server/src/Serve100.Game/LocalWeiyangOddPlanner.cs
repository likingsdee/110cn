using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Pure prepared-resource planning. The asset owner alone authorizes inputs and commits materials/UIDs.</summary>
public sealed partial class LocalWeiyangOddPlanner(ILocalWeiyangOddCatalog catalog)
{
    private sealed class Context
    {
        private readonly SortedDictionary<string,LocalWeiyangOddSource> _sources=new(StringComparer.Ordinal);
        public void Add(LocalWeiyangOddSource source)
        {
            if(string.IsNullOrWhiteSpace(source.Path)||!LocalWeiyangSampling.IsHash(source.Hash))throw Bad("Resource source is incomplete");
            if(_sources.TryGetValue(source.Path,out var old)&&old!=source)throw Bad("Resource source changed during planning");
            _sources[source.Path]=source;
        }
        public ImmutableArray<LocalWeiyangOddSource> Sources=>_sources.Values.ToImmutableArray();
    }
    public LocalWeiyangOddPlan Generate(uint template,int floor,Func<int,int> random)
    {var draw=new LocalWeiyangSampling.Draw(random);return GenerateCore(template,floor,draw.Next) with {Samples=draw.Samples};}
    public LocalWeiyangOddPlan Compound(LocalWeiyangOddInput first,LocalWeiyangOddInput second,int floor,bool onlyMaterial,Func<int,int> random)
    {var draw=new LocalWeiyangSampling.Draw(random);return CompoundCore(first,second,floor,onlyMaterial,draw.Next) with {Samples=draw.Samples};}
    public void Revalidate(LocalWeiyangOddPlan plan)
    {
        bool policy=plan.Operation switch
        {
            LocalWeiyangOddOperation.Generate=>SupportsGenerationPolicy(plan.Policy),
            LocalWeiyangOddOperation.Compound=>plan.Policy is LocalWeiyangSampling.Policy or RealCompoundPolicy or PositiveCompoundPolicy or ProtectedCompoundPolicy,
            _=>plan.Policy==LocalWeiyangSampling.Policy
        };
        if(!policy||plan.Inputs.IsDefault||plan.Samples.IsDefault||plan.Sources.IsDefault||plan.Costs.IsDefault)
            throw Bad("Odd plan is incomplete or has an unsupported policy");
        var replay=new LocalWeiyangSampling.Replay(plan.Samples);
        LocalWeiyangOddPlan expected=plan.Operation switch
        {
            LocalWeiyangOddOperation.Generate when plan.Inputs.IsEmpty=>GenerateCore(plan.TemplateId,plan.Floor,replay.Next,plan.Policy),
            LocalWeiyangOddOperation.Compound when plan.Inputs.Length==2=>CompoundCore(plan.Inputs[0],plan.Inputs[1],plan.Floor,plan.OnlyMaterial,replay.Next,plan.Policy),
            LocalWeiyangOddOperation.Seal when plan.Inputs.Length==1=>Seal(plan.Inputs[0]),
            _=>throw Bad("Odd plan input shape is invalid")
        };
        replay.Complete();expected=expected with {Samples=plan.Samples};
        if(expected.Policy!=plan.Policy||expected.TemplateId!=plan.TemplateId||expected.State!=plan.State||expected.TradeState!=plan.TradeState
            ||expected.Operation!=plan.Operation||expected.Floor!=plan.Floor||expected.OnlyMaterial!=plan.OnlyMaterial
            ||!expected.Inputs.SequenceEqual(plan.Inputs)||!expected.Costs.SequenceEqual(plan.Costs)||!expected.Sources.SequenceEqual(plan.Sources))
            throw Bad("Odd frozen plan conflicts with its inputs or current resource facts");
    }
    private LocalWeiyangOddTemplate Template(uint id,Context context)
    {
        var template=catalog.GetTemplate(id)??throw Bad("Odd template is not registered");context.Add(template.Source);
        if(template.TemplateId!=id||template.SubType>1||template.Rarity is not (2 or 3 or 4 or 6)
            ||template.AttachType is not ("[sealing]" or "[trade]")||template.MountingSlots.IsDefaultOrEmpty)
            throw Bad("Odd template facts are not executable");
        return template;
    }
    private LocalWeiyangOddOptionResources Options(Context context)
    {
        var options=catalog.GetOptionResources();context.Add(options.Source);
        if(options.OddPowerSeparation<=0)throw Bad("Odd separation is invalid");return options;
    }
    private static string Slot(byte mounting)=>mounting switch {0=>"[real]",1=>"[virtual_red]",2=>"[virtual_blue]",3=>"[virtual_green]",_=>throw Bad("Odd mounting is invalid")};
    private LocalWeiyangOddOptionDefinition Definition(byte type,byte mounting,Context context)
    {
        if(!LocalWeiyangOddNativeTypes.TryGetKey(type,out string key))throw Bad("Odd option type is unknown");
        var definition=catalog.GetOption(key,Slot(mounting))??throw Bad("Odd option has no executable definition");
        context.Add(definition.Source);
        if(definition.Key!=key||definition.MountingSlot!=Slot(mounting)||definition.NativeColumns.Length!=7
            ||definition.NativeColumns[0]>definition.NativeColumns[1])throw Bad("Odd option facts are incomplete");
        return definition;
    }
    private LocalWeiyangOddTemplate Input(LocalWeiyangOddInput input,Context context)
    {
        if(input is null||input.State is null)throw Bad("Odd input is missing");
        var template=Template(input.TemplateId,context);Options(context);
        if(template.AttachType=="[trade]"?input.TradeState!="trade":input.TradeState is not ("seal" or "unseal"))throw Bad("Odd trade state conflicts with its template");
        var options=input.State.EnumerateOptions().ToArray();if(options.Length is <1 or >4)throw Bad("Odd input options are incomplete");
        foreach(var option in options)
        {
            if(template.SubType==0?option.MountingId!=0||option.Value is <-128 or >127:option.MountingId is <1 or >3||option.Value is <1 or >255)
                throw Bad("Odd option does not fit its native representation");
            if(!template.MountingSlots.Contains(Slot(option.MountingId)))throw Bad("Odd color is absent from its template");
            var definition=Definition(option.TypeId,option.MountingId,context);
            if(option.Value==0||option.Value<definition.NativeColumns[0]||option.Value>definition.NativeColumns[1])throw Bad("Odd option value is outside its prepared definition");
        }
        return template;
    }
    private LocalWeiyangOddFloorPool Floor(int floor,Context context)
    {
        if(floor is <1 or >18)throw Bad("Odd floor is invalid");
        var pool=catalog.GetFloorPool(floor)??throw Bad("Odd floor pool is missing");context.Add(pool.Source);
        if(pool.Floor!=floor)throw Bad("Odd floor pool identity conflicts");return pool;
    }
    private static LocalWeiyangOddState State(IReadOnlyList<LocalWeiyangOddOption> options)
    {
        if(options.Count is <1 or >4)throw Bad("Odd output option count is invalid");
        return new(options[0],options.Count>1?options[1]:null,options.Count>2?options[2]:null,options.Count>3?options[3]:null);
    }
    internal static string Rarity(byte rarity)=>rarity switch {2=>"rare",3=>"unique",6=>"legendary",4=>"epic",_=>throw Bad("Odd rarity is unknown")};
    private static string Kind(LocalWeiyangOddTemplate template)=>template.SubType==0?"odd real":"odd virtual";
    private static ImmutableArray<LocalWeiyangOddMaterial> Sum(IEnumerable<LocalWeiyangOddMaterial> rows)
    {
        var totals=new SortedDictionary<uint,uint>();
        foreach(var row in rows)
        {
            if(row.TemplateId==uint.MaxValue||row.Count==0)throw Bad("Odd cost identity or count is invalid");
            try{totals[row.TemplateId]=checked(totals.GetValueOrDefault(row.TemplateId)+row.Count);}catch(OverflowException){throw Bad("Odd material total overflows");}
        }
        return totals.Select(row=>new LocalWeiyangOddMaterial(row.Key,row.Value)).ToImmutableArray();
    }
    private static InvalidDataException Bad(string message)=>new(message);
}
