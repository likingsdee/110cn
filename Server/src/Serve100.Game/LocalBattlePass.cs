using System.Collections.Immutable;

namespace Serve100.Game;

// Account aggregate. A changed resource season cannot silently reset purchased rights or claims.
public sealed record LocalBattlePassState(string Season="",bool Certificate=false,bool Deluxe=false,int Level=1,int Experience=0,
    string Claims="00000000000000000000000000000000000000000000000000000000")
{
    public static LocalBattlePassState Empty { get; }=new();
    public bool Advanced=>Certificate||Deluxe;
    public LocalBattlePassMissionState MissionState {get;init;}=new();
}
public sealed record LocalBattlePassReward(uint Template,uint Count,byte Tier);
public sealed record LocalBattlePassMaximumBonus(int Experience,uint Template,uint Count,uint MailTitle,uint MailBody);
public sealed record LocalBattlePassCommunityTakeReward(int Threshold,int Experience);
public sealed record LocalBattlePassDefinition(string ResourceHash,uint Certificate,uint Package,uint BuyCode,
    ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>> Rewards,ImmutableArray<int> Experience)
{
    public int MaxLevel=>Experience.IsDefaultOrEmpty?100:Experience.Length;
    public ImmutableArray<uint> AlternateCertificates {get;init;}=[];
    public int DailyMissionCount {get;init;}=6;
    public int WeeklyMissionCount {get;init;}=6;
    public int SeasonMissionCount {get;init;}=30;
    public bool UsesRepeatMissions=>WeeklyMissionCount==13;
    public LocalBattlePassSchedule Schedule {get;init;}=LocalBattlePassSchedule.Disabled;
    public LocalBattlePassMaximumBonus? MaximumBonus {get;init;}
    public ImmutableDictionary<int,LocalBattlePassMissionDefinition> Missions {get;init;}=ImmutableDictionary<int,LocalBattlePassMissionDefinition>.Empty;
    public int GoldenMissionExpRatio {get;init;}=1;
    public int WeeklyMissionRewardLimit {get;init;}=3;
    public ImmutableArray<ImmutableArray<int>> DailyMissionRows {get;init;}=[];
    public ImmutableArray<ImmutableArray<int>> WeeklyMissionRows {get;init;}=[];
    public ImmutableArray<int> SeasonMissionIds {get;init;}=[];
    public ImmutableArray<int> WeeklyGainableExp {get;init;}=[];
    public int CommunityGiveRewardExp {get;init;}=10;
    public ImmutableArray<LocalBattlePassCommunityTakeReward> CommunityTakeRewards {get;init;}=[];
    public int CeraConsumptionExpPercentage {get;init;}=0;
    public bool MatchesCertificate(uint templateId)=>templateId==Certificate||!AlternateCertificates.IsDefaultOrEmpty&&AlternateCertificates.Contains(templateId);
    public int WeeklyExpCap(int weekIndex)
    {
        if(WeeklyGainableExp.IsDefaultOrEmpty)return int.MaxValue;
        int clamped=Math.Clamp(weekIndex,0,WeeklyGainableExp.Length-1);
        return WeeklyGainableExp[clamped];
    }
}
public sealed record LocalBattlePassOffer(LocalBattlePassDefinition Definition,bool Deluxe);
public sealed record LocalBattlePassClaim(byte Action,byte Tier,int Level);
public sealed record LocalBattlePassPlan(LocalAssetsSnapshot Assets,LocalBattlePassClaim Request,LocalBattlePassDefinition Definition,DateTimeOffset ClaimedAt)
{
    public LocalChannelTownScene? TownScene {get;init;}
    public bool AllowMailFallback {get;init;}
    public LocalCharacter? Character {get;init;}
    public bool MailDelivered {get;init;}
}

public static class LocalBattlePassRules
{
    public static void Validate(LocalBattlePassState state)
    {
        if(state is null||state.Season is null||state.Season.Length is not (0 or 64)||state.Level is <1 or >100||state.Experience<0
            ||state.Claims is null||state.Claims.Length!=56||!state.Claims.All(Uri.IsHexDigit)
            ||state.Season.Length==0&&(state.Certificate||state.Deluxe||state.Level!=1||state.Experience!=0||state.Claims.Any(c=>c!='0')))
            throw new InvalidDataException("Invalid saved Battle Pass account state");
        LocalBattlePassMissionRules.Validate(state.MissionState);
        if(state.Season.Length==0&&state.MissionState.DailyPeriod!=0)
            throw new InvalidDataException("Battle Pass missions require a bound season");
    }
    public static LocalBattlePassState Bind(LocalBattlePassState state,LocalBattlePassDefinition definition)
    {
        Validate(state);
        if(definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.Experience.Length is not (50 or 100))
            throw new InvalidDataException("Battle Pass resource identity is incomplete");
        if(state.Level>definition.MaxLevel)
            throw new InvalidDataException("Battle Pass level exceeds configured season maximum");
        if(state.Season.Length!=0&&state.Season!=definition.ResourceHash)
            throw new InvalidDataException("Battle Pass resource season changed; explicit season migration required");
        return state with {Season=definition.ResourceHash};
    }
    public static LocalAccountPremium Buy(LocalAccountPremium premium,LocalCashOffer offer)
    {
        var pass=offer.BattlePass??throw new InvalidDataException("Battle Pass quote is absent");
        pass.Definition.Schedule.RequireActive(DateTimeOffset.UtcNow);
        bool matchesTemplate=pass.Deluxe?offer.TemplateId==pass.Definition.Package:pass.Definition.MatchesCertificate(offer.TemplateId);
        if(!LocalServerActivities.Current.Contains((ushort)2520)||!matchesTemplate
            ||offer.Count!=1||offer.Cera==0||offer.Gold!=0||offer.Premium is not null||offer.PetTemplate is not null
            ||offer.NameTag is not null||offer.RevivalCoins||offer.NativeFreePointOnly||!offer.BonusItems.IsEmpty||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.AccountRestriction!=0||offer.CharacterRestriction!=0||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0
            ||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0||offer.OriginalCommodity!=0)
            throw new InvalidDataException("Battle Pass purchase must be its complete immediate account service");
        var state=Bind(premium.BattlePass,pass.Definition);
        // The matching certificate/package item descriptions define the asymmetrical purchase dependency.
        if(pass.Deluxe)
        {
            int targetLevel=Math.Min(50,pass.Definition.MaxLevel);
            if(state.Deluxe||state.Level>=targetLevel)throw new InvalidDataException("Deluxe already purchased or Battle Pass level is at least 50");
            state=state with {Deluxe=true,Level=targetLevel,Experience=0};
        }
        else
        {
            if(state.Advanced)throw new InvalidDataException("Account already has advanced Battle Pass qualification");
            state=state with {Certificate=true};
        }
        return premium with {BattlePass=state};
    }
    public static bool Claimed(LocalBattlePassState state,int level,byte tier)
    {
        if(level is <1 or >100||tier>1)throw new InvalidDataException("Invalid Battle Pass reward key");
        var bytes=Convert.FromHexString(state.Claims);int bit=tier*112+level-1;
        return (bytes[bit/8]&(1<<(bit%8)))!=0;
    }
    public static LocalBattlePassPlan Claim(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassClaim request,
        LocalBattlePassDefinition definition,ILocalItemTemplates templates,DateTimeOffset now,LocalChannelTownScene? townScene=null,bool allowMailFallback=false)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        definition.Schedule.RequireActive(now);
        var state=Bind(before.Premium.BattlePass,definition);
        if(request.Action>2||request.Tier>1||request.Level<1||request.Level>state.Level||request.Level>definition.MaxLevel||request.Tier==1&&!state.Advanced)
            throw new InvalidDataException("Battle Pass reward qualification is not met");
        if(request.Action==2)
        {
            // User-approved local test v1: one PVF threshold and one complete
            // reward per click. This is an explicit policy, not recovered server behavior.
            var bonus=definition.MaximumBonus??throw new InvalidDataException("Battle Pass maximum-level reward is absent");
            if(state.Level!=definition.MaxLevel||bonus.Experience<=0||state.Experience<bonus.Experience)
                throw new InvalidDataException("Battle Pass maximum-level experience is insufficient");
            var template=templates.Get(bonus.Template)??throw new InvalidDataException("Battle Pass bonus template is unavailable");
            if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("Battle Pass bonus needs a complete instance planner");
            var bonusGrants=ImmutableArray.Create(LocalGiftBoxRules.Grant(template,bonus.Count,now));
            var (granted,bonusChar,bonusMail)=GrantOrDeliverMail(account,before,bonusGrants,now,definition,request,allowMailFallback);
            if(!bonusMail)(granted,_)=LocalContractActivation.ActivateNewInventoryContracts(before,granted,now);
            state=state with {Experience=state.Experience-bonus.Experience};
            return new(granted with {Premium=granted.Premium with {BattlePass=state}},request,definition,now)
                {TownScene=townScene,AllowMailFallback=allowMailFallback,Character=bonusChar,MailDelivered=bonusMail};
        }
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var bits=Convert.FromHexString(state.Claims);
        // AF044 receive_all_btn/UI+678 sends action1 after confirmation.
        // Action2 belongs to max_level_bonus_btn/UI+658, never ordinary level rewards.
        int first=request.Action==1?1:request.Level,last=request.Level;
        for(int level=first;level<=last;level++)
        for(byte tier=request.Action==1?(byte)0:request.Tier;tier<=(request.Action==1?(state.Advanced?1:0):request.Tier);tier++)
        {
            if(Claimed(state,level,tier))continue;
            var rewards=definition.Rewards.GetValueOrDefault(level,[]).Where(r=>r.Tier==tier).ToArray();
            if(rewards.Length==0)continue;
            foreach(var reward in rewards)
            {
                var template=templates.Get(reward.Template)??throw new InvalidDataException("Battle Pass reward template has no verified delivery owner");
                if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("Battle Pass equipment reward needs an explicit instance planner");
                grants.Add(LocalGiftBoxRules.Grant(template,reward.Count,now));
            }
            int bit=tier*112+level-1;bits[bit/8]|=(byte)(1<<(bit%8));
        }
        if(grants.Count==0)throw new InvalidDataException("Battle Pass reward already claimed or absent");
        var grantList=grants.ToImmutable();
        var (next,nextChar,mailDelivered)=GrantOrDeliverMail(account,before,grantList,now,definition,request,allowMailFallback);
        if(!mailDelivered)(next,_)=LocalContractActivation.ActivateNewInventoryContracts(before,next,now);
        state=state with {Claims=Convert.ToHexString(bits)};
        return new(next with {Premium=next.Premium with {BattlePass=state}},request,definition,now)
            {TownScene=townScene,AllowMailFallback=allowMailFallback,Character=nextChar,MailDelivered=mailDelivered};
    }
    private static (LocalAssetsSnapshot Next,LocalCharacter Character,bool MailDelivered) GrantOrDeliverMail(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,ImmutableArray<LocalAssetGrant> grants,
        DateTimeOffset now,LocalBattlePassDefinition definition,LocalBattlePassClaim request,bool allowMailFallback)
    {
        var selected=account.Selected!;
        try
        {
            return (LocalAssetMutations.PlanGrant(account,before,grants.ToArray()),selected,false);
        }
        catch(InvalidDataException ex) when (allowMailFallback && !grants.IsDefaultOrEmpty && ex.Message==LocalAssetMutations.DestinationFullReason)
        {
            // 110CN 背包分页满时自动降级发送系统邮件（每封最多 10 个附件），避免战令一键领奖卡死。
            var workingChar=selected;
            bool anyDelivered=false;
            uint created=checked((uint)Math.Max(1L,now.ToUnixTimeSeconds()));
            string seasonTag=definition.ResourceHash.Length>=8?definition.ResourceHash[..8]:"bp";
            const int batchSize=10;
            for(int offset=0,part=0;offset<grants.Length;offset+=batchSize,part++)
            {
                int take=Math.Min(batchSize,grants.Length-offset);
                var slice=grants.AsSpan(offset,take).ToImmutableArray();
                string key=$"bp-claim:{seasonTag}:r{before.Revision}:a{request.Action}:t{request.Tier}:l{request.Level}:p{part}";
                var draft=new LocalSystemMailDraft("阿拉德探险记","阿拉德探险记奖励","因背包空间不足，您的阿拉德探险记奖励已发送至邮箱，请及时查收。",0,slice);
                var delivery=LocalMailboxRules.Deliver(workingChar.Id,workingChar.Gameplay.Mailbox,key,draft,created);
                workingChar=workingChar with {Gameplay=workingChar.Gameplay with {Mailbox=delivery.Next}};
                anyDelivered|=delivery.Created;
            }
            var next=LocalAssetMutations.PlanChange(account,before,[],[],new(),nextCharacter:workingChar);
            return (next,workingChar,anyDelivered);
        }
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassPlan plan,ILocalItemTemplates templates)
    {
        var expected=Claim(account,before,plan.Request,plan.Definition,templates,plan.ClaimedAt,plan.TownScene,plan.AllowMailFallback);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||plan.MailDelivered!=expected.MailDelivered
            ||(plan.MailDelivered && !LocalAssetsRules.SameAccountFacts(
                account with {Characters=[expected.Character??account.Selected!],Selected=expected.Character??account.Selected!},
                account with {Characters=[plan.Character??account.Selected!],Selected=plan.Character??account.Selected!})))
            throw new InvalidDataException("Battle Pass claim differs from complete rewards and account claim bits");
    }
}
