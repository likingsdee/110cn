using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private const string UnavailableSale="Sale product is unavailable or requires unsupported rules";
    private readonly Lazy<HashSet<uint>> _undeletableItems;
    private readonly Lazy<double[]> _saleRates;
    private readonly Lazy<ILookup<(string Part,int Rarity),LevelSaleRange>> _levelSaleValues;
    private readonly ResourceReadCache<uint,SaleQuote?> _additionalSales=new(1_048_576,4096,6,quote=>64L+2L*(quote?.Part.Length??0));

    private sealed record SaleQuote(int Value,bool Equipment,bool RandomOption,int Durability,string Part,int Rarity,int Grade);
    private sealed record LevelSaleRange(int First,int Last,int Low,int High)
    {
        public int At(int grade)=>First==Last?0:checked(Low+(grade-First)*(Math.Abs(High-Low)/(Last-First)));
    }

    public uint SalePrice(uint template)=>CalculateSale(FindSaleQuote(template),null);
    public uint SalePrice(LocalItemAsset item)
    {
        if(item.Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException(UnavailableSale);
        var quote=FindSaleQuote(item.Template.TemplateId);
        bool equipment=item.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment;
        if(equipment!=quote.Equipment)throw new InvalidDataException("Sale item does not match its PVF category");
        return CalculateSale(quote,item);
    }

    private SaleQuote FindSaleQuote(uint id)
    {
        Ready();
        if(_undeletableItems.Value.Contains(id))throw new InvalidDataException(UnavailableSale);
        if(_sale.TryGetValue(id,out var prepared))return prepared;
        if(_preheatedItems.Contains(id))throw new InvalidDataException(UnavailableSale);
        // Post-startup drops and grants can have a valid sale definition without a merchant offer.
        // Only the read-only price rule is loaded here, before the gameplay write transaction.
        return _additionalSales.Get(id,()=>
        {
            var facts=new ResourceItemFacts(_resources,id);
            if(!facts.Equipment && _resources.TryResolve("stackable",id) is null)return null;
            return ReadSaleQuote(facts);
        })??throw new InvalidDataException(UnavailableSale);
    }

    private SaleQuote? ReadSaleQuote(ResourceItemFacts facts)
    {
        var script=facts.Script;
        if(CommerceResourceTexts.Number(facts.Text,"not for sale")!=0 || CommerceResourceTexts.Number(facts.Text,"cannot sell")!=0)
            return null;
        int price=0,value=-1,grade=0,rarity=0,durability=0;
        bool randomOption=false,tradeDelete=false,zeroType=false;
        int finishPointPrice=0;
        string part="";
        // Nested skill and growth sections can repeat monetary or grade fields.
        // Process top-level setters and additions in their PVF order.
        var containers=new Stack<string>();
        foreach(var field in script.Fields)
        {
            if(field.Name is "all skill item container" or "level linear ability" or "level section ability")
            {
                if(field.Name=="all skill item container" && containers.Contains(field.Name))
                    throw new InvalidDataException("Nested equipment skill container");
                containers.Push(field.Name);
                continue;
            }
            if(field.Name is "/all skill item container" or "/level linear ability" or "/level section ability")
            {
                if(!containers.TryPop(out string? open) || open!=field.Name[1..])
                    throw new InvalidDataException("Unmatched sale resource container");
                continue;
            }
            if(containers.Count!=0)continue;
            switch(field.Name)
            {
                case "attach type":tradeDelete=field.Value=="`[trade delete]`";break;
                case "finish point price":finishPointPrice=Scalar(field.Value);break;
                case "equipment type" when facts.Equipment:
                    string type=field.Value.Split('`').ElementAtOrDefault(1)??"";
                    zeroType=type is "[title name]" or "[creature]" || type.EndsWith(" avatar]",StringComparison.Ordinal);
                    break;
                case "stackable type" when !facts.Equipment:zeroType=field.Value.StartsWith("`[avatar emblem]`",StringComparison.Ordinal);break;
                case "price":price=Scalar(field.Value);break;
                case "value":value=Scalar(field.Value);break;
                case "add price":price=checked(price+Scalar(field.Value));break;
                case "add value":value=checked(value+Scalar(field.Value));break;
                case "random option":randomOption=true;break;
                case "durability" when facts.Equipment:durability=Scalar(field.Value);break;
                case "grade" when facts.Equipment:grade=Scalar(field.Value);break;
                case "rarity" when facts.Equipment:rarity=Scalar(field.Value);break;
                case "item group name":part=field.Value.Trim('`');break;
            }
        }
        if(containers.Count!=0)throw new InvalidDataException("Unterminated sale resource container");
        if(value==-1)value=price;
        if(value<0 || durability<0)return null;
        if(tradeDelete || zeroType || finishPointPrice!=0)value=0;
        return new(value,facts.Equipment,facts.Equipment&&randomOption,durability,part,rarity,grade);

        static int Scalar(string text)=>int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)?n:
            throw new InvalidDataException("Invalid numeric sale resource field");
    }

    private uint CalculateSale(SaleQuote quote,LocalItemAsset? item)
    {
        int index=quote.RandomOption?2:0;
        var rates=_saleRates.Value;
        if(index>=rates.Length || rates[index] is <0 or >1000 || rates[index]!=Math.Truncate(rates[index]))
            throw new InvalidDataException("PVF sale rate is invalid");
        float rate=(float)rates[index];
        int value=quote.Value;
        int offset=item?.Raw119.Length==119?unchecked((sbyte)item.Raw119[88]):0;
        if(quote.Equipment && offset>0 && value!=0)
        {
            var ranges=_levelSaleValues.Value[(quote.Part,quote.Rarity)];
            int At(int grade)=>ranges.FirstOrDefault(r=>grade>=r.First && grade<=r.Last)?.At(grade)??0;
            int original=At(quote.Grade),adjusted=At(quote.Grade+offset);
            value=original==0 || adjusted==0?0:Math.Max(0,checked(value+adjusted-original));
        }
        // Native 053323F0 uses single precision and truncates before the equipment 90% step.
        float subtotal;
        if(quote.Durability==0)subtotal=(rate*0.001f)*value;
        else
        {
            int current=Math.Min((int?)item?.Attributes.Durability??quote.Durability,quote.Durability);
            subtotal=((float)current/quote.Durability*0.001f)*(rate*value);
        }
        int gold=checked((int)subtotal);
        return checked((uint)(quote.Equipment?(long)gold*90/100:gold));
    }

    private ILookup<(string,int),LevelSaleRange> ReadLevelSaleValues()
    {
        var rows=new List<(string Part,int Rarity,LevelSaleRange Range)>();
        string text=_resources.Text("etc/basicequipmentparameterformula.etc");
        foreach(string block in CommerceResourceTexts.Blocks(text,"upgrade linear ability"))
        {
            var script=new GiftResourceScript(block);
            var grades=GiftResourceScript.Integers(script.Section("grade section"));
            var values=GiftResourceScript.Integers(script.Section("value"),allowEmpty:true);
            if(values.Length==0)continue;
            if(grades.Length!=2 || grades[1]<grades[0] || values.Length!=2)throw new InvalidDataException("Equipment level price range is invalid");
            rows.Add((script.Section("part").Trim('`'),int.Parse(script.Section("rarity"),CultureInfo.InvariantCulture),
                new(checked((int)grades[0]),checked((int)grades[1]),checked((int)values[0]),checked((int)values[1]))));
        }
        return rows.ToLookup(row=>(row.Part,row.Rarity),row=>row.Range);
    }
}
