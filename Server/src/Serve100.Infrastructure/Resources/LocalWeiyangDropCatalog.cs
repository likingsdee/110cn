using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Preserve all ordinary channels on the same prepared catalog. Only a frozen
// Weiyang admission selects the separate resource/generation owner.
public sealed class LocalWeiyangDropCatalog(ILocalDungeonDropCatalog inner,LocalWeiyangGroundRules rules,
    Func<int,int>? random=null,ILocalWeiyangStaticChestCatalog? staticChests=null):ILocalDungeonDropCatalog,ILocalDungeonObjectDropCatalog,
    ILocalDungeonCompletionRewardCatalog,ILocalDungeonApcDropCatalog,ILocalDungeonItemDropRestrictionCatalog
    ,ILocalWeiyangStaticChestDropCatalog
{
    private sealed class StableDraw(string source)
    {
        private uint _counter;
        public int Next(int bound)
        {
            if(bound<=0)throw new InvalidDataException("Weiyang ground random bound is invalid");
            ulong size=1UL<<32,limit=size-size%(uint)bound;
            while(true)
            {
                if(_counter>=1048576)throw new InvalidDataException("Weiyang ground random stream exceeded its bounded retry budget");
                string input=source+"\n"+(_counter++).ToString(CultureInfo.InvariantCulture);
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input)));
                if(value<limit)return (int)(value%(uint)bound);
            }
        }
    }
    private Func<int,int> ProductionRandom(LocalDungeonState run,ushort actor)
    {
        string source=string.Join('\n',"LocalWeiyangGroundRng/v1",run.RunId.ToString("N",CultureInfo.InvariantCulture),
            run.Seed.ToString(CultureInfo.InvariantCulture),actor.ToString(CultureInfo.InvariantCulture),rules.Hash);
        if(LocalOperationHopeAdmission.IsWeiyangPartyRun(run))
            source+="\nmember:"+run.CharacterId.ToString(CultureInfo.InvariantCulture);
        return new StableDraw(source).Next;
    }
    public string Hash=>Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(inner.Hash+"\n"+rules.Hash)));
    public ILocalDungeonLuckPolicy? LuckPolicy=>inner.LuckPolicy;
    public ILocalDungeonFirstHuntPolicy? FirstHuntPolicy=>inner.FirstHuntPolicy;
    private static bool NativeStatic(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        =>LocalWeiyangGroundRewards.GetDomain(run,run.Room??run.Definition!.Start,actor,monster).Role=="static";
    public bool SupportsStaticChest(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        =>staticChests is not null&&LocalWeiyangStaticChestRules.Qualification(run,run.Room??run.Definition!.Start,actor,monster) is not null
            &&staticChests.Get(run.Definition!.Id,run.Definition.MazeIndex) is not null;
    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(run.WeiyangEntry is null)return inner.Roll(run,actor,monster);
        if(!NativeStatic(run,actor,monster))return rules.Roll(run,actor,monster,random??ProductionRandom(run,actor));
        if(!SupportsStaticChest(run,actor,monster))return [];
        rules.ValidateRun(run);
        var projection=LocalWeiyangStaticChestRules.Project(run,actor,monster,staticChests!);
        return inner.Roll(projection.Shadow,actor,monster);
    }
    public LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character)
        =>Plan(run,actor,monster,character,null);
    public LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character,LocalDungeonFirstHuntProof? firstHunt)
    {
        if(run.WeiyangEntry is null)return inner.Plan(run,actor,monster,character,firstHunt);
        if(character.Id!=run.CharacterId)throw new InvalidDataException("Weiyang drop owner differs from its frozen run");
        if(NativeStatic(run,actor,monster))
        {
            if(!SupportsStaticChest(run,actor,monster))return new([]);
            if(firstHunt is not null)throw new InvalidDataException("Weiyang static fixture cannot inherit ordinary first-hunt qualification");
            rules.ValidateRun(run);
            var projection=LocalWeiyangStaticChestRules.Project(run,actor,monster,staticChests!);
            var selected=inner.Roll(projection.Shadow,actor,monster);
            return new(selected){WeiyangStaticChest=LocalWeiyangStaticChestRules.Freeze(run,actor,projection,inner.Hash,selected)};
        }
        if(character.Id!=run.CharacterId||firstHunt is not null)throw new InvalidDataException("Weiyang drop owner or ordinary first-hunt channel differs");
        return new(Roll(run,actor,monster));
    }
    public bool RestrictsItems(LocalDungeonMonster monster)=>(inner as ILocalDungeonItemDropRestrictionCatalog)?.RestrictsItems(monster)==true;
    public bool SupportsApcIndependent(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.WeiyangEntry is null&&(inner as ILocalDungeonApcDropCatalog)?.SupportsApcIndependent(run,monster)==true;
    string ILocalDungeonObjectDropCatalog.Hash=>(inner as ILocalDungeonObjectDropCatalog)?.Hash??inner.Hash;
    public bool SupportsObject(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>run.WeiyangEntry is null&&(inner as ILocalDungeonObjectDropCatalog)?.SupportsObject(run,room,code)==true;
    public ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>run.WeiyangEntry is null&&inner is ILocalDungeonObjectDropCatalog objects?objects.RollObject(run,room,code):[];
    string ILocalDungeonCompletionRewardCatalog.Hash=>(inner as ILocalDungeonCompletionRewardCatalog)?.Hash??inner.Hash;
    public LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint weight)
        =>run.WeiyangEntry is null?(inner as ILocalDungeonCompletionRewardCatalog)?.Plan(run,weight):null;
}
