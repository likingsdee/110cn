using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAradPresetTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Arad preset wire keeps sparse rows, member order and bounded native name padding",Wire);
        yield return ("Arad ability assignment spends team levels and restores ranks and available points",Abilities);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Arad TCP preset edits preserve names and members and roll back and reload from MySQL",LocalEntryTests.AradPresetRoundTrip);
    }

    private static Task Wire()
    {
        byte[] row=new byte[73];row[0]=2;row[4]=0x58;row[25]=7;row[29]=1;row[41]=1;row[45]=38;
        var (slot,members)=LocalAdventurePackets.ReadAradPreset([..row,..new byte[7]]);
        Check.Equal(2u,slot);Check.Equal(new LocalAradWireMember(1,0,7),members[0]);Check.Equal(new LocalAradWireMember(1,38,0),members[1]);
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradPreset(row[..^1]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradPreset([..row,0]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradPreset([..row,..new byte[6],1]));
        var arad=new LocalAradAccountState();
        var saved=LocalAradPresetRules.SetPreset(arad,2,"甲",default,null);
        var units=members.Select(m=>new LocalAradMember(m.Server,m.Character,m.Mercenary)).ToImmutableArray();
        var roster=new LocalAradRoster([new(units[1],"",4,0,1,1,0,0,0,0)],[new(units[0],"",1,0,1,1,0,0,0,0)]);
        saved=LocalAradPresetRules.SetPreset(saved,2,null,units,roster);
        byte[] expected=new byte[4+3*73];expected[0]=3;expected[77]=1;row.CopyTo(expected,150);expected[154]=0xbc;expected[155]=0xd7;
        Check.Bytes(expected,LocalAradPresetPackets.Presets(saved));
        Check.True(ReferenceEquals(saved,LocalAradPresetRules.SetPreset(saved,2,null,units,roster)));
        Check.Throws<LocalAradRefusal>(()=>LocalAradPresetRules.SetPreset(saved,2,null,[units[1],units[1],default,default],roster));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.SetPreset(saved,10,"X",default,null));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.SetPreset(saved,1,"😀",default,null));
        Check.Equal((2u,"甲"),LocalAdventurePackets.ReadAradPresetName([2,0,0,0,2,0,0,0,0xbc,0xd7,0,0,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradPresetName([2,0,0,0,1,0,0,0,0xbc]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradPresetName([2,0,0,0,1,0,0,0,10]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradPresetName([2,0,0,0,0,0,0,0]));
        return Task.CompletedTask;
    }

    private static Task Abilities()
    {
        var state=LocalAradPresetRules.SetAbility(new(),42,1,40);
        state=LocalAradPresetRules.SetAbility(state,42,3,2);
        Check.Bytes([0,0,0,0,0,0,40,0,0,0,2,0],LocalAradPresetPackets.Abilities(state,42));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.SetAbility(state,42,3,3));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.SetAbility(state,42,1,41));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.SetAbility(state,42,4,1));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.SetAbility(state,42,5,0));
        Check.Throws<InvalidDataException>(()=>LocalAradPresetRules.Remaining(state,41));
        state=LocalAradPresetRules.SetAbility(state,42,1,37);
        Check.Equal(4u,LocalAradPresetRules.Remaining(state,43));
        Check.Bytes([42,0,0,0,0,0,0,0,0,0,0,0],LocalAradPresetPackets.Abilities(LocalAradPresetRules.SetAbility(state,42,4,0),42));
        Check.Equal((1u,40u),LocalAdventurePackets.ReadAradAbility([1,0,0,0,40,0,0,0,..new byte[8]]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadAradAbility([1,0,0,0,40,0,0,0,0]));
        return Task.CompletedTask;
    }
}

internal static partial class LocalEntryTests
{
    internal static async Task AradPresetRoundTrip()
    {
        string pvf=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(pvf,"Script.pvf"),Path.Combine(pvf,"Client100Profile.json"));
        var directory=LocalAdventureDirectoryCatalog.Read(resources);
        var roster=new LocalAradRosterProvider(resources,directory,LocalAradRuntimeResources.Read(resources),LocalAradEconomyResources.Read(resources));
        await using var db=await MySqlTestDatabase.CreateAsync();Guid id;ushort character;
        await using(var first=await Fixture.Create(db,adventure:directory))
        {
            id=first.DatabaseId;using var s=await Open(first);await List(s);await ReadExpected(s,0,1363,1);
            var name=NameBody("PresetTeam");
            await Send(s,1436,name,2);Check.Equal((byte)1,(await ReadExpected(s,1,1436,2)).Body[0]);
            await Send(s,1430,name,3);Check.Equal((byte)1,(await ReadExpected(s,1,1430,3)).Body[0]);
            character=await Create(s,"PresetHero",4);
            Sql(first.Database,"UPDATE local_account_adventure SET state_json=JSON_SET(CONVERT(state_json USING utf8mb4),'$.Level',8)");
            Sql(first.Database,"UPDATE local_entry_characters SET level=90,gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.GrowType',33)");
        }
        await using var current=await Fixture.Create(db,restartDatabaseId:id,adventure:directory,aradPresets:roster);
        using var socket=await Open(current);
        await List(socket);
        async Task<byte[]> Through(byte kind,ushort opcode,ushort sequence)
        {
            for(int i=0;i<64;i++){var packet=await Read(socket);if(packet.Class==kind&&packet.Opcode==opcode&&packet.Sequence==sequence)return packet.Body;}
            throw new InvalidDataException("Missing Arad TCP frame");
        }
        await Send(socket,4,[0,0],2);await Through(0,1378,2);
        await Send(socket,120,[],3);await Through(0,24,3);
        await Send(socket,120,[],4);await Through(0,1883,4);
        await Send(socket,1795,[2,0,0,0,6,0,0,0],5);
        Check.Bytes([2,0,0,0,0,0,0,0,6,0,0,0],(await ReadExpected(socket,0,1878,5)).Body);
        Check.Bytes([1,2,0,0,0],(await ReadExpected(socket,1,1795,5)).Body);
        await Send(socket,1795,[0,0,0,0,3,0,0,0],6);
        Check.Bytes([0,19,0],(await ReadExpected(socket,1,1795,6)).Body);
        byte[] rename=[1,0,0,0,2,0,0,0,0xbc,0xd7];
        await Send(socket,1799,rename,7);
        byte[] notice=new byte[150];notice[0]=2;notice[77]=1;notice[81]=0xbc;notice[82]=0xd7;
        Check.Bytes(notice,(await ReadExpected(socket,0,1879,7)).Body);Check.Bytes([1],(await ReadExpected(socket,1,1799,7)).Body);
        byte[] row=new byte[73];row[0]=1;row[4]=0x58;row[29]=1;BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(33),character);
        await Send(socket,1798,row,8);
        notice[106]=1;BinaryPrimitives.WriteUInt32LittleEndian(notice.AsSpan(110),character);
        Check.Bytes(notice,(await ReadExpected(socket,0,1879,8)).Body);Check.Bytes([1],(await ReadExpected(socket,1,1798,8)).Body);
        row[29]=2;await Send(socket,1798,row,9);Check.Bytes([0,18,0],(await ReadExpected(socket,1,1798,9)).Body);
        await Send(socket,1799,[1,0,0,0,1,0,0,0,65],10);notice[81]=65;notice[82]=0;
        Check.Bytes(notice,(await ReadExpected(socket,0,1879,10)).Body);Check.Bytes([1],(await ReadExpected(socket,1,1799,10)).Body);
        var session=current.GameSessions.Single();var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var guarded=new LocalAradPresetOutcome(account,session.Snapshot.Get<LocalAssetsSnapshot>(),3);
        Check.Equal("Rejected",guarded.Status);Check.True(guarded.StateChanges.IsEmpty);
        var executor=new LocalAradPresetExecutor(current.Store,new FoundationExecutor());
        var command=new LocalAradRenamePresetCommand(1,"回滚",true);var context=new CommandContext(session.Id,session.Snapshot);
        var repeated=await executor.ExecuteAsync(new LocalAradAbilityCommand(2,6,false),context,default);
        Check.True(repeated.Prepared==null);Check.Equal((ushort)0,((LocalAradPresetOutcome)repeated.Outcome!).Error);
        var abandoned=await executor.ExecuteAsync(command,context,default);
        using(var pending=abandoned.Prepared??throw new InvalidDataException("Arad change was not prepared")){}
        var stale=await executor.ExecuteAsync(command with {IsNew=false},context,default);
        Check.Equal((ushort)3,((LocalAradPresetOutcome)stale.Outcome!).Error);
        using var cold=await current.Store.PrepareLoginAsync(Guid.NewGuid(),account.Account,default);
        Check.Bytes(notice,LocalAradPresetPackets.Presets(cold.Proposed.Adventure.Arad));
        Check.Bytes([2,0,0,0,0,0,0,0,6,0,0,0],LocalAradPresetPackets.Abilities(cold.Proposed.Adventure.Arad,cold.Proposed.Adventure.Level));
    }
}
