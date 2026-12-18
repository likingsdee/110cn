using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WeiyangActorProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang actor Mode1 always carries the native worn jade block before buff skills",Mode1);
        yield return ("Weiyang actor Mode3 carries signed four-option native16 and preserves its following tail",Mode3);
        yield return ("Weiyang actor empty and nine-item lists have an explicit native count byte",Capacity);
        yield return ("Weiyang actor rejects duplicate non-worn slots invalid templates and incomplete native16",Invalid);
    }
    private static LocalCharacterView Character(params LocalWeiyangWornView[] rows)=>
        new(0x1234,"Jade",0,100,0,0,new byte[92],true,Experience:0x1122334455667788)
            {BuffSkill=0x2345,WeiyangWorn=rows};
    private static LocalWeiyangWornView Real()=>new(200,400410174,
        [6,19,49,8,226,127,128,255,0,0,0,0,0,0,0,0]);
    // Independent little-endian vector for native033EDC30. Ordinary equipment count is zero.
    private static byte[] Expected(byte mode,IReadOnlyList<LocalWeiyangWornView> rows)
    {
        int idOffset=mode==1?21:13,oddOffset=mode==1?133:125,tailLength=mode==1?34:51;
        var body=new byte[oddOffset+1+21*rows.Count+tailLength];body[0]=mode;body[1]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(idOffset),0x1234);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(idOffset+2),0x1122334455667788);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(idOffset+10),92);
        body[oddOffset]=checked((byte)rows.Count);int cursor=oddOffset+1;
        foreach(var row in rows)
        {
            body[cursor]=row.Slot;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(cursor+1),row.TemplateId);
            row.Native16.CopyTo(body,cursor+5);cursor+=21;
        }
        if(mode==1){body[cursor]=0x45;body[cursor+1]=0x23;body[cursor+11]=255;}
        else body[cursor+8]=255;
        return body;
    }
    private static Task Mode1()
    {
        var row=Real();var character=Character(row);var expected=Expected(1,[row]);
        Check.Equal(189,expected.Length);
        Check.Bytes(expected,LocalEntryPackets.Mode1(character,full:false));
        Check.Bytes(expected,LocalEntryPackets.Mode1(character,full:true));
        return Task.CompletedTask;
    }
    private static Task Mode3()
    {
        var real=Real();var virtualRow=new LocalWeiyangWornView(204,400410008,
            [19,20,0,0,200,255,0,0,0,0,0,0,0,0,0,0]);
        Check.Bytes(Expected(3,[real,virtualRow]),LocalEntryPackets.Mode3(Character(real,virtualRow)));
        return Task.CompletedTask;
    }
    private static Task Capacity()
    {
        var empty=Character();Check.Bytes(Expected(1,[]),LocalEntryPackets.Mode1(empty));
        Check.Bytes(Expected(3,[]),LocalEntryPackets.Mode3(empty));
        var rows=Enumerable.Range(200,9).Select(slot=>new LocalWeiyangWornView((byte)slot,400410174,
            [6,0,0,0,1,0,0,0,0,0,0,0,0,0,0,0])).ToArray();
        Check.Bytes(Expected(1,rows),LocalEntryPackets.Mode1(Character(rows)));
        Check.Bytes(Expected(3,rows),LocalEntryPackets.Mode3(Character(rows)));
        // The town summary is a different reader and must not gain this helper's block.
        Check.Bytes(LocalEntryPackets.Mode0(empty),LocalEntryPackets.Mode0(Character(Real())));
        return Task.CompletedTask;
    }
    private static Task Invalid()
    {
        var row=Real();
        foreach(var rows in new LocalWeiyangWornView[][]
            {[row,row],[row with {Slot=199}],[row with {Slot=209}],[row with {TemplateId=0}],
             [row with {TemplateId=uint.MaxValue}],[row with {Native16=new byte[15]}],
             [row with {Native16=new byte[17]}],[row with {Native16=null!}],[null!],
             Enumerable.Repeat(row,10).ToArray()})
        {
            var character=Character(rows);
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode1(character));
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode3(character));
        }
        var absent=Character() with {WeiyangWorn=null!};
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode1(absent));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode3(absent));
        return Task.CompletedTask;
    }
}
