using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalClientReportRequest(string Name,ImmutableArray<uint> Values,ImmutableArray<byte> Opaque,
    int Count=0,uint? Subtype=null,bool Available=true);

/// <summary>Matching100 client observations; these fields never authorize gameplay or authentication.</summary>
public static class LocalClientReportPackets
{
    public const int MaximumBody=4096,MaximumMemoryRows=64,MaximumLagRows=55,PerformanceTelemetryBytes=362;
    public static LocalClientReportRequest Read(ushort opcode,ReadOnlySpan<byte> body,bool client110=false)
    {
        if(body.Length>MaximumBody)throw new ProtocolException("Client report exceeds body budget");
        var reader=new PacketReader(body);var values=ImmutableArray.CreateBuilder<uint>();
        ImmutableArray<byte> opaque=[];int count=0;uint? subtype=null;bool available=true;
        string name;
        switch(opcode)
        {
            case 1270:name="CheckUserConnection";break;
            case 123:
                name="CharacterStatistic";count=6;
                for(int i=0;i<6;i++)values.Add(reader.U32());break;
            case 171:
                name="ClientSpecStatistic";values.Add(reader.U8());values.Add(reader.U8());count=reader.U8();
                if(count!=4)throw new ProtocolException("Unsupported client specification report shape");
                for(int i=0;i<count;i++){values.Add(reader.U8());values.Add(reader.U32());values.Add(reader.U32());}break;
            case 1256:
                name="LogConnectProcess";opaque=[..reader.Raw(13)];values.Add(reader.U32());values.Add(reader.U32());break;
            case 1314:
                name="LogDomainConnect";opaque=[..reader.Raw(13)];
                for(int i=0;i<4;i++)values.Add(reader.U32());break;
            case 1563:
                name="ClientBeginningMemory";count=Rows(ref reader,MaximumMemoryRows,8);
                for(int i=0;i<count;i++){values.Add(reader.U32());values.Add(reader.U32());}break;
            case 1134:
                name="FrameLagPerDungeon";count=Rows(ref reader,MaximumLagRows,17);
                for(int i=0;i<count;i++)
                {values.Add(reader.U32());values.Add(reader.U32());values.Add(reader.U8());values.Add(reader.U32());values.Add(reader.U32());}break;
            case 468:
                name="CompatibilityIndex";values.Add(reader.U8());values.Add(reader.U8());values.Add(reader.U32());
                for(int i=0;i<4;i++)values.Add(reader.U16());values.Add(reader.U8());values.Add(reader.U8());break;
            case 585:
                name="SecurityStatus";subtype=reader.U32();
                switch(subtype.Value)
                {
                    case 15:case 48:case 79:values.Add(reader.U32());break;
                    case 55:values.Add(reader.U32());values.Add(reader.U32());break;
                    case 50:opaque=[..reader.Block(1024)];count=opaque.Length;break;
                    case 78:
                        opaque=[..reader.Block(256)];
                        if(opaque.Length%2!=0)throw new ProtocolException("Security report pair length is odd");
                        count=opaque.Length/2;break;
                    // Live 100CN subtypes whose complete bounded shape is one scalar.
                    case 0:case 1:case 2:case 3:case 6:case 19:case 41:case 42:case 49:case 56:case 58:case 61:case 84:
                        values.Add(reader.U32());break;
                    // Live 100CN subtypes whose complete bounded shape is two scalars.
                    case 14:case 62:case 63:
                        values.Add(reader.U32());values.Add(reader.U32());break;
                    default:
                        // Reject the unknown report without treating its unconfirmed tail as parsed fields.
                        available=false;_ =reader.Raw(reader.Remaining);break;
                }
                if(client110&&reader.Remaining>0)
                {
                    // 110CN expands certain security telemetry subtypes (e.g. subtype 48 on dungeon load sends
                    // U32(48)+U32(1)+32B 0xFF = 40B). Consume bounded trailing bytes instead of kicking the session.
                    opaque=[..opaque,..reader.Raw(reader.Remaining)];
                }
                break;
            case 433:
                name="MercenaryInfo";available=false;count=reader.U8();
                for(int i=0;i<count;i++)values.Add(reader.U8());break;
            case 943:name="IgaVersion";available=false;opaque=[..reader.Raw(15)];break;
            // Native reports observed on the 2026-11-15/16 cloud runs. Their
            // client senders build these exact bounded shapes; no ACK consumer
            // is registered in the matching client or the 100CN server, so the
            // server only observes them and never invents a reply.
            case 1566:
                name="ClientCounter1566";
                if(body.Length!=4)throw new ProtocolException("Client counter report requires four bytes");
                values.Add(reader.U32());break;
            case 744:
                name="ClientStatistics744";
                if(client110)
                {
                    // 110CN DNF.exe 0x059c65cf..0x059c6628: 统计项由 37 扩为 42 (0x2a)，逻辑体长 0x2e8+0x64=844B
                    // （经 16B 加密块对齐后 Wire Body 实测 848B / 帧长 861B）。同时兼容 744B。
                    if(body.Length!=744&&body.Length is <844 or >860)
                        throw new ProtocolException("110CN client statistics report requires 744 or 844..860 bytes");
                    opaque=[..reader.Raw(body.Length)];count=body.Length>=844?42:37;break;
                }
                if(body.Length!=744)throw new ProtocolException("Client statistics report requires 744 bytes");
                opaque=[..reader.Raw(744)];count=37;break;
            case 1419:
                name="ClientStatistics1419";
                values.Add(reader.U32());count=reader.U16();
                if(count<0||count>64||reader.Remaining!=(long)count*42)
                    throw new ProtocolException("Client statistics report has an invalid row boundary");
                opaque=[..reader.Raw(count*42)];break;
            case 1280:
                name="WishItemInfo";
                if(body.Length!=4)throw new ProtocolException("Wish item report requires four bytes");
                values.Add(reader.U32());break;
            case 1281:
                name="WishItemList";count=reader.U16();
                if(count<0||count>64||reader.Remaining!=(long)count*11)
                    throw new ProtocolException("Wish item list has an invalid row boundary");
                for(int i=0;i<count;i++)
                {values.Add(reader.U32());values.Add(reader.U8());values.Add(reader.U8());values.Add(reader.U8());values.Add(reader.U32());}
                break;
            case 250:
                name="ClientStatistics250";
                values.Add(reader.U8());
                for(int i=0;i<7;i++){values.Add(reader.U16());values.Add(reader.U32());}
                if(reader.Remaining<12)throw new ProtocolException("Client statistics report is truncated");
                values.Add(reader.U16());values.Add(reader.U32());values.Add(reader.U16());
                opaque=[..reader.Raw(reader.Remaining)];break;
            case 279:
                name="NoticeListReport";
                if(body.Length<1)throw new ProtocolException("Notice list report is empty");
                count=reader.U8();opaque=[..reader.Raw(reader.Remaining)];break;
            case 194:
                name="PerformanceTelemetry194";
                if(body.Length<PerformanceTelemetryBytes)throw new ProtocolException("Client performance telemetry is truncated");
                var telemetryHead=reader.Raw(361);byte tailCount=reader.U8();
                if(tailCount>64||reader.Remaining!=(long)tailCount*5)
                    throw new ProtocolException("Client performance telemetry has an invalid tail boundary");
                count=tailCount;opaque=[..telemetryHead,..reader.Raw(tailCount*5)];break;
            case 862:
                name="ClientReport862";
                if(body.Length!=1)throw new ProtocolException("Client report 862 requires one byte");
                values.Add(reader.U8());break;
            case 1499:
                name="SearchGuildRanking";
                if(body.Length!=4)throw new ProtocolException("Guild ranking report requires four bytes");
                values.Add(reader.U32());break;
            case 1532:
                name="ClientReport1532";count=reader.U8();
                if(count<1||count>64||reader.Remaining!=(long)count*4)
                    throw new ProtocolException("Client report 1532 has an invalid row boundary");
                for(int i=0;i<count;i++){values.Add(reader.U8());values.Add(reader.U16());values.Add(reader.U8());}
                break;
            case 1927:
                name="TencentCloudSystemLoginCheck";
                if(client110)
                {
                    // 110CN 实测帧长 29B（解密体长 16B）与 17B 均存在，仅对 110CN 放宽有界长度。
                    if(body.Length is <1 or >64)throw new ProtocolException("110CN cloud login check report requires 1..64 bytes");
                    opaque=[..reader.Raw(body.Length)];break;
                }
                if(body.Length!=17)throw new ProtocolException("Cloud login check report requires 17 bytes");
                opaque=[..reader.Raw(17)];break;
            case 465:
                name="ClientReport465";
                if(body.Length is not (6 or 10))throw new ProtocolException("Client report 465 requires 6 or 10 bytes");
                opaque=[..reader.Raw(body.Length)];break;
            case 417:
                name="ClientMetric417";
                if(body.Length<5||reader.U8()!=0)throw new ProtocolException("Client metric report has an invalid header");
                uint metricLength=reader.U32();
                if(reader.Remaining!=(long)metricLength)throw new ProtocolException("Client metric report has an invalid length");
                var metric=reader.Raw((int)metricLength);
                foreach(byte ch in metric)if(ch is <0x20 or >0x7E)throw new ProtocolException("Client metric report requires visible ASCII");
                opaque=[..metric];count=(int)metricLength;break;
            case 682:
                name="ClientExitStatus682";
                if(body.Length!=1)throw new ProtocolException("Client exit status report requires one byte");
                values.Add(reader.U8());break;
            case 122:
                name="CompanionMonologue122";
                if(body.Length<11)throw new ProtocolException("Companion monologue report is truncated");
                byte speakerKind=reader.U8();ushort speakerReserved=reader.U16();uint speakerId=reader.U32();uint textLength=reader.U32();
                if(speakerKind is not (2 or 3)||speakerReserved!=0||reader.Remaining!=(long)textLength)
                    throw new ProtocolException("Companion monologue report has an invalid boundary");
                values.Add(speakerKind);values.Add(speakerId);
                opaque=[..reader.Raw((int)textLength)];count=(int)textLength;break;
            default:throw new ProtocolException("Unsupported client report opcode");
        }
        reader.End();return new(name,values.ToImmutable(),opaque,count,subtype,available);
    }
    private static int Rows(ref PacketReader reader,int maximum,int width)
    {
        uint count=reader.U32();
        if(count>maximum||reader.Remaining!=(long)count*width)throw new ProtocolException("Invalid client report row boundary");
        return (int)count;
    }
    // ACK433 and ACK943 both read no additional fields on the common flag0/errorU16 path.
    public static byte[] Unavailable()=>[0,0,0];
}
