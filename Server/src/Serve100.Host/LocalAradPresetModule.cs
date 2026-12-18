using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalAradPresetPackets
{
    public static byte[] Abilities(LocalAradAccountState state,int level)
        =>LocalAdventurePackets.AradAbilities(LocalAradPresetRules.Remaining(state,level),state.AbilityRanks);

    public static byte[] Presets(LocalAradAccountState state)
    {
        uint count=state.Presets.Count==0?0:checked(state.Presets.Keys.Max()+1);
        if(count>10)throw new InvalidDataException("Saved Arad preset slot exceeds the native range");
        var rows=new LocalAradWirePreset[count];
        for(uint slot=0;slot<count;slot++)
        {
            var preset=state.Presets.GetValueOrDefault(slot,LocalAradPreset.Empty);
            rows[slot]=new(preset.Name,preset.Members.Select(m=>new LocalAradWireMember(m.Server,m.Character,m.Mercenary)).ToArray());
        }
        return LocalAdventurePackets.AradPresets(rows);
    }
}

internal static class LocalAradPresetModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(ILocalAradRosterProvider roster)
    {
        var handler=new Handler(roster);
        foreach(ushort op in new[]{LocalAdventurePackets.AradAbility,LocalAdventurePackets.AradEditPreset,LocalAdventurePackets.AradRenamePreset})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
    }

    private sealed class Handler(ILocalAradRosterProvider roster):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool isNew=context.NativeRequestIsNew??true;
            LocalAradPresetCommand command;
            switch(packet.Opcode)
            {
                case LocalAdventurePackets.AradAbility:
                    var (index,rank)=LocalAdventurePackets.ReadAradAbility(packet.Body);
                    command=new LocalAradAbilityCommand(index,rank,isNew);
                    break;
                case LocalAdventurePackets.AradEditPreset:
                    var (slot,members)=LocalAdventurePackets.ReadAradPreset(packet.Body);
                    var owner=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    command=new LocalAradEditPresetCommand(slot,members.Select(m=>new LocalAradMember(m.Server,m.Character,m.Mercenary)).ToImmutableArray(),
                        owner?.Selected==null?null:roster.Freeze(owner),isNew);
                    break;
                default:
                    var (renameSlot,name)=LocalAdventurePackets.ReadAradPresetName(packet.Body);
                    command=new LocalAradRenamePresetCommand(renameSlot,name,isNew);
                    break;
            }
            var effect=await context.Session.SubmitAsync(command,token);
            var result=(LocalAradPresetOutcome)effect.Outcome!;
            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                kind,op,packet.Sequence,body),token);
            if(result.Error!=0)await Send(1,packet.Opcode,LocalAdventurePackets.Rejected(result.Error));
            else
            {
                var adventure=result.Account.Adventure;
                if(command is LocalAradAbilityCommand ability)
                {
                    await Send(0,LocalAdventurePackets.AradAbilitiesNotice,LocalAradPresetPackets.Abilities(adventure.Arad,adventure.Level));
                    await Send(1,packet.Opcode,new PacketWriter().U8(1).U32(ability.Index).Bytes());
                }
                else
                {
                    await Send(0,LocalAdventurePackets.AradPresetsNotice,LocalAradPresetPackets.Presets(adventure.Arad));
                    await Send(1,packet.Opcode,[1]);
                }
            }
            return new("LocalAradPreset",result.Status);
        }
    }
}
