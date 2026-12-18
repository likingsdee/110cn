using System.Text;
using Serve100.Infrastructure.Resources;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidSirocoSourceTests
{
    // Synthetic initial prefix only. The full resource test independently
    // reads the actual Proc and indexed mobs through the existing provider.
    private static string Initial()
    {
        var text=new StringBuilder("[MOTION]\n[BASE ANI]\n`../Animation/Stay.ani`\n[/MOTION]\n[TRIGGER]\n[LIMIT]\n1\n[BEGIN IF]\n");
        foreach(var (dungeon,symbol) in new[]{(100000269,221),(100000270,222),(100000271,223)})
        {
            if(symbol!=221)text.Append("[ELSE IF]\n");
            text.Append($"[DUNGEON INDEX]\n{dungeon}\n[/DUNGEON INDEX]\n[BEGIN IF]\n");
            foreach(int type in new[]{0,1,2})
            {
                if(type!=0)text.Append("[ELSE IF]\n");
                text.Append($"[CHECK RAID SYMBOL]\n{symbol}\n[=]\n{type}\n[DO BEHAVIOR]\n[ME]\n{type}\n");
            }
            text.Append("[END IF]\n");
        }
        text.Append("[END IF]\n[/TRIGGER]\n");
        foreach(var (phase,monster) in new[]{(2,109011149),(0,109011279),(1,109011144)})
            text.Append($"[BEHAVIOR]\n[PHASE SHIFT MAP]\n{phase} 1\n[SUMMON MONSTER]\n[INDEX]\n{monster}\n[LEVEL]\n0\n[POS]\n801 309 0\n[USE MAP POS]\n[NO EFFECT]\n[SUMMON MARK]\n0\n[IGNORE UPGRADE ABILITY BY SUMMONER]\n[/SUMMON MONSTER]\n[/BEHAVIOR]\n");
        return text.ToString();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Siroco guide and hard initial Proc preserve mode-specific slots and reject cross-mode grammar",()=>{
            string ordinary=Initial();
            string hard=ordinary.Replace("100000269","100000367",StringComparison.Ordinal)
                .Replace("100000270","100000368",StringComparison.Ordinal).Replace("100000271","100000369",StringComparison.Ordinal);
            string guide=ordinary[..ordinary.IndexOf("[DUNGEON INDEX]",StringComparison.Ordinal)]
                +ordinary[(ordinary.IndexOf("[CHECK RAID SYMBOL]",StringComparison.Ordinal))..ordinary.IndexOf("[END IF]",StringComparison.Ordinal)]
                +"[END IF]\n[/TRIGGER]\n"+ordinary[ordinary.IndexOf("[BEHAVIOR]",StringComparison.Ordinal)..];
            var g=SirocoBossInitialProcReader.Read(guide,LocalRaidMode.Guide);
            Check.True(g.Slots.Select(s=>(s.Dungeon,s.SymbolKey)).SequenceEqual(new[]{(100000411,221)}));
            Check.Equal(3,g.Behaviors.Length);
            var h=SirocoBossInitialProcReader.Read(hard,LocalRaidMode.Hard);
            Check.True(h.Slots.Select(s=>s.Dungeon).SequenceEqual(new[]{100000367,100000368,100000369}));
            foreach(var pair in new[]{(guide,LocalRaidMode.Normal),(hard,LocalRaidMode.Normal),(ordinary,LocalRaidMode.Guide),
                (ordinary,LocalRaidMode.Hard),(guide,LocalRaidMode.Hard),(hard,LocalRaidMode.Guide),(guide,LocalRaidMode.Squad)})
                Check.Throws<InvalidDataException>(()=>SirocoBossInitialProcReader.Read(pair.Item1,pair.Item2));
            Check.Throws<InvalidDataException>(()=>SirocoBossInitialProcReader.Read(guide.Replace("[CHECK RAID SYMBOL]\n221","[CHECK RAID SYMBOL]\n222",StringComparison.Ordinal),LocalRaidMode.Guide));
            return Task.CompletedTask;
        });
        yield return("Siroco initial Proc source preserves actual slot form operands and unexecuted suffix",()=>{
            string suffix="\n[TRIGGER]\n[not interpreted safety logic]\n";var text=Initial();var parsed=SirocoBossInitialProcReader.Read(text+suffix);
            Check.Equal(3,parsed.Slots.Length);Check.Equal(3,parsed.Behaviors.Length);Check.Equal("../Animation/Stay.ani",parsed.MotionAnimationRaw);
            Check.True(parsed.Slots.Select(s=>s.Dungeon).SequenceEqual(new[]{100000269,100000270,100000271}));
            Check.True(parsed.Slots.Select(s=>s.SymbolKey).SequenceEqual(new[]{221,222,223}));
            Check.True(parsed.Behaviors.Select(s=>s.MonsterIndex).SequenceEqual(new[]{109011149,109011279,109011144}));
            Check.True(parsed.Behaviors.Select(s=>s.PhaseShiftRaw[0]).SequenceEqual(new[]{2,0,1}));
            Check.True(parsed.Behaviors.All(s=>s.PhaseShiftRaw[1]==1&&s.LevelRaw==0&&s.PositionRaw.SequenceEqual(new[]{801,309,0})));
            Check.Equal(text+suffix,(text+suffix)[..parsed.ConsumedCharacters]+parsed.UnexecutedSuffix);
            Check.True(parsed.UnexecutedSuffix.EndsWith(suffix,StringComparison.Ordinal));
            return Task.CompletedTask;
        });
        yield return("Siroco initial Proc source rejects residual conditional malformed and foreign prefix",()=>{
            var text=Initial();
            foreach(var invalid in new[]{text.Replace("100000269","100000001",StringComparison.Ordinal),
                text.Replace("[CHECK RAID SYMBOL]\n221","[CHECK RAID SYMBOL]\n222",StringComparison.Ordinal),
                text.Replace("[USE MAP POS]","[USE MAP POS]\n999",StringComparison.Ordinal),
                text.Replace("[LIMIT]\n1","[LIMIT]\n1oops",StringComparison.Ordinal),
                text.Replace("801 309 0","801 0 0",StringComparison.Ordinal),text[..^20],text+"[unknown suffix]",new string('x',1024*1024+1)})
                Check.Throws<InvalidDataException>(()=>SirocoBossInitialProcReader.Read(invalid));
            return Task.CompletedTask;
        });
        yield return("Siroco dummy proc reference requires one path within the same monster tree",()=>{
            Check.Equal("Action/Proc.act",SirocoBossFormSourceAdapter.ProcReference("[proc action]\n`Action/Proc.act`\n[think term]\n80"));
            Check.Equal("monster/raid/Dummy/Action/Proc.act",SirocoBossFormSourceAdapter.ResolveProcPath("monster/raid/Dummy/Boss.mob","Action/Proc.act"));
            Check.Equal("monster/raid/Action/Proc.act",SirocoBossFormSourceAdapter.ResolveProcPath("monster/raid/Dummy/Boss.mob","../Action/Proc.act"));
            foreach(string reference in new[]{"../../../outside.act","C:/outside.act","/outside.act","Action/Proc.mob","Action/Bad\nPath.act"})
                Check.Throws<InvalidDataException>(()=>SirocoBossFormSourceAdapter.ResolveProcPath("monster/raid/Dummy/Boss.mob",reference));
            foreach(string invalid in new[]{"[proc action]\n`a.act`\n[proc action]\n`b.act`","[proc action]\n`a.act` junk","[proc action]\n7"})
                Check.Throws<InvalidDataException>(()=>SirocoBossFormSourceAdapter.ProcReference(invalid));
            return Task.CompletedTask;
        });
    }
}
