using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record SirocoBossInitialBehavior(int BehaviorIndex,int MonsterIndex,
    ImmutableArray<int> PhaseShiftRaw,int LevelRaw,ImmutableArray<int> PositionRaw);
internal sealed record SirocoBossInitialSlot(int Dungeon,int SymbolKey);
internal sealed record SirocoBossInitialProc(string MotionAnimationRaw,
    ImmutableArray<SirocoBossInitialSlot> Slots,ImmutableArray<SirocoBossInitialBehavior> Behaviors,
    int ConsumedCharacters,string UnexecutedSuffix);

// A small recognizer for exactly the frozen initial chain. This is neither a
// generic action parser nor an executor for the subsequent safety/fallback VM.
internal static class SirocoBossInitialProcReader
{
    private const int Budget=1024*1024;
    internal static SirocoBossInitialProc Read(string text,LocalRaidMode mode=LocalRaidMode.Normal)
    {
        if(text.Length>Budget||mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard))
            throw new InvalidDataException("Siroco initial Proc exceeds the source budget or uses an unsupported mode.");
        var c=new Cursor(text);c.Tag("MOTION");c.Tag("BASE ANI");string animation=c.Quoted();c.Tag("/MOTION");
        c.Tag("TRIGGER");c.Tag("LIMIT");c.Integer(1);c.Tag("BEGIN IF");
        bool guide=mode==LocalRaidMode.Guide;
        int first=mode switch {LocalRaidMode.Normal=>100000269,LocalRaidMode.Hard=>100000367,_=>100000411};
        var slots=ImmutableArray.CreateBuilder<SirocoBossInitialSlot>(guide?1:3);
        for(int slot=0;slot<(guide?1:3);slot++)
        {
            if(slot!=0)c.Tag("ELSE IF");
            int dungeon=first+slot;
            if(!guide)
            {
                c.Tag("DUNGEON INDEX");c.Integer(dungeon);c.Tag("/DUNGEON INDEX");
                c.Tag("BEGIN IF");
            }
            for(int type=0;type<3;type++)
            {
                if(type!=0)c.Tag("ELSE IF");
                c.Tag("CHECK RAID SYMBOL");c.Integer(221+slot);c.EqualsTag();c.Integer(type);
                c.Tag("DO BEHAVIOR");c.MeTarget();c.Integer(type);
            }
            if(!guide)c.Tag("END IF");
            slots.Add(new(dungeon,221+slot));
        }
        c.Tag("END IF");c.Tag("/TRIGGER");
        var behaviors=ImmutableArray.CreateBuilder<SirocoBossInitialBehavior>(3);
        for(int index=0;index<3;index++)
        {
            c.Tag("BEHAVIOR");c.Tag("PHASE SHIFT MAP");var phase=ImmutableArray.Create(c.Integer(),c.Integer());
            c.Tag("SUMMON MONSTER");c.Tag("INDEX");int monster=c.Integer();if(monster<=0)throw c.Invalid();
            c.Tag("LEVEL");c.Integer(0);c.Tag("POS");c.Integer(801);c.Integer(309);c.Integer(0);
            if(c.TryTag("USE MAP POS"))
            {
                c.Tag("NO EFFECT");c.Tag("SUMMON MARK");c.Integer(0);
            }
            else
            {
                c.Tag("NO EFFECT");c.Tag("USE MAP POS");
                if(c.TryTag("SUMMON MARK"))c.Integer(0);
            }
            c.Tag("IGNORE UPGRADE ABILITY BY SUMMONER");c.Tag("/SUMMON MONSTER");c.Tag("/BEHAVIOR");
            behaviors.Add(new(index,monster,phase,0,[801,309,0]));
        }
        int consumed=c.Position;string suffix=text[consumed..];
        if(!string.IsNullOrWhiteSpace(suffix)&&!suffix.TrimStart().StartsWith("[TRIGGER]",StringComparison.Ordinal))throw c.Invalid();
        return new(animation,slots.ToImmutable(),behaviors.ToImmutable(),consumed,suffix);
    }
    private sealed class Cursor(string text)
    {
        internal int Position {get;private set;}
        private void Space(){while(Position<text.Length&&char.IsWhiteSpace(text[Position]))Position++;}
        internal InvalidDataException Invalid()=>new("Unsupported frozen Siroco initial Proc grammar at character "+Position.ToString(CultureInfo.InvariantCulture));
        internal bool TryTag(string name)
        {
            Space();string tag="["+name+"]";
            if(!text.AsSpan(Position).StartsWith(tag,StringComparison.Ordinal))return false;
            Position=checked(Position+tag.Length);return true;
        }
        internal void Tag(string name){if(!TryTag(name))throw Invalid();}
        internal void EqualsTag(){if(!TryTag("=")&&!TryTag("=="))throw Invalid();}
        internal void MeTarget()
        {
            if(TryTag("ME"))return;
            if(!Quoted().Equals("ME",StringComparison.Ordinal))throw Invalid();
        }
        internal int Integer()
        {
            Space();int start=Position;if(Position<text.Length&&text[Position]=='-')Position++;
            int digits=Position;while(Position<text.Length&&text[Position] is >= '0' and <= '9')Position++;
            if(Position==digits||Position<text.Length&&!char.IsWhiteSpace(text[Position])&&text[Position]!='['
                ||!int.TryParse(text.AsSpan(start,Position-start),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))throw Invalid();
            return value;
        }
        internal void Integer(int expected){if(Integer()!=expected)throw Invalid();}
        internal string Quoted()
        {
            Space();if(Position>=text.Length||text[Position]!='`')throw Invalid();int start=++Position;
            while(Position<text.Length&&text[Position]!='`')Position++;
            if(Position>=text.Length)throw Invalid();string value=text[start..Position];Position++;
            if(string.IsNullOrWhiteSpace(value)||value.Any(char.IsControl))throw Invalid();return value;
        }
    }
}
