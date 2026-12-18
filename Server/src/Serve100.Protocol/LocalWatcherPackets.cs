namespace Serve100.Protocol;

public sealed record LocalWatcherGaugeWire(ushort Actor,int Gauge);
public sealed record LocalWatcherInvaderWire(uint Template,uint ActorIndex,int Kind,ushort OpaqueTail=0);

public static class LocalWatcherPackets
{
    // 100-cap Watcher opcodes: N2086/N2087/N2088.
    // 110CN shifted Watcher by +15 (N2086..N2088 were taken by DUNGEON_AND_LIFE):
    // N2101 (0x1240690, 4B), N2102 (0x1240750, U16+n*6B), N2103 (0x1240890, U8+n*14B) — byte-identical.
    public const ushort GaugeOpcode100=2086,SyncGaugeOpcode100=2087,InvadersOpcode100=2088;
    public const ushort GaugeOpcode110=2101,SyncGaugeOpcode110=2102,InvadersOpcode110=2103;
    public static ushort GaugeOpcode(bool client110)=>client110?GaugeOpcode110:GaugeOpcode100;
    public static ushort SyncGaugeOpcode(bool client110)=>client110?SyncGaugeOpcode110:SyncGaugeOpcode100;
    public static ushort InvadersOpcode(bool client110)=>client110?InvadersOpcode110:InvadersOpcode100;

    // VariousBuff: N473 upserts an absolute row, N474 removes only the listed IDs.
    private const uint PrionBuffId=1330,WisdomBuffId=1301;
    public static (ushort Opcode,byte[] Body) PrionBuff(byte remaining)=>VariousBuff(PrionBuffId,remaining);
    public static (ushort Opcode,byte[] Body) WisdomBuff(byte remaining)=>VariousBuff(WisdomBuffId,remaining);
    private static (ushort Opcode,byte[] Body) VariousBuff(uint id,byte remaining)
    {
        var row=new PacketWriter().U8(1).U32(id);
        return remaining==0 ? ((ushort)474,row.Bytes())
            : ((ushort)473,row.U32(remaining).U32(0).U32(0).Bytes());
    }
    // C1B N2086/002138A0 reads one signed32 value. The resource-specific
    // 0..300000 limit belongs to Game; the consumer does not clamp it.
    public static byte[] Gauge(int value)=>new PacketWriter(4).U32(unchecked((uint)value)).Bytes();

    // N2087/00213960 reads a signed16 count, then actor16/gauge32 pairs.
    public static byte[] SyncGauge(IReadOnlyList<LocalWatcherGaugeWire> actors)
    {
        if(actors.Count>short.MaxValue)throw new ProtocolException("Watcher gauge count exceeds signed16");
        var writer=new PacketWriter(checked(2+actors.Count*6)).U16((ushort)actors.Count);
        foreach(var actor in actors)writer.U16(actor.Actor).U32(unchecked((uint)actor.Gauge));
        return writer.Bytes();
    }

    // N2088/00213AA0 copies fourteen bytes per row.00213DB0 retains only
    // template/index/kind;00214680 obtains level and coordinates from PVF.
    // Keep the uninterpreted tail explicit rather than inventing coordinate fields.
    public static byte[] Invaders(IReadOnlyList<LocalWatcherInvaderWire> actors)
    {
        if(actors.Count>byte.MaxValue)throw new ProtocolException("Watcher intruder count exceeds one byte");
        var writer=new PacketWriter(checked(1+actors.Count*14)).U8((byte)actors.Count);
        foreach(var actor in actors)
            writer.U32(actor.Template).U32(actor.ActorIndex).U32(unchecked((uint)actor.Kind)).U16(actor.OpaqueTail);
        return writer.Bytes();
    }
}
