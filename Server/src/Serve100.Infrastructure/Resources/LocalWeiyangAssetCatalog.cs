using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Complete creation metadata for registered odd and compass templates. Never parses on Get.</summary>
public sealed class LocalWeiyangAssetCatalog(PvfResourceProvider provider,LocalWeiyangOddCatalog odd,
    LocalWeiyangDungeonCatalog dungeons):ILocalWeiyangAssetCatalog
{
    private readonly object gate=new();
    private ImmutableDictionary<uint,LocalItemTemplate>? prepared;
    private ImmutableArray<LocalItemTemplate> requiredOrdinary=[];
    public ImmutableArray<LocalItemTemplate> RequiredOrdinaryTemplates=>Volatile.Read(ref prepared) is not null?requiredOrdinary
        :throw new InvalidOperationException("Weiyang creation metadata has not been prepared");
    public int Prepare()
    {
        lock(gate)
        {
            if(prepared is {} current)return current.Count;
            odd.Prepare();dungeons.Prepare();
            var next=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
            foreach(var entry in provider.ReadCommerceIndex("equipment").Entries
                .Where(e=>e.Value.StartsWith(LocalWeiyangOddCatalog.TemplateRoot,StringComparison.OrdinalIgnoreCase)))
            {
                uint id=checked((uint)entry.Key);var source=odd.GetTemplate(id)
                    ??throw new InvalidDataException("Registered odd lacks its prepared source");
                var script=Read(entry.Value,source.Source.Hash);
                byte rarity=Number(script,"rarity");
                if(rarity!=source.Rarity||Label(script,"attach type")!=source.AttachType)
                    throw new InvalidDataException("Odd creation facts changed during preparation");
                ushort first=source.SubType==0?LocalWeiyangAssetRules.RealBagFirst:LocalWeiyangAssetRules.VirtualBagFirst;
                ushort last=source.SubType==0?LocalWeiyangAssetRules.RealBagLast:LocalWeiyangAssetRules.VirtualBagLast;
                var template=new LocalItemTemplate(id,LocalItemKind.WeiyangOdd,first,last,ushort.MaxValue,1,0,1,ushort.MaxValue,source.Source.Hash)
                    {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(source.SubType,rarity,source.AttachType,
                        MountingMask:source.MountingSlots.Aggregate((byte)0,(mask,label)=>LocalWeiyangOddNativeTypes.TryGetMounting(label,out byte mounting)
                            ?(byte)(mask|1<<mounting):throw new InvalidDataException("Odd mounting label is unknown")))};
                Add(template);
            }
            foreach(var source in dungeons.Compasses)
            {
                var script=Read(source.Source.Path,source.Source.Sha256);
                string trade=script.Section("trade limit"),attach=Label(script,"attach type");
                if(source.StackLimit!=1||trade is not ("" or "1 `[account]`")||attach is not ("" or "[account]"))
                    throw new InvalidDataException("Compass creation trade or quantity policy is unsupported");
                var template=new LocalItemTemplate(source.ItemId,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,source.Source.Sha256)
                    {WeaponQualification=LocalWeaponQualification.None,
                        Weiyang=new(source.CompassType,Number(script,"rarity"),attach,source.Floor,source.DungeonId,trade!="")};
                Add(template);
            }
            if(next.Count==0)throw new InvalidDataException("Weiyang creation directory is empty");
            var costs=odd.GetCompoundResources().Costs.SelectMany(c=>c.OnlyMaterial.Concat(c.Materials)).Select(c=>c.TemplateId)
                .Concat(odd.GetSealResources().Exceptions.Select(c=>c.Material)).Concat(odd.GetSealResources().Grades.Select(c=>c.Material))
                .Concat(odd.GetDisjointResources().Rewards.Select(c=>c.Reward.TemplateId))
                .Concat(dungeons.Floors.Select(floor=>LocalWeiyangDropBonus.FragmentForFloor(floor.Number)))
                .Where(id=>id!=0).Distinct().Order().ToArray();
            var stackables=provider.ReadCommerceIndex("stackable");var ordinary=ImmutableArray.CreateBuilder<LocalItemTemplate>();
            foreach(uint id in costs)
            {
                if(!stackables.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Weiyang recipe material is unregistered");
                string hash=Convert.ToHexString(SHA256.HashData(provider.Read(path,1024*1024)));
                var material=LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadText(path,1024*1024),hash);
                if(material.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(material))
                    throw new InvalidDataException("Weiyang recipe material lacks complete ordinary acquisition semantics");
                if(LocalWeiyangGroundRewards.IsFragmentId(id)&&!LocalWeiyangGroundRewards.IsFragment(material))
                    throw new InvalidDataException("Weiyang compass fragment lacks its account-common material inventory");
                ordinary.Add(material);
            }
            requiredOrdinary=ordinary.ToImmutable();
            Volatile.Write(ref prepared,next.ToImmutable());return next.Count;

            GiftResourceScript Read(string path,string expectedHash)
            {
                string hash=Convert.ToHexString(SHA256.HashData(provider.Read(path,1024*1024)));
                if(!hash.Equals(expectedHash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Weiyang source changed during creation preparation");
                var script=new GiftResourceScript(provider.ReadText(path,1024*1024));
                if(script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"
                    ||script.Fields.Any(f=>f.Name is "usable period" or "expiration date" or "daily delete item" or "weekly delete item" or "monthly delete item"))
                    throw new InvalidDataException("Weiyang instance requires supported qualification and lifetime semantics");
                return script;
            }
            void Add(LocalItemTemplate template)
            {
                if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Weiyang creation metadata is invalid");
                next.Add(template.TemplateId,template);
            }
        }
    }
    private static byte Number(GiftResourceScript script,string field)=>byte.Parse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture);
    private static string Label(GiftResourceScript script,string field)
    {
        string text=script.Section(field);
        if(text=="")return text;
        if(text.Length<3||text[0]!='`'||text[^1]!='`')throw new InvalidDataException("Weiyang label is malformed");
        return text[1..^1];
    }
    public LocalItemTemplate? Get(uint templateId)=>(Volatile.Read(ref prepared)
        ??throw new InvalidOperationException("Weiyang creation metadata has not been prepared")).GetValueOrDefault(templateId)
        ??(LocalWeiyangGroundRewards.IsFragmentId(templateId)?requiredOrdinary.FirstOrDefault(t=>t.TemplateId==templateId):null);
}
