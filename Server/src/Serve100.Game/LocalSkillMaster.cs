using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSkillMasterExpiry(DateTimeOffset CheckedAt,bool InitializeDuel=false);

public static class LocalSkillMasterRules
{
    // The current PVF explicitly returns unusable ranks' points on reconnect.
    // Reuse normal learning eligibility/caps and exact per-rank costs.
    // Never refund an account with no contract.
    public static LocalGameplayProfile Expire(LocalAccountSnapshot account,LocalGameplayProfile profile,
        ILocalSkillCatalog catalog,DateTimeOffset now)
    {
        LocalPremiumRules.Validate(account.Premium);
        if(account.Selected is not {} character||!profile.Initialized||account.Premium.SkillMasterExpiresAt==0
            ||LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,now)>0)return profile;
        var current=Page(character.Job,character.Level,profile,catalog);
        if(profile.SkillStyles is {} styles)
        {
            if(styles.Active>1||styles.Other is null||styles.Other.CommandLocks is not null)
                throw new InvalidDataException("Invalid ordinary skill style entitlement");
            LocalSkillCommandLocks.Validate(profile.CommandLocks);
            // Only project an already persisted inactive page. Expiration never
            // grants an entitlement, switches its index, or touches duel points.
            var previous=profile with {Skills=styles.Other.Skills,
                Progression=profile.Progression with {Sp=styles.Other.Sp,Tp=styles.Other.Tp},SkillStyles=null,DuelSkills=null};
            var other=Page(character.Job,character.Level,previous,catalog);
            if(!ReferenceEquals(previous,other))current=current with {SkillStyles=styles with {
                Other=new(other.Skills,other.Progression.Sp,other.Progression.Tp)}};
        }
        return current;
    }
    private static LocalGameplayProfile Page(byte job,byte level,LocalGameplayProfile profile,ILocalSkillCatalog catalog)
    {
        LocalSkillsRules.Validate(profile.Skills);
        var grants=catalog.AdvancementGrants(job,level,profile.Progression.GrowType).ToDictionary(g=>g.Id,g=>g.Level);
        var rows=profile.Skills.ToList();long sp=profile.Progression.Sp,tp=profile.Progression.Tp;bool changed=false;
        var removed=new HashSet<ushort>();
        bool repeat;
        do
        {
            repeat=false;
            for(int i=rows.Count-1;i>=0;i--)
            {
                var row=rows[i];var definition=catalog.Get(job,row.Id)
                    ??throw new InvalidDataException("Contract refund cannot resolve the saved skill definition");
                LocalSkillsRules.ValidateDefinition(definition);
                if(!definition.Purchasable||definition.GuildSkill)continue;
                int free=Math.Max(definition.FreeLevel,grants.GetValueOrDefault(row.Id));
                // Remove the contract bonus using the same PVF restrictions as
                // normal learning, while preserving free/advancement grants.
                int cap=definition.Available(profile)?definition.Cap(level,profile.Progression.GrowType):0;
                int keep=Math.Min(row.Level,Math.Max(free,cap));
                if(definition.Prerequisites.Any(p=>removed.Contains(p.Id)&&rows.All(s=>s.Id!=p.Id||s.Level<p.Level)))keep=Math.Min(keep,free);
                if(keep==row.Level)continue;
                for(int rank=keep+1;rank<=row.Level;rank++)
                    if(definition.UsesTp)tp=checked(tp+definition.TpCost(rank));
                    else sp=checked(sp+definition.Cost(rank,profile.Quests));
                if(keep==0)rows.RemoveAt(i);else rows[i]=row with {Level=checked((byte)keep)};
                removed.Add(row.Id);repeat=true;changed=true;
            }
        }while(repeat);
        if(!changed)return profile;
        if(sp>ushort.MaxValue||tp>ushort.MaxValue)throw new InvalidDataException("Contract refund exceeds saved point capacity");
        return profile with {Skills=rows.OrderBy(s=>s.Id).ToImmutableArray(),
            Progression=profile.Progression with {Sp=(ushort)sp,Tp=(ushort)tp}};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalCharacter next,LocalSkillMasterExpiry expiry,
        ILocalSkillCatalog catalog)
    {
        if(expiry.CheckedAt.ToUnixTimeSeconds()<=0||account.Selected is not {} original||!original.Gameplay.Initialized)
            throw new InvalidDataException("Contract expiration lacks an initialized selected owner");
        var expected=original with {Gameplay=Expire(account,original.Gameplay,catalog,expiry.CheckedAt)};
        if(expiry.InitializeDuel)expected=expected with {Gameplay=LocalSkillBuilds.InitializeDuel(expected.Gameplay)};
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected},account with {Selected=next}))
            throw new InvalidDataException("Contract expiration must preserve every unrelated character fact and exact refund");
    }
}
