using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalEvildomWarRewardCatalog(ILocalEvildomWarCatalog wars,LocalCommerceCatalog commerce) : ILocalEvildomWarRewardCatalog
{
    private readonly object _gate=new();
    private ImmutableDictionary<ushort,LocalEvildomWarRewardTable>? _tables;
    public int Prepare()
    {
        lock(_gate)
        {
            if(_tables is not null)return _tables.Count;
            var roots=wars.Rules.RewardGroups.SelectMany(group=>group.Items).Where(row=>row.Length==5&&row[2]>0&&row[4]>0)
                .Select(row=>checked((uint)row[2])).Distinct().ToArray();
            var gifts=commerce.PrepareSystemRewardDependencies(roots);
            var tables=ImmutableDictionary.CreateBuilder<ushort,LocalEvildomWarRewardTable>();
            foreach(var mode in wars.Modes)
            {
                var rows=ImmutableArray.CreateBuilder<LocalEvildomWarRewardRow>();
                foreach(int groupId in mode.RewardGroupIds)
                {
                    var group=mode.Rules.RewardGroups.SingleOrDefault(group=>group.Id==groupId)
                        ??throw new InvalidDataException("Evildom mode reward group is missing");
                    for(int index=0;index<group.Items.Length;index++)
                    {
                        var raw=group.Items[index];
                        if(raw.Length!=5||raw[0] is <0 or >3||raw[1] is not (0 or 1)||raw[3]<0||raw[4]<0
                            ||raw[2]<=0&&(raw[2]!=-1||raw[3]!=0||raw[1]!=0))throw new InvalidDataException("Evildom reward source row has unsupported fields");
                        bool expand=raw[1]==1;LocalGiftBoxReward? direct=null;LocalGiftBoxDefinition? box=null;
                        if(raw[2]>0&&raw[4]>0)
                        {
                            uint item=checked((uint)raw[2]);
                            if(expand)box=gifts.Get(item)??throw new InvalidDataException("Evildom expanded reward is unavailable: "+item+" "+gifts.UnavailableReasons.GetValueOrDefault(item));
                            else
                            {
                                var template=gifts.Templates.GetValueOrDefault(item);var special=gifts.GetSpecialProduct(item);
                                if(template is null&&special is null)throw new InvalidDataException("Evildom original reward template is unavailable: "+item);
                                direct=new(item,1,template){SpecialProduct=special};
                            }
                        }
                        rows.Add(new(groupId,index,checked((byte)raw[0]),expand,raw[2],checked((uint)raw[3]),checked((ulong)raw[4]),direct){Container=box});
                    }
                }
                tables.Add(mode.Mode,new(mode.Mode,mode.SourceHash,rows.ToImmutable()));
            }
            _tables=tables.ToImmutable();return _tables.Count;
        }
    }
    public LocalEvildomWarRewardTable Prepare(LocalEvildomWarModeDefinition mode,LocalCharacter character,DateTimeOffset now)
    {
        _=character;_=now;
        lock(_gate)
        {
            if(_tables is null)throw new InvalidOperationException("Evildom reward dependencies must be prepared before accepting players");
            if(!_tables.TryGetValue(mode.Mode,out var table)||table.ResourceHash!=mode.SourceHash)
                throw new InvalidDataException("Evildom reward catalog differs from the frozen mode");
            return table;
        }
    }
}
