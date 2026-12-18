namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    // These five already-supported objectives are owned by the character:
    // 8717/8718 unlock the existing town/compass entrances and 8720 owns the
    // frozen story-run receipts. Their native synchronization hint does not
    // change those owners or open arbitrary account/event quests.
    private static bool WeiyangCharacterIntroduction(ushort id,string text)
    {
        if(id is <8717 or >8721)return false;
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name,int fallback)=>LocalGameplayResourceText.Scalar(text,name,fallback);
        int[] Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name)).ToArray();
        (int source,int target,int objective)=id switch
        {
            8717=>(2,-1,2),8718=>(400001114,-1,400001114),8719=>(400001114,400001122,400001122),
            8720=>(400001122,400001140,400000708),_=>(400001140,400001114,400001114)
        };
        return Scalar("synchronization account quest",0)==1&&Tag("grade")=="side"
            &&Tag("type")== (id==8720?"clear map":"meet npc")
            &&Scalar("npc index",0)==source&&Scalar("complete npc index",0)==target
            &&Data("int data").SequenceEqual(new[]{objective})
            &&Data("pre required quest").SequenceEqual(id==8717?Array.Empty<int>():new[]{id-1})
            &&Data("level").SequenceEqual(new[]{100,10000})
            &&Data("dungeon info").SequenceEqual(id==8720?new[]{400000186,-1}:Array.Empty<int>());
    }
}
