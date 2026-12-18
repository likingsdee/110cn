using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal static class LocalSirocoConverterCatalog
{
    private const uint DeviceId=490021300;
    internal const string TablePath="etc/epicitemconverter.etc";

    internal static (uint Device,ImmutableHashSet<uint> InputIds,ImmutableDictionary<ushort,ImmutableArray<uint>> Outcomes) Read(CommerceResourceTexts resources)
    {
        var device=new GiftResourceScript(resources.Text(resources.Resolve("stackable",DeviceId)));
        if(device.Section("stackable type")!="`[town and dungeon]` 0"||device.Section("action type")!="`[epic converter select type]` 2"
            ||device.Section("action usable place")!="`[village]` `[seria room]` `[dont use assult]`")
            throw new InvalidDataException("Siroco converter lacks its group-two town action");
        var groups=CommerceResourceTexts.Blocks(resources.Text(TablePath),"group")
            .Where(row=>row.TrimStart().StartsWith("2 ",StringComparison.Ordinal)||Regex.IsMatch(row,@"^\s*2\s*\n")).ToArray();
        if(groups.Length!=1)throw new InvalidDataException("Siroco converter requires one group two");
        var group=groups[0];
        if(!Regex.IsMatch(group,@"(?m)^\[select type\][ \t]*$")||
            !Regex.IsMatch(CommerceResourceTexts.Block(group,"comboBox String").Trim(),
                @"^\x60[^\x60]+\x60\s+1\s+\x60[^\x60]+\x60\s+2\s+\x60[^\x60]+\x60\s+3\s+\x60[^\x60]+\x60\s+4\s+\x60[^\x60]+\x60\s+5\s+\x60[^\x60]+\x60$"))
            throw new InvalidDataException("Siroco converter lacks the complete selectable set list");
        var inputs=ImmutableHashSet.CreateBuilder<uint>();
        var sets=ImmutableDictionary.CreateBuilder<ushort,ImmutableArray<uint>>();
        foreach(string row in CommerceResourceTexts.Blocks(group,"equipment"))
        {
            var fields=GiftResourceScript.Integers(row.Trim());
            if(fields.Length!=15||fields[0] is <1 or >5)
                throw new InvalidDataException("Invalid Siroco equipment set");
            var outputs=ImmutableArray.CreateBuilder<uint>();
            for(int i=1;i<fields.Length;i+=2)
            {
                uint id=fields[i],flag=fields[i+1];
                if(id==0||flag>1||!inputs.Add(id)||resources.TryResolve("equipment",id) is null)
                    throw new InvalidDataException("Invalid or repeated Siroco equipment");
                if(flag==1)outputs.Add(id);
            }
            if(outputs.Count!=3||!sets.TryAdd((ushort)fields[0],outputs.ToImmutable()))
                throw new InvalidDataException("Siroco set requires its three distinct canonical outputs");
        }
        if(sets.Count!=5)throw new InvalidDataException("Siroco converter requires all five selectable sets");
        return (DeviceId,inputs.ToImmutable(),sets.ToImmutable());
    }
}
