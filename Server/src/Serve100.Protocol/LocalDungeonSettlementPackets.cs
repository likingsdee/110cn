using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Protocol;

// The legacy type name covers native117 object reports, not just bosses.
public sealed record LocalDungeonBossConfirmation(ushort Actor,ushort ReportedOwnerKey,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonPlayResult(byte RankPoint,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonSettlementExit(byte Action,byte Option,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonCardSelection(byte Member,bool Automatic,ImmutableArray<byte> CompleteBody)
{public bool Paid { get; init; }}
public sealed record LocalDungeonCardRewardView(uint TemplateId,uint Quantity);
public sealed record LocalDungeonNamedExperienceView(uint Code,uint Experience);

/// <summary>Matching100 settlement grammar from fd59e68 and the pinned native
/// 33D3250/3383D92 consumers. Opaque request fields remain in the durable receipt.</summary>
public static class LocalDungeonSettlementPackets
{
    public static LocalDungeonBossConfirmation ReadBossConfirmation(ReadOnlySpan<byte> body)
    {
        if(body.Length!=39 || BinaryPrimitives.ReadUInt32LittleEndian(body[4..])!=0 || body[12]!=0)
            throw new ProtocolException("Object confirmation requires39 bytes and the confirmed zero fields");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),BinaryPrimitives.ReadUInt16LittleEndian(body),body.ToArray().ToImmutableArray());
    }
    public static LocalDungeonPlayResult ReadPlayResult(ReadOnlySpan<byte> body)
    {
        bool compact=body.Length>=42 && (body.Length-42)%7==0;
        bool optional=body.Length>=46 && (body.Length-46)%7==0;
        if(body.Length>46+7*byte.MaxValue || !compact&&!optional)
            throw new ProtocolException("Play result requires42+7*n or46+7*n native bytes");
        return new(body[10],body.ToArray().ToImmutableArray());
    }
    public static void ReadEmpty(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Settlement card view request must be empty");}
    public static LocalDungeonCardSelection ReadCard(ReadOnlySpan<byte> body)=>ReadMemberCard(body,0);
    public static LocalDungeonCardSelection ReadMemberCard(ReadOnlySpan<byte> body,byte member)
    {
        // 18B176F free sender writes selector0, local party index0;
        // 3383EA0 automatic path writes just local party index0.
        if(member>=8||!(body.Length==1&&body[0]==member || body.Length==2&&body[0]<=1&&body[1]==member))
            throw new ProtocolException("Card selection requires the local member and native free/paid selector");
        // The second byte is the local member, not the visual card position.
        // The native client retains the clicked position and remaps the reply.
        return new(member,body.Length==1,body.ToArray().ToImmutableArray()){Paid=body.Length==2&&body[0]==1};
    }
    public static LocalDungeonSettlementExit ReadExit(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (2 or 3) || body[0] is not (1 or 2) || body[1]>3
            || body[0]==2 && (body.Length!=3 || body[2]!=1))
            throw new ProtocolException("Settlement choice requires action1/2 and native option0..3");
        return new(body[0],body[1],body.ToArray().ToImmutableArray());
    }
    public static byte[] BossConfirmed(ushort actor)=>new PacketWriter(4).U8(1).U8(1).U16(actor).Bytes();
    // Native033D17A0 consumes the actor but returns before scene-clear handling
    // when the second flag is0. This acknowledgement supplies no death fact.
    public static byte[] ObjectConfirmed(ushort actor)=>new PacketWriter(4).U8(1).U8(0).U16(actor).Bytes();
    public static byte[] ConfirmationRejected()=>[0,0];
    public static byte[] Entry()=>[0];
    public static byte[] PlayResult(ushort character,uint elapsedMilliseconds,byte rankPoint)
        =>new PacketWriter(16).U8(0).U32(elapsedMilliseconds).U8(0).U8(rankPoint).U8(1).U8(1)
            .U16(character).U32(elapsedMilliseconds).U8(0).Bytes();
    public static byte[] CharacterState(byte level,ulong experience,ushort sp,ushort tp,uint masteryLevel=0,ulong masteryExperience=0)
        =>LocalDungeonPackets.Loaded(level,experience,sp,tp,masteryLevel,masteryExperience);
    public static byte[] ClearReward(uint normal,uint champion,uint superChampion,uint boss,uint freeGold=0,uint paidCost=0,
        IReadOnlyList<LocalDungeonCardRewardView>? freeItems=null,uint clearExperience=0,uint rankExperience=0,
        IReadOnlyList<LocalDungeonNamedExperienceView>? namedExperience=null,byte member=0)
        =>ClearReward(true,normal,champion,superChampion,boss,freeGold,paidCost,freeItems,clearExperience,rankExperience,namedExperience,member);
    // Native result progression still consumes N35 when the dungeon disables
    // reward cards. Empty member groups advance directly to the exit choices.
    public static byte[] ClearResultWithoutCards()=>ClearReward(false,0,0,0,0);
    private static byte[] ClearReward(bool includeFreeCard,uint normal,uint champion,uint superChampion,uint boss,uint freeGold=0,uint paidCost=0,
        IReadOnlyList<LocalDungeonCardRewardView>? freeItems=null,uint clearExperience=0,uint rankExperience=0,
        IReadOnlyList<LocalDungeonNamedExperienceView>? namedExperience=null,byte member=0)
    {
        freeItems??=[];
        namedExperience??=[];
        if(member>=8)throw new ProtocolException("Result member exceeds the native eight-member groups");
        if(namedExperience.Count>256||namedExperience.Any(r=>r is null||r.Code==0||r.Experience==0)
            ||namedExperience.Select(r=>r.Code).Distinct().Count()!=namedExperience.Count)
            throw new ProtocolException("Named experience requires unique bounded monster rows");
        if(freeItems.Count>126||freeItems.Any(row=>row is null||row.TemplateId is 0 or uint.MaxValue||row.Quantity==0))
            throw new ProtocolException("Free special card requires bounded ordinary item quantities");
        // A zero-length member group is absent, not an empty selectable card:
        // native033D3BDF counts only nonempty groups for04D402B0's completion
        // guard. Preserve the local member with the native item0/gold0 tuple
        // when its frozen reward is empty. This is UI data, never an asset grant.
        // Native04D3ABF0/04D3AE07 renders item icons from vector index1;
        // index0 is reserved for gold even when its amount is zero.
        bool goldRow=includeFreeCard&&(freeGold!=0||freeItems.Count==0);
        int ownCount=includeFreeCard?(goldRow?1:0)+freeItems.Count:0;
        // This native U32 is a display total; durable cumulative EXP is U64.
        uint monsterTotal=(uint)Math.Min(uint.MaxValue,(ulong)normal+champion+superChampion+boss);
        // Native033D34E4..033D35A2: base clear EXP followed by rank bonus.
        // Both components come from the single committed settlement award.
        var w=new PacketWriter(261+8*ownCount+8*namedExperience.Count).U32(clearExperience).U32(rankExperience).U32(0).U32(0).U8(0);
        for(int i=0;i<22;i++)w.U32(0);
        w.U8(0).U8(0);
        for(int i=0;i<8;i++)w.U32(0);
        w.U32(1).U32(champion).U32(superChampion).U32(boss).U32((uint)namedExperience.Count);
        foreach(var row in namedExperience)w.U32(row.Code).U32(row.Experience);
        // Groups belong to members. Item0 is the native gold reward tuple.
        // A real group is needed for the client to enter its card-choice stage.
        for(int i=0;i<8;i++)
        {
            w.U8(i==member?(byte)ownCount:(byte)0);
            if(i==member&&includeFreeCard)
            {
                if(goldRow)w.U32(0).U32(freeGold);
                foreach(var item in freeItems)w.U32(item.TemplateId).U32(item.Quantity);
            }
        }
        // Native033D3CEA reads the cost after the member rewards. The following
        // two sets of eight empty kind1/2 groups remain part of the native tail.
        w.U32(paidCost).Raw(new byte[16]);
        w.U32(0).U32(0).U8(1).U8(0).U32(monsterTotal).U32(0).U32(0).U32(0);
        w.Raw(new byte[8]).Raw(new byte[40]);
        return w.Bytes();
    }
    public static byte[] Scroll()=>[1];
    public const ushort RechallengeNotification=261;
    // Native EPLP_RECHALLENGE consumes one state byte, then refreshes the
    // existing result-window buttons. State9 retains the dungeon's option map.
    public static byte[] Rechallenge(bool allowed,bool fatigueUnavailable=false)
        =>[allowed?(byte)9:fatigueUnavailable?(byte)1:(byte)5];
    public static byte[] CardLayout(ushort remainingFatigue,byte member=0)
    {
        if(member>=8)throw new ProtocolException("Card layout member exceeds the native eight-member groups");
        var w=new PacketWriter(17).U8(1);
        for(int i=0;i<8;i++)w.U16(i==member?remainingFatigue:ushort.MaxValue);
        return w.Bytes();
    }
    public static byte[] FreeCard(bool paidRevealed=false,byte member=0)=>CardOwners(true,paidRevealed,member);
    public const ushort SurpriseCardNotification=301;
    public static byte[] SurpriseCard()=>[];
    public static byte[] EmptyPaidCard(bool freeRevealed=false,byte member=0)=>CardOwners(freeRevealed,true,member);
    public static byte[] PaidCardRejected(bool freeRevealed=false,byte member=0)
    {
        // Native status0/error0 still takes the failure path. ACK71 nevertheless
        // reads every group; FF paid owners never acknowledge an unpaid reward.
        if(member>=8)throw new ProtocolException("Rejected card member exceeds the native eight-member groups");
        var w=new PacketWriter(35).U8(0).U16(0);
        for(int i=0;i<8;i++)w.U8(i==member&&freeRevealed?member:(byte)255)
            .U8(255).U8(0).U8(0);
        return w.Bytes();
    }
    public static byte[] PaidCard(bool freeRevealed,IReadOnlyList<LocalDungeonCardRewardView> rewards)
    {
        ArgumentNullException.ThrowIfNull(rewards);
        // Native337D3F0/337D47E treats the count as a signed byte. Each ordinary
        // paid row has two U32 fields; template0 is gold and FFFFFFFF is special.
        if(rewards.Count>127 || rewards.Any(r=>r is null || r.TemplateId==uint.MaxValue || r.Quantity==0))
            throw new ProtocolException("Paid card requires at most127 ordinary rewards with positive amounts");
        // Equipment-only cards still need the native index0 gold placeholder.
        // This tuple is presentation only and must never create a grant.
        bool goldPlaceholder=rewards.Count!=0&&rewards[0].TemplateId!=0;
        int count=rewards.Count+(goldPlaceholder?1:0);
        if(count>127)throw new ProtocolException("Paid card items plus the native gold row exceed127 rows");
        var w=new PacketWriter(33+8*count).U8(1)
            .U8(freeRevealed?(byte)0:(byte)255).U8(0).U8((byte)count);
        if(goldPlaceholder)w.U32(0).U32(0);
        foreach(var reward in rewards)w.U32(reward.TemplateId).U32(reward.Quantity);
        w.U8(0);
        for(int i=1;i<8;i++)w.U8(255).U8(255).U8(0).U8(0);
        return w.Bytes();
    }
    private static byte[] CardOwners(bool freeRevealed,bool paidRevealed,byte member=0)
    {
        // Native337D380..337D4E3 consumes eight complete member groups.
        if(member>=8)throw new ProtocolException("Card owner exceeds the native eight-member groups");
        var w=new PacketWriter(33).U8(1);
        for(int i=0;i<8;i++)w.U8(i==member&&freeRevealed?member:(byte)255)
            .U8(i==member&&paidRevealed?member:(byte)255).U8(0).U8(0);
        return w.Bytes();
    }
    public static byte[] Exit(byte action,byte option)=>[1,action,option];
    // Native ACK72 still reads the selected option after the common error.
    public static byte[] ExitRejected(byte option,ushort error=0)=>new PacketWriter(4).U8(0).U16(error).U8(option).Bytes();
}
