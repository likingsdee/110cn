using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalAlchemistPotionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Alchemist built-in attributes and resource effects freeze native amounts, groups and maintenance",Definitions);
        yield return("Alchemist attribute potion atomically spends one unit and starts cooldown without changing durable base stats",Consumption);
        yield return("Alchemist Sacred Blessing commits one paired revival at one-third HP and MP and preserves marked cooldowns",Blessing);
    }

    private const uint Life=2600000;
    private const uint Mars=2600656;
    private const uint Armor=2600022;
    private const uint Mental=2600021;
    private const uint Physical=2600555;
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Template(uint item,byte level)=>new(item,LocalItemKind.Stackable,65,120,
        ushort.MaxValue,1000,0,level,ushort.MaxValue,Hash);
    private static string Text(uint cd,byte level,string fields)=>$"""
        [usable job]
        ~[all]~
        [/usable job]
        [attach type]
        ~[free]~
        [minimum level]
        {level}
        [stackable type]
        ~[waste]~ 0
        [expert type]
        ~[alchemist]~
        [cool time]
        {cd}
        {fields}
        """.Replace('~',(char)96);
    private const string BuiltInFields="""
        [appendage group]
        1
        [effect maintenance]
        1 1 1 0
        [stat change duration]
        1800000 ~myself~
        """;
    private static Task Definitions()
    {
        var life=LocalPvfPotionCatalog.Parse(Template(Life,36),Text(10000,36,BuiltInFields));
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.HpMaximum,400,1800000,1,7),life.AlchemistEffect);
        Check.Equal(null,life.CooldownGroup);
        var highLife=LocalPvfPotionCatalog.Parse(Template(2600557,80),Text(10000,80,BuiltInFields));
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.HpMaximum,1850,1800000,1,7),highLife.AlchemistEffect);
        var highMana=LocalPvfPotionCatalog.Parse(Template(2600558,80),Text(10000,80,BuiltInFields.Replace("\r","").Replace("\n1\n","\n2\n")));
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.MpMaximum,1465,1800000,2,7),highMana.AlchemistEffect);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(Life,36),
            Text(10000,36,BuiltInFields.Replace("1 1 1 0","1 1 1 1"))));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(Life,36),Text(10000,36,BuiltInFields+"\n[active status recovery]\n~any~ 70 ~myself~")));
        const string physical="""
            [appendage group]
            3
            [effect maintenance]
            1 1 1 0
            [stat change]
            ~+~ 150 ~physical attack~
            [/stat change]
            [stat change duration]
            1800000 ~myself~
            """;
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.Strength,150,1800000,3,7),
            LocalPvfPotionCatalog.Parse(Template(Physical,70),Text(10000,70,physical)).AlchemistEffect);
        const string mars="""
            [cooltime group]
            14
            [appendage group]
            6
            [effect maintenance]
            0 0 0 0
            [stat change]
            ~%~ 12 ~physical attack bonus~
            ~%~ 12 ~magical attack bonus~
            [/stat change]
            [use effect explain]
            0
            [stat change duration]
            60000 ~myself~
            """;
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.AttackBonusPercent,12,60000,6,0),
            LocalPvfPotionCatalog.Parse(Template(Mars,1),Text(60000,1,mars)).AlchemistEffect);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(Mars,1),Text(60000,1,mars.Replace("~%~","~+~"))));
        const string armor="""
            [cooltime group]
            15
            [buff]
            ~superarmor~ 30000 ~myself~ 5
            """;
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.SuperArmor,5,30000,0,0),
            LocalPvfPotionCatalog.Parse(Template(Armor,1),Text(60000,1,armor)).AlchemistEffect);
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.SkillCooldownPercent,-20,600000,0,0),
            LocalPvfPotionCatalog.Parse(Template(Mental,1),Text(600000,1,"[cooltime group]\n13")).AlchemistEffect);
        const string fortune="""
            [int data]
            50 0 30 25 100
            [/int data]
            """;
        Check.Equal(LocalAlchemistPotionKind.FateCoin,
            LocalPvfPotionCatalog.Parse(Template(2600011,1),Text(10000,1,fortune)).AlchemistEffect!.Kind);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(2600011,1),Text(10000,1,fortune.Replace("30 25","30 30"))));
        const string divine="""
            [cooltime group]
            88
            [cooltime maintenance]
            1 1 1
            [item category]
            ~disible limit dungeon~
            [/item category]
            """;
        Check.Equal(new LocalAlchemistPotionEffect(LocalAlchemistPotionKind.DivineProtection,0,3000,0,0),
            LocalPvfPotionCatalog.Parse(Template(2600027,1),Text(600000,1,divine)).AlchemistEffect);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(2600027,1),Text(600000,1,divine.Replace("1 1 1","1 0 1"))));
        return Task.CompletedTask;
    }

    private static async Task Blessing()
    {
        const long now=1800000000000L;
        const uint itemId=2600020;
        var item=Template(itemId,1);
        var definition=LocalPvfPotionCatalog.Parse(item,Text(1200000,1,"[cooltime group]\n354\n[cooltime maintenance]\n1 1 1"));
        var health=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",1000).Add("mp_max",998));
        var character=new LocalCharacter(9,0,"Blessed",0,80,0,1,health,39,0,0,0,0,0,Hash)
        {
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Progression=LocalProgressionState.Empty with {Hp=400,Mp=300},
                PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("group:88",now+9000).Add("group:13",now+9000)}
        };
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var source=new LocalItemAsset(Guid.NewGuid(),item,1,0,71,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Coin=2,Items=[source]};
        var room=new LocalDungeonRoom(1,1,900,[]);
        var dungeon=new LocalDungeonDefinition(211,1,0,1,1,room);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),Room=room};
        var consumed=LocalPotionRules.Plan(account,before,new(1,source.Slot,0,1,itemId),definition,now);
        Check.True(consumed.Assets.Items.IsEmpty);
        Check.Equal(now+1200000,consumed.Character.Gameplay.PotionCooldowns["group:354"]);
        Check.Equal(run.RunId,LocalAlchemistPotionRules.ActivateBlessing(account,character,run,now,1200000).Gameplay.AlchemistBlessing!.Run);
        var applied=LocalAssetsRules.ProposedGameplayAccount(account,before,consumed.Character,consumed.Assets);
        var assets=consumed.Assets with {Revision=applied.Selected!.Revision};
        Check.True(!LocalAlchemistPotionRules.TryBlessedRevival(applied,run,now+1200000,out _));
        Check.True(!LocalAlchemistPotionRules.TryBlessedRevival(applied,run with {SharedPartyGeneration=Guid.NewGuid()},now+1,out _));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,before,new(1,source.Slot,0,1,itemId),
            definition,now,run with {SharedPartyGeneration=Guid.NewGuid()}));
        var executor=new LocalRevivalExecutor(new Preparation(),new FoundationExecutor(),calendar:new Clock(now+1));
        var leave=await executor.ExecuteAsync(new LocalDungeonReturnCommand(),Context(applied,assets,run),CancellationToken.None);
        using var leaveWrite=leave.Prepared!;
        var left=(LocalRevivalOutcome)leaveWrite.Success.Outcome!;
        Check.Equal(LocalRevivalStatus.Returned,left.Result);
        Check.True(left.Account.Selected!.Gameplay.AlchemistBlessing is null);
        Check.True(left.Account.Selected.Gameplay.PotionCooldowns.Keys.ToHashSet().SetEquals(["group:88","group:13","group:354"]));
        var report=new LocalPlayerDeathCommand(17,21,character.Id);
        var effect=await executor.ExecuteAsync(report,Context(applied,assets,run),CancellationToken.None);
        using var write=effect.Prepared!;
        var revived=(LocalRevivalOutcome)write.Success.Outcome!;
        Check.Equal(LocalRevivalStatus.Revived,revived.Result);
        Check.True(revived.BlessedRevival);
        Check.Equal(333U,revived.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(332U,revived.Account.Selected.Gameplay.Progression.Mp);
        Check.Equal(2L,revived.Assets!.Coin);
        Check.True(revived.Run.Death is null&&revived.Run.LastRevived);
        Check.True(revived.Account.Selected.Gameplay.AlchemistBlessing is null);
        Check.True(revived.Account.Selected.Gameplay.PotionCooldowns.Keys.ToHashSet().SetEquals(["group:88","group:354"]));
        Check.Equal("sacred-blessing;coin:0;hp/mp:one-third",revived.Assets.Receipts.Single().Value.Result);
        Check.Bytes([0x34,0x12,0x02,0x00],LocalRevivalPackets.BlessingRevived(0x1234));
        var repeat=await executor.ExecuteAsync(new LocalCoinRevivalCommand(character.Id),
            Context(revived.Account,revived.Assets,revived.Run),CancellationToken.None);
        Check.Equal(LocalRevivalStatus.Replay,((LocalRevivalOutcome)repeat.Outcome!).Result);
        var later=await executor.ExecuteAsync(report,Context(revived.Account,revived.Assets,revived.Run),CancellationToken.None);
        using var laterWrite=later.Prepared!;
        Check.Equal(LocalRevivalStatus.Dead,((LocalRevivalOutcome)laterWrite.Success.Outcome!).Result);

        static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
            =>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
    }

    private sealed class Clock(long at):TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeMilliseconds(at);
    }
    private sealed class Preparation:ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var committed=LocalReceiptChanges.MapNewReceipts(before,next with {Revision=before.Revision+1},receipt=>receipt with {Revision=before.Revision+1});
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(LocalAssetsRules.ProposedGameplayAccount(account,before,character,committed),committed));
        }
        private sealed record Write(LocalAccountSnapshot ProposedAccount,LocalAssetsSnapshot ProposedAssets):IPreparedLocalAssetsWrite
        {
            public void Commit(){}
            public void Dispose(){}
        }
    }

    private static Task Consumption()
    {
        const long now=1800000000000L;
        var resource=Template(Life,36);
        var definition=LocalPvfPotionCatalog.Parse(resource,Text(10000,36,BuiltInFields));
        var item=new LocalItemAsset(Guid.NewGuid(),resource,2,0,68,new(0,0),new byte[119].ToImmutableArray(),[]);
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",1000).Add("mp_max",1000));
        var character=new LocalCharacter(1,0,"Alchemist",0,80,0,0,stats,39,0,0,0,0,0,Hash)
            {Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=300,Mp=200}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]) {Items=[item]};
        var request=new LocalPotionUseCommand(1,item.Slot,0,1,Life);
        var changed=LocalPotionRules.Plan(account,before,request,definition,now);
        Check.True(character.Stats.HasSameValues(changed.Character.Stats));
        Check.Equal(character.Gameplay.Progression,changed.Character.Gameplay.Progression);
        Check.Equal(now+10000,changed.Character.Gameplay.PotionCooldowns[$"item:{Life}"]);
        Check.Equal(1U,changed.Assets.Items.Single().Count);
        Check.Equal(item.InstanceId,changed.Assets.Items.Single().InstanceId);
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,before,request,
            definition with {AlchemistEffect=definition.AlchemistEffect! with {RawAmount=401}},now));
        return Task.CompletedTask;
    }
}
