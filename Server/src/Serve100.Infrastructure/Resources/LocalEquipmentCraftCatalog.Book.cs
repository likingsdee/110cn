using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    // etc/amplifyitem.etc is the global amplification book registry. Every book id
    // appears under invest (0), reinvest (1) or random upgrade (2) with the attribute
    // option the client may pick and how many books one use consumes.
    private sealed record AmplifyBookRegistration(byte Action,uint ItemId,int MaterialCount,int Option,int MaximumUpgradeLevel);
    private sealed record PurifyRegistration(uint ItemId,int MaterialCount,bool ClearOnly);

    private ImmutableDictionary<uint,AmplifyBookRegistration> _amplifyBooks=ImmutableDictionary<uint,AmplifyBookRegistration>.Empty;
    private ImmutableDictionary<uint,PurifyRegistration> _purifyMaterials=ImmutableDictionary<uint,PurifyRegistration>.Empty;
    private ImmutableArray<(int Value,int Weight)> _amplifyRandomTypes=ImmutableArray<(int Value,int Weight)>.Empty;
    private ImmutableDictionary<int,float> _amplifyRarityWeights=ImmutableDictionary<int,float>.Empty;
    private float _amplifyLevelWeight=0.01f;
    private int _amplifyBaseOptionValue=5;
    private int _amplifyMinimumLevel=55;
    private bool _amplifyPrepared;

    public ushort InitialAmplificationValue(LocalEquipmentCraftEquipmentDefinition equipment)
    {
        PrepareAmplifyBooks();
        float rarityWeight=_amplifyRarityWeights.GetValueOrDefault(equipment.Rarity,1.0f);
        double value=equipment.MinimumLevel*_amplifyLevelWeight*rarityWeight*_amplifyBaseOptionValue;
        return checked((ushort)Math.Clamp((int)Math.Round(value,MidpointRounding.AwayFromZero),1,ushort.MaxValue));
    }

    internal ushort StarterWeaponBase(uint id)
    {
        string path=_resources.Resolve("equipment",id);
        var prepared=_resources.Cached(EquipmentCacheNamespace,id.ToString(System.Globalization.CultureInfo.InvariantCulture)+"|"+path,
            ()=>new EquipmentPreparation(ReadEquipment(id,path)));
        if(prepared.Definition is not {TargetEquipmentSlot:12,MinimumLevel:105,Rarity:4,CanAmplify:true,CanForge:true} weapon)
            throw new InvalidDataException($"Unsupported starter weapon {id}");
        return InitialAmplificationValue(weapon);
    }

    private void PrepareAmplifyBooks()
    {
        if(_amplifyPrepared)return;
        _amplifyPrepared=true;
        const string path="etc/amplifyitem.etc";
        string? text=_resources.OptionalText(path);
        if(text is null)return;

        var options=new Dictionary<string,int>(StringComparer.Ordinal);
        string[] mapping=CraftTokens(CommerceResourceTexts.Section(text,"option mapping table"));
        if(mapping.Length<2 || mapping.Length%2!=0)
            throw new InvalidDataException("Amplification option mapping requires name/number pairs");
        for(int at=0;at<mapping.Length;at+=2)
        {
            string name=OptionName(mapping[at]);
            if(!options.TryAdd(name,CraftInt(mapping[at+1],6)))
                throw new InvalidDataException("Amplification option mapping repeats "+name);
        }

        var randomTypes=ImmutableArray.CreateBuilder<(int Value,int Weight)>();
        string[] data=CraftTokens(CommerceResourceTexts.Section(text,"option data"));
        if(data.Length==0 || data.Length%3!=0)
            throw new InvalidDataException("Amplification option weights require name/weight pairs");
        int baseOptionValue=5;
        for(int at=0;at<data.Length;at+=3)
        {
            int type=Option(options,OptionName(data[at]),1,4);
            int weight=CraftInt(data[at+1],int.MaxValue);
            int baseVal=CraftInt(data[at+2],1000);
            if(weight<=0)throw new InvalidDataException("Amplification option weight cannot be zero");
            if(baseVal>0)baseOptionValue=baseVal;
            randomTypes.Add((type,weight));
        }
        if(randomTypes.Count==0)throw new InvalidDataException("Amplification option weights are empty");

        float levelWeight=0.01f;
        string levelWeightRaw=CommerceResourceTexts.Section(text,"amplification weight by level").Trim();
        if(levelWeightRaw.Length>0 && float.TryParse(levelWeightRaw,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float lw) && lw>0)
            levelWeight=lw;
        var rarityWeights=ImmutableDictionary.CreateBuilder<int,float>();
        string rarityWeightRaw=CommerceResourceTexts.Section(text,"rarity weight").Trim();
        if(rarityWeightRaw.Length>0)
        {
            var rwTokens=CraftTokens(rarityWeightRaw);
            for(int at=0;at+1<rwTokens.Length;at+=2)
            {
                int r=rwTokens[at].Trim('`').ToLowerInvariant() switch
                {
                    "common"=>0,"uncommon"=>1,"rare"=>2,"unique"=>3,"epic"=>4,"chronicle"=>5,"legendary"=>6,"mythology"=>7,_=>-1
                };
                if(r>=0 && float.TryParse(rwTokens[at+1],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float w) && w>0)
                    rarityWeights[r]=w;
            }
        }

        string[] constants=CraftTokens(CommerceResourceTexts.Section(text,"equip level const"));
        if(constants.Length!=1)throw new InvalidDataException("Amplification equipment level constant requires one operand");
        int minimum=CraftInt(constants[0],100);
        if(minimum<=0)throw new InvalidDataException("Amplification equipment level constant is invalid");

        var registrations=new Dictionary<uint,AmplifyBookRegistration>();
        var conflicts=new HashSet<uint>();
        void Section(string tag,byte action,int stride)
        {
            string[] tokens=CraftTokens(CommerceResourceTexts.Section(text,tag));
            if(tokens.Length==0 || tokens.Length%stride!=0)
                throw new InvalidDataException("Amplification book registrations require fixed strides: "+tag);
            for(int at=0;at<tokens.Length;at+=stride)
            {
                int option=Option(options,OptionName(tokens[at]),1,6);
                uint id=checked((uint)CraftInt(tokens[at+1],int.MaxValue));
                int count=CraftInt(tokens[at+2],1000);
                if(id==0 || count<=0)throw new InvalidDataException("Amplification book registration is invalid");
                int maximum=stride==4?CraftInt(tokens[at+3],255):0;
                var row=new AmplifyBookRegistration(action,id,count,option,maximum);
                if(registrations.TryGetValue(id,out var prior))
                {
                    if(prior!=row)conflicts.Add(id);
                    continue;
                }
                registrations.Add(id,row);
            }
        }
        Section("invest option",0,3);
        Section("reinvest option",1,4);
        Section("random invest upgrade option",2,3);
        foreach(uint id in conflicts)registrations.Remove(id);

        var purifies=new Dictionary<uint,PurifyRegistration>();
        if(_resources.BudgetPolicy.IsClient110)
        {
            var script=CraftScript(text);
            foreach(var field in script.Fields)
            {
                bool? clearOnly=field.Name switch
                {
                    "purify material" or "gold purify material"=>false,
                    "purify only material" or "purify only cera material"=>true,
                    _=>null
                };
                if(clearOnly is null)continue;
                var tokens=CraftTokens(field.Value);
                if(tokens.Length<2)continue;
                uint id=checked((uint)CraftInt(tokens[0],int.MaxValue));
                int count=CraftInt(tokens[1],1000);
                if(id==0 || count<=0 || registrations.ContainsKey(id))continue;
                purifies.TryAdd(id,new(id,count,clearOnly.Value));
            }
        }

        _amplifyMinimumLevel=minimum;
        _amplifyLevelWeight=levelWeight;
        _amplifyBaseOptionValue=baseOptionValue;
        _amplifyRarityWeights=rarityWeights.ToImmutable();
        _amplifyRandomTypes=randomTypes.ToImmutable();
        _amplifyBooks=registrations.ToImmutableDictionary(row=>row.Key,row=>row.Value);
        _purifyMaterials=purifies.ToImmutableDictionary(row=>row.Key,row=>row.Value);
    }
    private static string OptionName(string token)
    {
        if(token.Length>=2 && token[0]=='`' && token[^1]=='`')return token[1..^1];
        throw new InvalidDataException("Amplification option name requires backticks");
    }
    private static int Option(Dictionary<string,int> options,string name,int minimum,int maximum)
        =>options.TryGetValue(name,out int option) && option>=minimum && option<=maximum
            ?option:throw new InvalidDataException("Amplification option is unsupported: "+name);

    // A book parsed from its own random-value section still needs the archive
    // registration: action and option decide how the client's selection is read.
    private LocalEquipmentTicketDefinition AttachRegistration(LocalEquipmentTicketDefinition ticket)
    {
        if(!_amplifyBooks.TryGetValue(ticket.TemplateId,out var registration))return ticket;
        return ticket with
        {
            BookAction=registration.Action,BookOption=registration.Option,BookMaterialCount=registration.MaterialCount,
            BookMaximumUpgradeLevel=registration.MaximumUpgradeLevel,BookMinimumLevel=_amplifyMinimumLevel,
            BookTypeWeights=RegistrationTypes(registration.Option)
        };
    }
    // Books without ticket/random sections (invest and reinvest) exist only as
    // registrations, so their definition comes entirely from the archive.
    private LocalEquipmentTicketDefinition? RegisteredBook(uint id,string path,string text)
    {
        if(!_amplifyBooks.TryGetValue(id,out var registration))return null;
        if(!CommerceResourceTexts.Section(text,"stackable type").Contains("[etc]",StringComparison.OrdinalIgnoreCase))
            return null;
        ImmutableArray<(int Value,int Weight)> levels=ImmutableArray<(int Value,int Weight)>.Empty;
        if(registration.Action==2)
        {
            string random=CommerceResourceTexts.Section(text,"amplification random value").Trim();
            if(random.Length==0)return null;
            var tokens=CraftTokens(random);
            if(tokens.Length<2 || tokens.Length%2!=0 || tokens.Length>64)
                throw new InvalidDataException("Amplification book random values require pairs");
            var values=ImmutableArray.CreateBuilder<(int Value,int Weight)>(tokens.Length/2);
            for(int at=0;at<tokens.Length;at+=2)
            {
                int level=CraftInt(tokens[at],31),weight=CraftInt(tokens[at+1],100000);
                if(level<1 || weight==0)throw new InvalidDataException("Amplification book random value is unsupported");
                values.Add((level,weight));
            }
            levels=values.MoveToImmutable();
        }
        return new(id,LocalEquipmentTicketKind.Book,0,levels,_resources.Hash(path))
        {
            BookAction=registration.Action,BookOption=registration.Option,BookMaterialCount=registration.MaterialCount,
            BookMaximumUpgradeLevel=registration.MaximumUpgradeLevel,BookMinimumLevel=_amplifyMinimumLevel,
            BookTypeWeights=RegistrationTypes(registration.Option)
        };
    }
    private LocalEquipmentTicketDefinition? RegisteredPurify(uint id,string path,string text)
    {
        if(!_purifyMaterials.TryGetValue(id,out var registration))return null;
        string stkType=CommerceResourceTexts.Section(text,"stackable type");
        if(!stkType.Contains("[etc]",StringComparison.OrdinalIgnoreCase)
            && !stkType.Contains("[waste]",StringComparison.OrdinalIgnoreCase)
            && !stkType.Contains("[town and dungeon]",StringComparison.OrdinalIgnoreCase))
            return null;
        return new(id,registration.ClearOnly?LocalEquipmentTicketKind.PurifyClear:LocalEquipmentTicketKind.Purify,0,
            ImmutableArray<(int Value,int Weight)>.Empty,_resources.Hash(path))
        {
            BookAction=-1,
            BookOption=6,
            BookMaterialCount=registration.MaterialCount,
            BookMinimumLevel=_amplifyMinimumLevel,
            BookTypeWeights=_amplifyRandomTypes
        };
    }
    private ImmutableArray<(int Value,int Weight)> RegistrationTypes(int option)
        =>option==6?_amplifyRandomTypes
            :option is >=1 and <=4?ImmutableArray.Create((option,1))
            :ImmutableArray<(int Value,int Weight)>.Empty;
}
