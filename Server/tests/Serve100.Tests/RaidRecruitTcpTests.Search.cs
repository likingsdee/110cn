using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task RecruitSearch()
    {
        await using var fixture=await Fixture.Create(3);
        var leader=await fixture.OpenReady("cloud:201");
        var viewer=await fixture.OpenReady("cloud:202");
        var raid=await Create(leader,fixture,fixture.Uid("cloud:201"),"ALPHA",20);
        await viewer.Directory(rows=>rows.Length==1&&rows[0].Metadata.Id==raid.Id);
        // Non-zero native struct padding from the production search.
        byte[] captured=Convert.FromHexString("0000000000050000010783504A00000000");
        var body=await Search(captured,71,743);
        var reader=new PacketReader(body);
        Check.Equal(1U,reader.U32());Check.Equal(1U,reader.U32());Check.Equal(1U,reader.U32());
        AssertMetadata(ReadMetadata(ref reader),raid.Id,3,"ALPHA",fixture.Uid("cloud:201"),"RecruitAlice");
        Check.Equal((byte)1,reader.U8());_=reader.U8();_=reader.U32();reader.End();

        var filtered=new PacketWriter().Raw(captured.AsSpan(0,13)).U32(4).Raw("BETA"u8).Bytes();
        Check.Bytes(new byte[12],await Search(filtered,73,743));
        var nextPage=(byte[])captured.Clone();nextPage[1]=33;
        byte[] emptyPage=await Search(nextPage,75,743);
        Check.Equal(12,emptyPage.Length);Check.Equal(1U,BitConverter.ToUInt32(emptyPage,0));Check.Equal(0U,BitConverter.ToUInt32(emptyPage,8));
        Check.Bytes(new byte[4],await Search([1],77,742));
        var secondLeader=await fixture.OpenReady("cloud:203");
        var second=await Create(secondLeader,fixture,fixture.Uid("cloud:203"),"BRAVO",30);
        await viewer.Directory(rows=>rows.Length==2);
        var byTitle=(byte[])captured.Clone();byTitle[5]=3;byTitle[6]=1;
        var sorted=await Search(byTitle,79,743);
        var list=new PacketReader(sorted);
        Check.Equal(2U,list.U32());Check.Equal(2U,list.U32());Check.Equal(2U,list.U32());
        Check.Equal(second.Id,ReadMetadata(ref list).Id);
        Check.Equal((byte)1,list.U8());_=list.U8();_=list.U32();
        Check.Equal(raid.Id,ReadMetadata(ref list).Id);
        Check.Equal((byte)1,list.U8());_=list.U8();_=list.U32();list.End();
        var otherRole=(byte[])captured.Clone();otherRole[9]=2;
        Check.Bytes(new byte[12],await Search(otherRole,81,743));

        async Task<byte[]> Search(byte[] request,ushort sequence,ushort notification)
        {
            int mark=viewer.Mark;
            await viewer.Send(825,request,sequence);
            await viewer.Send(120,[],(ushort)(sequence+1));
            var barrier=await viewer.Wait(p=>p.Class==1&&p.Opcode==120&&p.Sequence==sequence+1,mark);
            var results=viewer.History().Where(row=>row.Index>=mark&&row.Index<barrier.Index
                &&row.Packet.Class==0&&row.Packet.Opcode==notification&&row.Packet.Sequence==sequence).ToArray();
            Check.Equal(1,results.Length);return results[0].Packet.Body;
        }
    }
}
