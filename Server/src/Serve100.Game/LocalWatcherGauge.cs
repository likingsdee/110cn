using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalWatcherGaugeProof(string Hash,int Before,int Award,int After);

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int WatcherGauge {get;init;}
}

public static class LocalWatcherGaugeRules
{
    public const int Maximum=300000,Required=100000;
    public static int Read(LocalGameplayProfile profile)
        =>profile.WatcherGauge is >=0 and <=Maximum?profile.WatcherGauge
            :throw new InvalidDataException("Watcher gauge is outside its saved resource bounds");

    public static LocalCharacter Earn(LocalCharacter character,int amount)
    {
        if(amount<0)throw new InvalidDataException("Watcher gauge award is negative");
        int before=Read(character.Gameplay),after=(int)Math.Min(Maximum,(long)before+amount);
        return after==before?character:character with {Gameplay=character.Gameplay with {WatcherGauge=after}};
    }

    public static void ValidateDeath(LocalWatcherResources source,LocalDungeonMonster monster,LocalWatcherGaugeProof? proof,bool removal)
    {
        int award=!removal&&!monster.Dummy&&monster.BlocksRoom?source.GaugeAwards.GetValueOrDefault(monster.Code):0;
        if(award==0)
        {
            if(proof is not null)throw new InvalidDataException("Watcher non-earning death carries a gauge award");
            return;
        }
        if(proof is null||proof.Hash!=source.Hash||proof.Award!=award||proof.Before is <0 or >Maximum
            ||proof.After!=(int)Math.Min(Maximum,(long)proof.Before+award))
            throw new InvalidDataException("Watcher gauge death proof differs from its resource award");
    }
}
