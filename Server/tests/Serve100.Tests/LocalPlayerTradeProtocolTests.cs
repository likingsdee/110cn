using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Independent synthetic bodies derived from bounded native writers/readers, never captured traffic.</summary>
internal static class LocalPlayerTradeProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Player trade native C10 C11 preserve complete peer identities and opaque request fields",PeerRequests);
        yield return("Player trade native kind1 C10 preserves its exact eleven byte body",TradeInviteRequest);
        yield return("Player trade C24 preserves one state byte and rejects incomplete or padded requests",StateRequests);
        yield return("Player trade ACK10 ACK11 and N7 N8 keep conditional trade flags and timestamp widths",PeerResponses);
        yield return("Player trade N15 uses full153 core and only avatar conditional detail",OfferRows);
        yield return("Player trade committed count survives full inventory cargo mail and delta native cores",FiniteTradeProjectionTests.Run);
        yield return("Player trade N16 cancellation and N18 completion use independent destination vectors",ClosingVectors);
        yield return("Player trade N17 and native N642 retain their exact state and empty completion bodies",StateNotices);
        yield return("Player trade list4 uses the existing complete28 byte C19 and ordinary ACK19",MoveVector);
    }

    private static Task PeerRequests()
    {
        byte[] invite=Convert.FromHexString("34120078563412AA5504030201");
        var request=LocalPlayerTradePackets.ReadInvite(invite);
        Check.Equal((ushort)0x1234,request.TargetId);Check.Equal((byte)0,request.Mode);
        Check.Equal(0x12345678u,request.Gold);Check.Equal((ushort)0x55AA,request.NativeValue);Check.Equal(0x01020304u,request.OpaqueTail);
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadInvite(invite[..12]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadInvite([..invite,0]));
        var response=LocalPlayerTradePackets.ReadResponse(Convert.FromHexString("34120100000000"));
        Check.Equal((ushort)0x1234,response.TargetId);Check.Equal((byte)1,response.Mode);Check.Equal(0u,response.Value);
        response=LocalPlayerTradePackets.ReadResponse(Convert.FromHexString("34120101000000"));Check.Equal(1u,response.Value);
        response=LocalPlayerTradePackets.ReadResponse(Convert.FromHexString("341201785634128500"));
        Check.Equal((ushort)0x1234,response.TargetId);Check.Equal((byte)1,response.Mode);Check.Equal(0x12345678U,response.Value);
        Check.Equal((ushort?)0x85,response.RefusalCode);
        response=LocalPlayerTradePackets.ReadResponse(Convert.FromHexString("341201785634121300"));
        Check.Equal((ushort)0x1234,response.TargetId);Check.Equal((byte)1,response.Mode);Check.Equal(0x12345678U,response.Value);
        Check.Equal((ushort?)0x13,response.RefusalCode);
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadResponse(Convert.FromHexString("341201000000008600")));
        response=LocalPlayerTradePackets.ReadResponse(Convert.FromHexString("3412FFFFFFFFFF"));
        Check.Equal(byte.MaxValue,response.Mode);Check.Equal(uint.MaxValue,response.Value);
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadResponse(new byte[6]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadResponse(new byte[8]));
        return Task.CompletedTask;
    }

    private static Task StateRequests()
    {
        foreach(byte state in new byte[]{0,1,2,3,5,6,255})Check.Equal(state,LocalPlayerTradePackets.ReadState([state]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadState([]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadState([5,0]));return Task.CompletedTask;
    }

    private static Task TradeInviteRequest()
    {
        // Independent identities and nonzero opaque data in the observed kind1 shape.
        byte[] body=Convert.FromHexString("3412017856341204030201");
        var request=LocalPlayerTradePackets.ReadInvite(body);
        Check.Equal((ushort)0x1234,request.TargetId);Check.Equal((byte)1,request.Mode);
        Check.Equal(0x12345678U,request.Gold);Check.Equal(0x01020304U,request.OpaqueTail);
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadInvite(body[..10]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ReadInvite([..body,0]));
        return Task.CompletedTask;
    }

    private static Task PeerResponses()
    {
        Check.Bytes([1],LocalPlayerTradePackets.RequestAccepted());
        Check.Bytes(Convert.FromHexString("00341201"),LocalPlayerTradePackets.PeerRejected(0x1234,1));
        Check.Bytes(Convert.FromHexString("0134120100"),LocalPlayerTradePackets.ResponseAccepted(0x1234));
        Check.Bytes(Convert.FromHexString("01341201AB"),LocalPlayerTradePackets.ResponseAccepted(0x1234,0xAB));
        Check.Bytes(Convert.FromHexString("3412017856341204030201"),LocalPlayerTradePackets.Invitation(0x1234,0x12345678,0x01020304));
        Check.Bytes(Convert.FromHexString("34120178563412AB04030201"),LocalPlayerTradePackets.ResponseNotice(0x1234,1,0x12345678,0xAB,0x01020304));
        Check.Bytes(Convert.FromHexString("34120000000000"),LocalPlayerTradePackets.ResponseNotice(0x1234,0,0));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.Invitation(0,0));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ResponseAccepted(ushort.MaxValue));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.ResponseNotice(1,4,0));return Task.CompletedTask;
    }

    private static Task OfferRows()
    {
        var core=new byte[153];Convert.FromHexString("03004030201005000000").CopyTo(core,0);
        core[120]=0xAB;core[152]=0xCD;
        byte[] plain=LocalPlayerTradePackets.OfferChanged(core);Check.Bytes(core,plain);core[152]=0;
        Check.Equal((byte)0xCD,plain[152]);Check.Equal((byte)0xAB,plain[120]);
        byte[] avatar=LocalPlayerTradePackets.OfferChanged(core,new([1,2,3,4,5,6],[0x0A,0x0B],0x11223344));
        Check.Bytes([..core,..Convert.FromHexString("06000000010203040506020000000A0B44332211")],avatar);
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.OfferChanged(new byte[119]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.OfferChanged(core,new(new byte[31],[],0)));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.OfferChanged(core,new([],new byte[5],0)));
        var empty=new byte[153];Convert.FromHexString("0300FFFFFFFF").CopyTo(empty,0);Check.Bytes(empty,LocalPlayerTradePackets.OfferRemoved(3));
        var gold=new byte[153];Convert.FromHexString("00000000000078563412").CopyTo(gold,0);Check.Bytes(gold,LocalPlayerTradePackets.GoldOffer(0x12345678));
        return Task.CompletedTask;
    }

    private static Task ClosingVectors()
    {
        Check.Bytes(Convert.FromHexString("020003000041000400004200"),LocalPlayerTradePackets.Cancel([new(3,0,65),new(4,0,66)]));
        Check.Bytes(Convert.FromHexString("02000300410004004200"),LocalPlayerTradePackets.Complete([new(3,65),new(4,66)]));
        Check.Bytes([0,0],LocalPlayerTradePackets.Cancel([]));Check.Bytes([0,0],LocalPlayerTradePackets.Complete([]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.Cancel([new(3,0,65),new(3,0,66)]));
        Check.Throws<ProtocolException>(()=>LocalPlayerTradePackets.Complete([new(3,65),new(3,66)]));return Task.CompletedTask;
    }

    private static Task StateNotices()
    {
        Check.Bytes(Convert.FromHexString("341205"),LocalPlayerTradePackets.StateNotice(0x1234,5));
        Check.Equal((ushort)642,LocalPlayerTradePackets.RegistrationFinishedOpcode);
        Check.Bytes([],LocalPlayerTradePackets.RegistrationFinished());Check.Bytes([1],LocalPlayerTradePackets.StateAccepted());
        Check.Bytes(Convert.FromHexString("003412"),LocalPlayerTradePackets.StateRejected(0x1234));return Task.CompletedTask;
    }

    private static Task MoveVector()
    {
        byte[] body=Convert.FromHexString("00410040302010050000000403000000000000000000341200000102");
        Check.Equal(28,body.Length);var move=LocalAssetsPackets.ReadMove(body);
        Check.Equal((byte)0,move.SourceList);Check.Equal((ushort)65,move.SourceSlot);Check.Equal(0x10203040u,move.SourceInstance);
        Check.Equal(5u,move.Count);Check.Equal((byte)4,move.DestinationList);Check.Equal((ushort)3,move.DestinationSlot);
        Check.Equal(0x1234u,move.ActorIndex);Check.Equal((byte)1,move.State0);Check.Equal((byte)2,move.State1);
        Check.Bytes(Convert.FromHexString("0100410005000000040300"),LocalAssetsPackets.MoveAccepted(0,65,5,4,3));
        Check.Bytes(Convert.FromHexString("000400000400000000"),LocalAssetsPackets.MoveRejected(0,4));
        return Task.CompletedTask;
    }
}
