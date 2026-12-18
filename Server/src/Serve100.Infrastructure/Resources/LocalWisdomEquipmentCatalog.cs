using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Actual area78 item weights; explicitly inferred base triggers. No
/// support-drop or party pity counters are fabricated from unrelated fields.</summary>
public sealed class LocalWisdomEquipmentCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,
    LocalOculusBossEquipmentCatalog equipment):ILocalWisdomEquipmentCatalog
{
    private ImmutableArray<(LocalItemTemplate Template,uint Weight)> _products;
    private string? _hash;
    private int _count;
    private ImmutableDictionary<uint,LocalItemTemplate> _materials=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    internal static readonly ImmutableArray<uint> MaterialIds=[10313459,10312874,10158124,10313659,10313633,490020105];
    public string Hash=>_hash??throw new InvalidOperationException("Wisdom equipment is not prepared");
    public int Prepare()
    {
        if(_hash is not null)return _count;
        int prepared=equipment.Prepare();
        string table=resources.ReadText("etc/helldropepicitemtable.etc",1048576);
        var area=Regex.Matches(table,@"\[drop area\]\s*(\d+)(.*?)\[/drop area\]",RegexOptions.Singleline)
            .Cast<Match>().Single(m=>m.Groups[1].Value=="78");
        var pool=LocalGameplayResourceText.Blocks(area.Groups[2].Value,"drop epic item list")
            .Select(body=>LocalGameplayResourceText.Integers(body).ToArray()).Single(row=>row[0]==1);
        if(pool.Length<3||pool.Length%2!=1)throw new InvalidDataException("Wisdom product pool is incomplete");
        var pairs=pool.Skip(1).Chunk(2).Select(row=>(Id:checked((uint)row[0]),Weight:checked((uint)row[1]))).ToArray();
        if(pairs.Any(p=>p.Id==0||p.Weight==0)||pairs.Select(p=>p.Id).Distinct().Count()!=pairs.Length)
            throw new InvalidDataException("Wisdom product pool has invalid or repeated items");
        items.Prepare(pairs.Select(p=>p.Id));
        var texts=new CommerceResourceTexts(resources);
        string independent=texts.Text("etc/independent_drop.etc");
        var direct=Regex.Matches(independent,@"(?<!\d)0\s+(109010632|109010633)\s+(\d+)\s+((?:-?\d+\s+){13}-?\d+)(?!\d)");
        if(direct.Count!=2||direct.Select(m=>m.Groups[1].Value).Distinct().Count()!=2||direct.Any(m=>
            m.Groups[2].Value!="490020105"||!LocalGameplayResourceText.Integers(m.Groups[3].Value)
                .SequenceEqual(new[]{1000000,1000000,1000000,1000000,1000000,1,2,3,4,1,1,255,-1,0})))
            throw new InvalidDataException("Wisdom direct material requires the expected PVF flag0 source row");
        _products=pairs.Select(row=>
        {
            var template=items.Get(row.Id);
            if(template is null)
            {
                string path=texts.Resolve("equipment",row.Id),script=texts.Text(path);
                template=LocalGhentSpecialRewardCatalog.ParseTemplate(row.Id,true,script,texts.Hash(path),texts.WeaponRequirementTokens(path));
                items.RegisterGiftTemplates([template]);
            }
            if(!LocalItemRules.ValidTemplate(template)||template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                throw new InvalidDataException("Wisdom product cannot be acquired as a complete ordinary instance");
            return(template,row.Weight);
        }).ToImmutableArray();
        items.Prepare(MaterialIds.Where(id=>id!=490020105));
        _materials=MaterialIds.ToImmutableDictionary(id=>id,id=>
        {
            var template=items.Get(id);
            if(template is null||id==490020105)
            {
                string path=texts.Resolve("stackable",id);
                template=LocalGhentSpecialRewardCatalog.ParseTemplate(id,false,texts.Text(path),texts.Hash(path),null);
                items.RegisterGiftTemplates([template]);
            }
            if(template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Wisdom material template is unsupported");
            return template;
        });
        _hash=Sha(LocalWisdomRules.BoostedPolicy+"\n"+equipment.Hash+"\n"+Sha(table)+"\n"+Sha(independent)+"\n"+
            string.Join('\n',_products.Select(p=>$"{p.Template.TemplateId}:{p.Weight}:{p.Template.ResourceHash}"))+"\n"+
            string.Join('\n',_materials.OrderBy(p=>p.Key).Select(p=>$"{p.Key}:{p.Value.ResourceHash}"))+
            "\nReferenceMaterials:fragments=7,10;ticket=0,2+500000/1000000;soul=10000;remnant=1000;crystal=6000"+
            "\nPillarRewards:equipment-fragments-ticket-at-phase8/v1");
        return _count=prepared+_products.Length;
    }
    public LocalWisdomReward Plan(uint seed)=>Plan(seed,null);
    public LocalWisdomReward Plan(uint seed,bool potionBoost)=>Plan(seed,null,null,potionBoost);
    public LocalWisdomReward PlanForMember(uint seed,ushort characterId)
        =>characterId!=0?Plan(seed,null,characterId):throw new ArgumentOutOfRangeException(nameof(characterId));
    internal LocalWisdomReward Plan(uint seed,Func<uint,uint>? random,ushort? member=null,bool potionBoost=false)
    {
        string domain=Hash+"\n"+seed.ToString(CultureInfo.InvariantCulture);
        uint sequence=0;
        uint Next(uint bound)
        {
            if(bound==0)throw new InvalidDataException("Wisdom draw has no candidates");
            if(random is not null){uint draw=random(bound);return draw<bound?draw:throw new InvalidDataException("Wisdom selector exceeds its bound");}
            ulong limit=(1UL<<32)/bound*bound;
            for(int attempt=0;attempt<64;attempt++)
            {
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(
                    domain+"\n"+sequence+"\n"+attempt)));
                if(value<limit){sequence++;return value%bound;}
            }
            throw new InvalidDataException("Wisdom rejection draw exceeded its budget");
        }
        uint outcome=Next(LocalWisdomRules.Denominator);byte selected=potionBoost?LocalWisdomRules.PotionPool(outcome):LocalWisdomRules.BoostedPool(outcome);
        // Every client renders the same pillar. Remaining draws belong to the recipient.
        if(member is {} recipient)domain+="\nparty-character:"+recipient.ToString(CultureInfo.InvariantCulture);
        LocalDungeonDropReward? reward=null;
        if(selected is 2 or 3)
        {
            // Reuse complete epic/mythology instance preparation, but consume
            // only this owner's single outcome roll. The forced selector does
            // not make a second independent equipment probability roll.
            bool first=true;
            reward=equipment.Plan(new Guid((int)seed,0,0,new byte[8]),402,bound=>
            {if(first){first=false;return selected==3?0U:LocalOculusBossEquipmentRules.ReferenceMythic;}return Next(bound);}).Reward;
        }
        if(selected==1)
        {
            uint draw=Next(checked((uint)_products.Sum(p=>(long)p.Weight)));
            foreach(var row in _products)
            {
                if(draw>=row.Weight){draw-=row.Weight;continue;}
                reward=new(0,row.Template,Next(999999998)+1,row.Template.MaximumDurability);break;
            }
        }
        uint extra=Next(LocalWisdomRules.Denominator)<500000?1U:0U;
        uint[] optional=[Next(LocalWisdomRules.Denominator)<10000?10158124U:0U,
            Next(LocalWisdomRules.Denominator)<1000?10313659U:0U,Next(LocalWisdomRules.Denominator)<6000?10313633U:0U];
        ImmutableArray<LocalDungeonDropReward> Materials(bool adventure)
        {
            var rows=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
            rows.Add(new(0,_materials[10313459]){StackCount=adventure?10U:7U,PvfDungeonReward=true});
            uint stones=(adventure?2U:0U)+extra;
            if(stones!=0)rows.Add(new(0,_materials[LocalWisdomRules.Ticket]){StackCount=stones,PvfDungeonReward=true});
            foreach(uint id in optional.Where(id=>id!=0))rows.Add(new(0,_materials[id]){StackCount=1,PvfDungeonReward=true});
            rows.Add(new(0,_materials[490020105]){StackCount=1,PvfDungeonReward=true});
            return rows.ToImmutable();
        }
        var plan=new LocalWisdomReward(potionBoost?LocalWisdomRules.PotionPolicy:LocalWisdomRules.BoostedPolicy,Hash,outcome,selected,reward)
            {PillarRewards=true,NormalMaterials=Materials(false),AdventureMaterials=Materials(true)};
        LocalWisdomRules.Validate(plan);return plan;
    }
    private static string Sha(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
