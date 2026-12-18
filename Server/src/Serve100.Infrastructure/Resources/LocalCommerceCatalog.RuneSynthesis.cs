using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<byte,HashSet<uint>> _runeSynthesisNpcs=[];
    private void PrepareRuneSynthesisNpc(uint npc,string role)
    {
        foreach(var (group,tag,value) in new[]{((byte)0,"rune compound",0),((byte)1,"talisman compound",0),((byte)2,"talisman compound",1)})
            if(Regex.IsMatch(role,@"`\["+Regex.Escape(tag)+@"\]`\s+"+value+@"(?=\s|$)",RegexOptions.CultureInvariant))
            {
                if(!_runeSynthesisNpcs.TryGetValue(group,out var npcs))_runeSynthesisNpcs.Add(group,npcs=[]);
                npcs.Add(npc);
            }
    }
    public void RequireRuneSynthesis(LocalCharacter character,byte group)
    {
        Ready();
        if(!_runeSynthesisNpcs.TryGetValue(group,out var npcs)||_townScenes is null||_visibility is null
            ||!npcs.Any(npc=>_townScenes.HasNpc(character,npc)&&_visibility.Allows(character,npc)))
            throw new InvalidDataException("Rune synthesis NPC is absent, hidden or has no matching compound role in this town");
    }
    internal void RequirePortableRuneSynthesis(LocalCharacter character)
    {
        Ready();
        if(_townScenes?.HasAccessibleArea(character)!=true)
            throw new InvalidDataException("Portable rune synthesis requires an accessible village or Seria room");
    }
}
