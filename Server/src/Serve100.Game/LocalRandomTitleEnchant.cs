using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRandomTitleEnchantEffect(string Job,int SkillId,int Level);
public sealed record LocalRandomTitleEnchantOption(ushort Id,int Weight,ImmutableArray<LocalRandomTitleEnchantEffect> Effects);
public sealed record LocalRandomTitleEnchantDefinition(ushort TableId,string TableHash,ImmutableArray<LocalRandomTitleEnchantOption> Options)
{
    // This server uses the PVF integers as relative weights. The original
    // server's random-number algorithm is not part of the client evidence.
    public int TotalWeight
    {
        get
        {
            Require(TableId>0 && TableHash is {Length:64} && TableHash.All(Uri.IsHexDigit),"table identity");
            Require(!Options.IsDefaultOrEmpty,"empty options");
            var ids=new HashSet<ushort>();int total=0;
            foreach(var option in Options)
            {
                if(option is null)throw new InvalidDataException("Random title enchant: null option");
                Require(option.Id>0 && ids.Add(option.Id) && option.Weight>=0,"option identity or weight");
                Require(!option.Effects.IsDefaultOrEmpty && option.Effects.Length<=2,"effect count");
                var skills=new HashSet<(string,int)>();
                foreach(var effect in option.Effects)
                    Require(effect is not null && SupportedJob(effect.Job) && effect.SkillId>0 && effect.Level>0
                        && skills.Add((effect.Job,effect.SkillId)),"skill effect");
                try{total=checked(total+option.Weight);}
                catch(OverflowException ex){throw new InvalidDataException("Random title enchant total weight exceeds Int32",ex);}
            }
            // Zero-weight PVF rows retain their native option IDs but cannot be drawn.
            Require(total>0,"empty positive-weight range");
            return total;
        }
    }
    public LocalRandomTitleEnchantOption Select(int draw)
    {
        int total=TotalWeight;
        Require(draw>=0 && draw<total,"draw outside relative-weight range");
        int end=0;
        foreach(var option in Options)
        {
            end=checked(end+option.Weight);
            if(draw<end)return option;
        }
        throw new InvalidDataException("Random title enchant selection is incomplete");
    }
    private static bool SupportedJob(string job)=>job is "[swordman]" or "[fighter]" or "[gunner]" or "[mage]" or "[priest]"
        or "[at gunner]" or "[thief]" or "[at fighter]" or "[at mage]" or "[demonic swordman]" or "[creator mage]"
        or "[at swordman]" or "[knight]" or "[demonic lancer]" or "[at priest]" or "[gun blader]";
    private static void Require(bool condition,string reason)
    {if(!condition)throw new InvalidDataException("Random title enchant: "+reason);}
}
