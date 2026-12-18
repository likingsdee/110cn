using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private sealed record CachedWeightedInt(int Value,int Weight);
    private sealed record CachedTicketRecord(uint TemplateId,LocalEquipmentTicketKind Kind,byte Level,
        CachedWeightedInt[] RandomValues,string ResourceHash,int ChancePercent,int MinimumTargetLevel,
        int MaximumTargetLevel,int[] TargetRarities,int BookAction,int BookOption,int BookMaterialCount,
        int BookMaximumUpgradeLevel,int BookMinimumLevel,CachedWeightedInt[] BookTypeWeights,int TargetSlotGroup=0,
        ImmutableDictionary<uint,string>? PreviousStackHashes=null);
    private sealed record CachedTicketBatch(CachedTicketRecord[] Tickets,
        LocalEquipmentPortableDefinition[] PortableDevices,
        LocalEquipmentProtectionDefinition[] ProtectionTickets);

    private static CachedTicketRecord ToCachedTicket(LocalEquipmentTicketDefinition t)=>new(
        t.TemplateId,t.Kind,t.Level,
        t.RandomValues.IsDefaultOrEmpty?[]:t.RandomValues.Select(x=>new CachedWeightedInt(x.Value,x.Weight)).ToArray(),
        t.ResourceHash,t.ChancePercent,t.MinimumTargetLevel,t.MaximumTargetLevel,
        t.TargetRarities.IsDefaultOrEmpty?[]:t.TargetRarities.ToArray(),
        t.BookAction,t.BookOption,t.BookMaterialCount,t.BookMaximumUpgradeLevel,t.BookMinimumLevel,
        t.BookTypeWeights.IsDefaultOrEmpty?[]:t.BookTypeWeights.Select(x=>new CachedWeightedInt(x.Value,x.Weight)).ToArray(),
        t.TargetSlotGroup,t.PreviousStackHashes.IsEmpty?null:t.PreviousStackHashes);

    private static LocalEquipmentTicketDefinition FromCachedTicket(CachedTicketRecord r)=>new(
        r.TemplateId,r.Kind,r.Level,
        r.RandomValues.Select(x=>(x.Value,x.Weight)).ToImmutableArray(),r.ResourceHash)
    {
        ChancePercent=r.ChancePercent,
        MinimumTargetLevel=r.MinimumTargetLevel,
        MaximumTargetLevel=r.MaximumTargetLevel,
        TargetRarities=[..r.TargetRarities],
        TargetSlotGroup=r.TargetSlotGroup,
        PreviousStackHashes=r.PreviousStackHashes??ImmutableDictionary<uint,string>.Empty,
        BookAction=r.BookAction,
        BookOption=r.BookOption,
        BookMaterialCount=r.BookMaterialCount,
        BookMaximumUpgradeLevel=r.BookMaximumUpgradeLevel,
        BookMinimumLevel=r.BookMinimumLevel,
        BookTypeWeights=r.BookTypeWeights.Select(x=>(x.Value,x.Weight)).ToImmutableArray()
    };

    // Ticket use is an ordinary item action, not an NPC quote. The resource
    // field determines the guaranteed effect; the client packet only names the
    // target equipment and the ticket slot.
    internal void PrepareTickets(uint[] ids)
    {
        PrepareAmplifyBooks();
        var pending=new List<(uint Id,string Path)>();
        var seen=new HashSet<uint>();
        // Every registered amplification book & purification item is preparsed so a purchase, mail or
        // GM grant can be used without another catalog write.
        foreach(uint id in ids.Concat(_amplifyBooks.Keys).Concat(_purifyMaterials.Keys))
        {
            if(!seen.Add(id))continue;
            if(_tickets.ContainsKey(id) || _portableDevices.ContainsKey(id) || _protectionTickets.ContainsKey(id))continue;
            if(_resources.TryResolve("stackable",id) is not {} path)continue;
            pending.Add((id,path));
        }
        if(pending.Count==0)return;
        CachedTicketBatch ParsePending()
        {
            var foundTickets=new List<CachedTicketRecord>();
            var foundPortables=new List<LocalEquipmentPortableDefinition>();
            var foundProtections=new List<LocalEquipmentProtectionDefinition>();
            (CachedTicketRecord? Ticket,LocalEquipmentPortableDefinition? Portable,LocalEquipmentProtectionDefinition? Protection) ParseOne((uint Id,string Path) row)
            {
                var (id,path)=row;
                try
                {
                    string text=_resources.Text(path);
                    if(!_amplifyBooks.ContainsKey(id)
                        &&!_purifyMaterials.ContainsKey(id)
                        &&!text.Contains("ticket",StringComparison.OrdinalIgnoreCase)
                        &&!text.Contains("amplification random value",StringComparison.OrdinalIgnoreCase)
                        &&!text.Contains("[portable ",StringComparison.OrdinalIgnoreCase)
                        &&!text.Contains("[new portable ",StringComparison.OrdinalIgnoreCase)
                        &&!text.Contains("[enchant random]",StringComparison.OrdinalIgnoreCase)
                        &&!text.Contains("protect equipment",StringComparison.OrdinalIgnoreCase))
                        return default;
                    var ticket=ParseTicket(id,path,text);
                    ticket=ticket is null?RegisteredBook(id,path,text)??RegisteredPurify(id,path,text)
                        :ticket.Kind==LocalEquipmentTicketKind.Book?AttachRegistration(ticket):ticket;
                    var portable=ParsePortable(id,path,text);
                    var protection=ParseProtection(id,path,text);
                    if(ticket is not null && portable is not null)throw new InvalidDataException("Stackable item mixes portable and fixed equipment actions");
                    return (ticket is not null?ToCachedTicket(TargetLevelLimits(ticket,text)):null,portable,protection);
                }
                catch(InvalidDataException){return default;}
            }
            void Merge((CachedTicketRecord? Ticket,LocalEquipmentPortableDefinition? Portable,LocalEquipmentProtectionDefinition? Protection) item)
            {
                if(item.Ticket is not null)foundTickets.Add(item.Ticket);
                if(item.Portable is not null)foundPortables.Add(item.Portable);
                if(item.Protection is not null)foundProtections.Add(item.Protection);
            }
            if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
            else foreach(var row in pending)Merge(ParseOne(row));
            return new(foundTickets.ToArray(),foundPortables.ToArray(),foundProtections.ToArray());
        }
        var batch=pending.Count>1
            ?_resources.Cached(_resources.BudgetPolicy.IsClient110?"craft-ticket-batch-110-v5":"craft-ticket-batch-v1",CommerceResourceTexts.KeyHash(pending.Select(row=>row.Id)),ParsePending,replaceCategory:pending.Count>=4096)
            :ParsePending();
        if(batch.Tickets.Length>0)
        {
            var next=_tickets.ToBuilder();
            foreach(var record in batch.Tickets)next[record.TemplateId]=FromCachedTicket(record);
            _tickets=next.ToImmutable();
        }
        if(batch.PortableDevices.Length>0)
        {
            var portableNext=_portableDevices.ToBuilder();
            foreach(var portable in batch.PortableDevices)portableNext[portable.TemplateId]=portable;
            _portableDevices=portableNext.ToImmutable();
        }
        if(batch.ProtectionTickets.Length>0)
        {
            var protectionNext=_protectionTickets.ToBuilder();
            foreach(var protection in batch.ProtectionTickets)protectionNext[protection.TemplateId]=protection;
            _protectionTickets=protectionNext.ToImmutable();
        }
    }
    private LocalEquipmentProtectionDefinition? ParseProtection(uint id,string path,string text)
    {
        bool HasTag(string tag)=>text.Contains("["+tag+"]",StringComparison.OrdinalIgnoreCase);
        bool reinforce=HasTag("protect equipment")||HasTag("new protect equipment");
        bool amplify=HasTag("amplify protect equipment")||HasTag("new amplify protect equipment");
        if(!reinforce&&!amplify || reinforce&&amplify)return null;
        int minLevel=0,maxLevel=31;
        string ranged=CommerceResourceTexts.Section(text,reinforce?"new protect equipment":"new amplify protect equipment").Trim();
        if(ranged.Length>0)
        {
            var tokens=CraftTokens(ranged);
            if(tokens.Length>=2&&int.TryParse(tokens[0],out int min)&&int.TryParse(tokens[1],out int max)&&min>=0&&max>=min)
            {minLevel=Math.Clamp(min,0,31);maxLevel=Math.Clamp(max,0,31);}
        }
        bool preserve=false;
        if(id==SacredAmplifyProtectionTemplateId)
        {
            if(!amplify||CommerceResourceTexts.Section(text,"attach type").Trim()!="`[free]`"
                ||CommerceResourceTexts.Section(text,"trade limit").Trim().Length!=0)
                throw new InvalidDataException("Sacred amplify protection ticket requires a free-trade amplify protection resource");
            preserve=true;
        }
        return new(id,reinforce?LocalEquipmentCraftMethod.Reinforce:LocalEquipmentCraftMethod.Amplify,minLevel,maxLevel,_resources.Hash(path))
            {PreserveLevelOnFailure=preserve};
    }
    private LocalEquipmentPortableDefinition? ParsePortable(uint id,string path,string text)
    {
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        string action=CommerceResourceTexts.Section(text,"action type").Trim();
        if(action.Contains("`[portable inherit]`",StringComparison.Ordinal))return ParseInheritanceVoucher(id,path,text);
        bool upgrade=action.Contains("`[portable upgrade]`",StringComparison.Ordinal);
        bool newUpgrade=isClient110 && action.Contains("`[new portable upgrade]`",StringComparison.Ordinal);
        bool amplify=action.Contains("`[portable amplify]`",StringComparison.Ordinal);
        bool newAmplify=isClient110 && action.Contains("`[new portable amplify]`",StringComparison.Ordinal);
        bool forge=isClient110 && (action.Contains("`[portable genuine damage upgrade upgrede]`",StringComparison.Ordinal)
            || action.Contains("`[portable genuine damage upgrade upgrade]`",StringComparison.Ordinal));
        bool texture=action.Contains("`[portable texture change]`",StringComparison.Ordinal);
        if(texture && !isClient110)
        {
            var script=new GiftResourceScript(text);
            string[] fields=["name","explain","flavor text","grade","rarity","usable job","/usable job",
                "attach type","minimum level","icon","icon mark","stackable type","move wav","expiration date",
                "stack limit","action type","/action type","check usable itemlevel","action usable place",
                "/action usable place","item category","/item category","need material","/need material",
                "purchase limit","/purchase limit"];
            if(script.Fields.Any(field=>!fields.Contains(field.Name,StringComparer.Ordinal))
                ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1)
                ||script.Section("action type")!="`[portable texture change]` 0 30"
                ||script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"
                ||script.Section("attach type") is not ("`[account]`" or "`[trade]`")
                ||script.Section("check usable itemlevel")!="1 100"
                ||script.Section("stackable type")!="`[town and dungeon]` 0"
                ||script.Section("action usable place")!="`[village]` `[seria room]` `[dont use assult]`")
                throw new InvalidDataException("Portable texture source differs from its complete native resource contract");
            _=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
        }
        bool isUpgrade=upgrade||newUpgrade;
        bool isAmplify=amplify||newAmplify;
        if(!isUpgrade&&!isAmplify&&!texture&&!forge)return null;
        var tokens=CraftTokens(action);
        string expectedToken=texture?"`[portable texture change]`"
            :newUpgrade?"`[new portable upgrade]`"
            :newAmplify?"`[new portable amplify]`"
            :upgrade?"`[portable upgrade]`"
            :"`[portable amplify]`";
        if((isUpgrade?1:0)+(isAmplify?1:0)+(texture?1:0)+(forge?1:0)!=1 || tokens.Length<1
            ||(!forge && tokens[0]!=expectedToken))
            throw new InvalidDataException("Portable equipment device action is unsupported");
        int minUpgrade=tokens.Length>=2?CraftInt(tokens[1],31):0;
        int maxUpgrade=tokens.Length>=3?CraftInt(tokens[2],31):forge?8:31;
        // [new portable upgrade/amplify] carries a 4th token in 100000-scale (e.g. 30000 = +30% = 3000 bp).
        int rateBonusBp=(newUpgrade||newAmplify) && tokens.Length>=4
            ? Math.Clamp(CraftInt(tokens[3],100000)/10,0,10000)
            : 0;
        if(minUpgrade<0 || maxUpgrade<minUpgrade)throw new InvalidDataException("Portable equipment upgrade range is invalid");
        string stackableType=CommerceResourceTexts.Section(text,"stackable type").Trim();
        if(!stackableType.StartsWith("`[town and dungeon]`",StringComparison.Ordinal)
            && !stackableType.StartsWith("`[waste]`",StringComparison.Ordinal)
            && !stackableType.StartsWith("`[etc]`",StringComparison.Ordinal))
            throw new InvalidDataException("Portable equipment device stackable type is unsupported");
        var limits=CraftTokens(CommerceResourceTexts.Section(text,"check usable itemlevel").Trim());
        int minimum=1,maximum=isClient110?110:100;
        if(limits.Length==2)
        {
            minimum=CraftInt(limits[0],200);maximum=CraftInt(limits[1],200);
            if(minimum<1 || maximum<minimum)throw new InvalidDataException("Portable equipment target level range is invalid");
            // 110CN 国服大量活动/通行券一次性材质转换器（如 490713551/490709546）沿用旧版 [check usable itemlevel] 1 100 或 1 105，
            // 但 110CN 客户端材质转换 UI 直接允许放入 105/110 级史诗防具并下发 C1538；仅在 110CN 材质转换器上对齐至 110 级。
            if(isClient110 && texture && minimum==1 && maximum is 100 or 105)
                maximum=110;
        }
        else if(limits.Length!=0)throw new InvalidDataException("Portable equipment target levels require an inclusive pair");
        var places=CraftTokens(CommerceResourceTexts.Section(text,"action usable place").Trim());
        if(places.Length>0 && !places.Contains("`[village]`") && !places.Contains("`[seria room]`") && !places.Contains("`[all]`"))
            throw new InvalidDataException("Portable equipment device has no town use place");
        var method=texture?LocalEquipmentCraftMethod.Texture:forge?LocalEquipmentCraftMethod.Forge:isUpgrade?LocalEquipmentCraftMethod.Reinforce:LocalEquipmentCraftMethod.Amplify;
        return new(id,method,minimum,maximum,_resources.Hash(path))
        {
            MinimumUpgradeLevel=minUpgrade,
            MaximumUpgradeLevel=maxUpgrade,
            RateBonusBasisPoints=rateBonusBp
        };
    }
    private LocalEquipmentTicketDefinition? ParseTicket(uint id,string path,string text)
    {
        string reinforce=CommerceResourceTexts.Section(text,"equipment reinforcement ticket").Trim();
        string amplify=CommerceResourceTexts.Section(text,"equipment amplify reinforcement ticket").Trim();
        string forge=CommerceResourceTexts.Section(text,"equipment separate reinforcement ticket").Trim();
        string random=CommerceResourceTexts.Section(text,"amplification random value").Trim();
        int present=(reinforce.Length>0?1:0)+(amplify.Length>0?1:0)+(forge.Length>0?1:0)+(random.Length>0?1:0);
        if(present==0)
            return _resources.BudgetPolicy.IsClient110?ParseEnchantRandomTicket(id,path,text):null;
        if(present!=1)throw new InvalidDataException("Stackable item mixes equipment ticket resources");
        if(forge.Length>0)
        {
            var effect=Fixed(id,path,forge,LocalEquipmentTicketKind.Forge);
            if(effect.Level>8)throw new InvalidDataException("Forge ticket exceeds the native maximum level");
            // Validate complete acquisition metadata as well as the effect field.
            _=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,text,_resources.Hash(path),isClient110:_resources.BudgetPolicy.IsClient110);
            return effect;
        }
        if(reinforce.Length>0 || amplify.Length>0)
        {
            var ticket=reinforce.Length>0?Fixed(id,path,reinforce,LocalEquipmentTicketKind.Reinforce)
                :Fixed(id,path,amplify,LocalEquipmentTicketKind.Amplify);
            return IsClient110&&CommerceResourceTexts.Section(text,"stack limit").Trim()=="1000"
                ?ticket with {PreviousStackHashes=_resources.PreviousTicketStackHashes(path)}:ticket;
        }
        var tokens=CraftTokens(random);
        if(tokens.Length<2 || tokens.Length%2!=0 || tokens.Length>64)
            throw new InvalidDataException("Amplification book random values require pairs");
        var values=ImmutableArray.CreateBuilder<(int Value,int Weight)>(tokens.Length/2);
        for(int at=0;at<tokens.Length;at+=2)
        {
            int value=CraftInt(tokens[at],31),weight=CraftInt(tokens[at+1],100000);
            if(value<1 || weight==0)throw new InvalidDataException("Amplification book random value is unsupported");
            values.Add((value,weight));
        }
        return new(id,LocalEquipmentTicketKind.Book,0,values.MoveToImmutable(),_resources.Hash(path));
    }
    private LocalEquipmentTicketDefinition? ParseEnchantRandomTicket(uint id,string path,string text)
    {
        if(!text.Contains("[enchant random]",StringComparison.OrdinalIgnoreCase))return null;
        string enchantBody=CommerceResourceTexts.Section(text,"er_enchant").Trim();
        if(enchantBody.Length==0)return null;
        var tokens=CraftTokens(enchantBody);
        if(tokens.Length<3)return null;
        int count=CraftInt(tokens[0],32);
        if(count<1 || tokens.Length!=1+count*2)
            throw new InvalidDataException("Enchant random ticket weights require count + level/weight pairs");
        string action=CommerceResourceTexts.Section(text,"action type").Trim();
        bool isForge=action.Contains("`[random upgrade separate]`",StringComparison.OrdinalIgnoreCase);
        int maxAllowed=isForge?8:31;
        var values=ImmutableArray.CreateBuilder<(int Value,int Weight)>(count);
        for(int i=0;i<count;i++)
        {
            int level=CraftInt(tokens[1+i*2],maxAllowed);
            int weight=CraftInt(tokens[2+i*2],100000);
            if(level<1 || weight<=0)throw new InvalidDataException("Enchant random ticket level or weight is unsupported");
            values.Add((level,weight));
        }
        var rarities=ImmutableArray<int>.Empty;
        string gradeBody=CommerceResourceTexts.Section(text,"er_grade").Trim();
        if(gradeBody.Length>0)
        {
            var gradeTokens=CraftTokens(gradeBody);
            var builder=ImmutableArray.CreateBuilder<int>(gradeTokens.Length);
            foreach(string token in gradeTokens)
            {
                int r=CraftInt(token,7);
                if(!builder.Contains(r))builder.Add(r);
            }
            rarities=builder.ToImmutable();
        }
        int slotGroup=0;
        string slotBody=CommerceResourceTexts.Section(text,"er_slot").Trim();
        if(slotBody.Length>0)
        {
            var slotTokens=CraftTokens(slotBody);
            if(slotTokens.Length==1)slotGroup=CraftInt(slotTokens[0],3);
        }
        var kind=isForge?LocalEquipmentTicketKind.Forge:LocalEquipmentTicketKind.Reinforce;
        // Single deterministic entry (e.g. 1 13 100000) maps cleanly to fixed level; multi-entry uses RandomValues.
        if(count==1)
            return new(id,kind,checked((byte)values[0].Value),ImmutableArray<(int Value,int Weight)>.Empty,_resources.Hash(path))
            {
                ChancePercent=100,
                TargetRarities=rarities,
                TargetSlotGroup=slotGroup
            };
        return new(id,kind,0,values.MoveToImmutable(),_resources.Hash(path))
        {
            ChancePercent=100,
            TargetRarities=rarities,
            TargetSlotGroup=slotGroup
        };
    }
    private static LocalEquipmentTicketDefinition TargetLevelLimits(LocalEquipmentTicketDefinition ticket,string text)
    {
        string body=CommerceResourceTexts.Section(text,"check usable itemlevel").Trim();
        if(ticket.TemplateId==490018254)
        {
            var script=new GiftResourceScript(text);
            if(ticket.Kind!=LocalEquipmentTicketKind.Book||body!="100 100"
                ||script.Section("unable use rarity")!="`common` `uncommon` `rare` `normal` `chronicle` `unique` `legendary`"
                ||script.Fields.Count(f=>f.Name=="/unable use rarity")!=1)
                throw new InvalidDataException("Raid amplification book requires the level 100 epic and mythology target profile");
            ticket=ticket with {TargetRarities=[4,7]};
        }
        if(body.Length==0)return ticket;
        var tokens=CraftTokens(body);
        if(tokens.Length!=2)throw new InvalidDataException("Equipment ticket target levels require one inclusive pair");
        int minimum=CraftInt(tokens[0],255),maximum=CraftInt(tokens[1],255);
        if(minimum<1 || maximum<minimum)throw new InvalidDataException("Equipment ticket target level range is invalid");
        return ticket with {MinimumTargetLevel=minimum,MaximumTargetLevel=maximum};
    }
    private LocalEquipmentTicketDefinition Fixed(uint id,string path,string body,LocalEquipmentTicketKind kind)
    {
        var tokens=CraftTokens(body);
        if(tokens.Length is <3 or >4 || tokens[2]!="`fixed`" || tokens.Length==4 && tokens[3]!="-1")
            throw new InvalidDataException("Equipment ticket requires a fixed level");
        int level=CraftInt(tokens[0],31),chance=CraftInt(tokens[1],100);
        if(level<1 || chance<1)throw new InvalidDataException("Equipment ticket level or success rate is unsupported");
        return new(id,kind,checked((byte)level),ImmutableArray<(int Value,int Weight)>.Empty,_resources.Hash(path))
            {ChancePercent=chance};
    }
}
