using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// One last encoding per session. These are immutable packet bodies, never a
// delivery receipt. Every caller still frames and sends the entire ordered list.
internal sealed class LocalQuestProjectionCache
{
    private readonly record struct ManualKey(ushort Character,byte Level,byte Job,byte Grow,bool Initialized,bool Profession,bool UpperCoupon,
        ImmutableArray<LocalQuestDefinition> Directory,ImmutableArray<LocalQuestTicketQuestDefinition> Tickets);

    private ManualKey _manualKey;
    private (ushort Id,ushort? Answer)[] _manualActive=[];
    private ImmutableDictionary<ushort,byte>? _flags;
    private LocalActiveQuestWire[] _active=[];
    private ushort[] _available=[];
    private byte[]? _activeBody,_availableBody,_flagsBody;

    internal (ushort Opcode,byte[] Body)[] Build(LocalCharacter character,LocalAssetsSnapshot assets,ILocalQuestCatalog quests,bool inDungeon)
    {
        var profile=character.Gameplay;
        var state=profile.Quests;
        var active=state.Active.OrderBy(row=>row.Key).ToArray();
        var counts=active.Select(row=>new LocalActiveQuestWire(row.Key,LocalQuestsRules.Remaining(character,assets,
            quests.Get(row.Key)??throw new ProtocolException("Persisted quest definition is unavailable"),quests,inDungeon))).ToArray();
        var tickets=quests as ILocalQuestTicketCatalog;
        bool upper=character.Level>=100&&tickets is not null&&LocalQuestTicketRules.HasUsableUpperCoupon(assets);
        var key=new ManualKey(character.Id,character.Level,character.Job,profile.Progression.GrowType,profile.Initialized,profile.ExpertJob is not null,
            upper,quests.All,tickets?.TicketQuests??default);
        // N21 includes already-active quests. Ticket planning may also consult
        // their saved question answers. Objective progress affects N561 only.
        var manualActive=active.Select(row=>(row.Key,row.Value.Answer)).ToArray();
        lock(this)
        {
            bool sameFlags=ReferenceEquals(_flags,state.Cleared)||_flags is not null&&_flags.Count==state.Cleared.Count
                &&_flags.All(row=>state.Cleared.TryGetValue(row.Key,out byte value)&&value==row.Value);
            var flagsBody=sameFlags?_flagsBody!:LocalQuestsPackets.Cleared(state.Cleared);
            if(_activeBody is null||!counts.AsSpan().SequenceEqual(_active))
            {
                _activeBody=LocalQuestsPackets.Active(counts);
                _active=counts;
            }
            if(_availableBody is null||key!=_manualKey||!sameFlags||!manualActive.AsSpan().SequenceEqual(_manualActive))
            {
                var ordinary=quests.ManualCandidates.Where(q=>!state.Active.ContainsKey(q.Id)&&LocalQuestsRules.AcceptanceIssue(character,q,quests) is null)
                    .Select(q=>q.Id);
                var slots=tickets is null?[]:LocalQuestTicketRules.EquipmentSlotCandidates(character,tickets);
                var dpl=tickets is null?[]:LocalQuestTicketRules.DplCandidates(character,tickets,upper);
                var available=ordinary.Concat(state.Active.Keys).Concat(slots).Concat(dpl).Distinct().Order().ToArray();
                if(_availableBody is null||character.Level!=_manualKey.Level||!available.AsSpan().SequenceEqual(_available))
                    _availableBody=LocalQuestsPackets.Available(character.Level,available);
                _available=available;
                _manualKey=key;
                _manualActive=manualActive;
            }
            _flagsBody=flagsBody;
            _flags=state.Cleared;
            return [(561,_activeBody),(21,_availableBody),(356,flagsBody)];
        }
    }
}
