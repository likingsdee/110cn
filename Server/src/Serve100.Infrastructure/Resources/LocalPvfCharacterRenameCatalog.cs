using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfCharacterRenameCatalog:ILocalCharacterRenameCatalog
{
    public const string BagHash="1FD7416608FE7E5242838096205BE043B040EAF85EDDD4BC245C301315B7E2D0";
    public const string PurchaseHash="0D01AF1A093C16D2834C339F8B864AB2357DFD5F6D569EB9C4A56A6161E6300F";
    internal const string Client110BagHash="441E5740F0095B3AF7A6135B4BDD3BBA015C4C2956DF4D7EF78C509F0B898328";
    internal const string Client110PurchaseHash="B8A51A55C827E035F413C11ABCF7EDBCC5FD1C95971EC772CD227329771FEBE7";
    private readonly CommerceResourceTexts _resources;
    private ImmutableDictionary<uint,LocalCharacterRenameSource> _sources=ImmutableDictionary<uint,LocalCharacterRenameSource>.Empty;
    public LocalCashOffer? Purchase {get;private set;}
    public LocalPvfCharacterRenameCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalPvfCharacterRenameCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalCharacterRenameSource? Source(uint id)=>_sources.GetValueOrDefault(id);
    public IEnumerable<LocalItemTemplate> Templates=>_sources.Values.Where(x=>!x.PurchaseOnly).Select(x=>x.Template);
    public void Prepare()
    {
        var sources=ImmutableDictionary.CreateBuilder<uint,LocalCharacterRenameSource>();
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        foreach(var (id,path,hash,purchase) in new[]{
            (LocalCharacterRenameRules.BagSource,"stackable/cash/charcter_rename_card.stk",isClient110?Client110BagHash:BagHash,false),
            (LocalCharacterRenameRules.PurchaseSource,"stackable/cash/chn_character_rename.stk",isClient110?Client110PurchaseHash:PurchaseHash,true)})
        {
            if(_resources.Resolve("stackable",id)!=path||_resources.Hash(path)!=hash)
                throw new InvalidDataException("Character rename source differs from the matched client resource");
            string text=_resources.Text(path);var script=new GiftResourceScript(text);
            if(script.Section("stackable type")!=(purchase?"`[etc]` 0":"`[waste]` 0")
                ||script.Section("minimum level")!=(purchase?"30":"1")||script.Section("usable job")!="`[all]`"
                ||script.Section("attach type")!="`[trade]`"
                ||!purchase&&(script.Section("action type")!="`[character name change]`"
                    ||script.Section("action usable place")!="`[village]` `[seria room]` `[dont use assult]`"
                    ||script.Section("need material")!="10015553 15"||script.Section("impossible contents")!="`gift`"))
                throw new InvalidDataException("Character rename action or acquisition metadata is unavailable");
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.PetConsumable)
                throw new InvalidDataException("Character rename source has an unsupported inventory representation");
            sources.Add(id,new(template,purchase));
        }
        string shop=_resources.Text("etc/(r)cerashop.etc");
        var rows=Regex.Matches(CommerceResourceTexts.Block(shop,"premium"),
            @"(?<!\d)100902\s+2682290\s+1\s+0\s+0\s+8800\s+`[^`]*`\s+0\s+0(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(rows.Count!=1)throw new InvalidDataException("Character rename requires its unique complete native quote");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item")).ToArray();
        if(restrictions.Length%5!=0||Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==100902)
            .Select(i=>restrictions.Skip(i*5).Take(5).ToArray()).ToArray() is not {Length:1} policy
            ||!policy[0].SequenceEqual(new double[]{2,100902,90,1,0}))
            throw new InvalidDataException("Character rename ninety-day resource policy changed");
        foreach(string tag in new[]{"discount list","specific product mileage","return user buy restrict code"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(LocalCharacterRenameRules.Commodity))
                throw new InvalidDataException("Character rename has unsupported supplemental purchase policy");
        if(new[]{"buy only cera point","buy only cera"}.Any(tag=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(LocalCharacterRenameRules.PurchaseSource))
            ||CommerceResourceTexts.Numbers(_resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(LocalCharacterRenameRules.Commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(_resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(LocalCharacterRenameRules.Commodity))
            throw new InvalidDataException("Character rename alternate currency, bonus or explicit coupon is unsupported");
        _sources=sources.ToImmutable();Purchase=new(LocalCharacterRenameRules.Commodity,LocalCharacterRenameRules.PurchaseSource,1,8800);
    }
}
