namespace Serve100.Protocol;

public readonly record struct LocalSkinApplyRequest(int Type,uint Skin,uint Additional=0);

public static class LocalDamageFontPackets
{
    public const ushort OwnedOpcode=1545,SelectedOpcode=1546,ApplyOpcode=1565;
    public const int PartyFrameType=0,SkillCutInType=1,DamageFontType=2,BuffDamageFontType=6;
    public const uint DefaultBuffDamageFont=99999999;
    public static byte[] Owned(IEnumerable<uint> skins)=>Owned(DamageFontType,skins.Prepend(1u));
    public static byte[] Owned(byte type,IEnumerable<uint> skins)
    {
        uint[] ids=skins.Distinct().Order().ToArray();
        if(ids.Length>4||ids.Any(id=>id==0||id>int.MaxValue))throw new ProtocolException("Damage-font list exceeds its native bounds");
        var writer=new PacketWriter(5+ids.Length*8).U8(type).U16((ushort)ids.Length);
        foreach(uint id in ids)writer.U32(id).U32(0);
        return writer.U16(0).Bytes();
    }
    public static byte[] Selected(uint skin)=>new PacketWriter(5).U8(2).U32(skin).Bytes();
    public static byte[] SelectedBuffFont(uint skin)=>new PacketWriter(5).U8(BuffDamageFontType).U32(skin).Bytes();
    // N1546 type0 reads the two frame IDs, type1 reads a counted cut-in list (02553397 / 0255328C).
    public static byte[] PartyFrames(uint main,uint request)=>new PacketWriter(9).U8(PartyFrameType).U32(main).U32(request).Bytes();
    public static byte[] CutIns(uint first,uint second)
    {
        var writer=new PacketWriter(11).U8(SkillCutInType).U16((ushort)(second==0?1:2)).U32(first);
        if(second!=0)writer.U32(second);return writer.Bytes();
    }
    public static LocalSkinApplyRequest ReadApply(ReadOnlySpan<byte> body)
    {
        if(body.Length!=44)throw new ProtocolException($"Skin selection length rejected; expected=44; actual={body.Length}");
        var reader=new PacketReader(body);int type=reader.I32();uint skin=reader.U32();
        bool supportedType=type is PartyFrameType or SkillCutInType or DamageFontType or BuffDamageFontType;
        int firstReserved=type is SkillCutInType or PartyFrameType?1:0;
        var tail=new uint[9];bool nonzeroTail=false;
        for(int i=0;i<tail.Length;i++){tail[i]=reader.U32();nonzeroTail|=i>=firstReserved&&tail[i]!=0;}reader.End();
        if(!supportedType||skin==0||skin>int.MaxValue||nonzeroTail)
        {
            var rejected=new List<string>();
            if(!supportedType)rejected.Add("type must be 0, 1, 2 or 6");
            if(skin==0)rejected.Add("skin must be positive");
            if(skin>int.MaxValue)rejected.Add("skin exceeds native signed width");
            for(int i=firstReserved;i<tail.Length;i++)if(tail[i]!=0)rejected.Add($"tail[{i}] must be 0");
            throw new ProtocolException($"Unsupported native skin selection; type={type}; skin={skin}; tail=[{string.Join(",",tail)}]; rejected=[{string.Join("; ",rejected)}]");
        }
        return new(type,skin,tail[0]);
    }
    public static byte[] Applied(LocalSkinApplyRequest request)=>new PacketWriter(45).U8(1).I32(request.Type).U32(request.Skin).U32(request.Additional).Raw(new byte[32]).Bytes();
    public static byte[] Rejected()=>[0,0,0];
}
