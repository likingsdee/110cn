using System.Globalization;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private static Task GoldReferencePolicy()
    {
        // These are policy vectors, not captured original-server probabilities.
        // Independent SHA input and explicit quantity sets distinguish chance
        // scaling, double application, continuous amounts and negative rounding.
        foreach(string path in new[]{"primary","etc/itemdropinfo_object.etc"})
        foreach(var vector in new (uint Basis,decimal Type,decimal Difficulty,uint Threshold)[]{
            (500,0,1,0),(500,0.5m,1,250),(500,4,1,2000),(500,4,1.5m,3000),(4000,4,1,10000)})
        {
            bool primary=path=="primary",objectSource=path.EndsWith("object.etc",StringComparison.Ordinal);
            string ground=NativeGoldGround.Replace("1 5 10000 0 0 0 0",$"1 5 {vector.Basis} 0 0 0 0",StringComparison.Ordinal)
                .Replace("[monster type drop bonusrate]\n1 2 3 4 ","[monster type drop bonusrate]\n"
                    +string.Join(' ',Enumerable.Repeat(vector.Type.ToString(CultureInfo.InvariantCulture),4))+" ",StringComparison.Ordinal)
                .Replace("[dungeon difficulty drop bonusrate]\n1 2 3 4 5 ","[dungeon difficulty drop bonusrate]\n"
                    +string.Join(' ',Enumerable.Repeat(vector.Difficulty.ToString(CultureInfo.InvariantCulture),5))+" ",StringComparison.Ordinal);
            var definition=Definition(type:3);var room=definition.Start with {PassiveObjectCodes=[500]};
            definition=definition with {Start=room,Rooms=[room]};
            var secondary=primary?null:LocalDungeonSecondaryDropSource.Parse([(path,
                ground.Replace("5 0 3","1 0 0 2 0 0 3 0 0 4 0 0 5 0 3",StringComparison.Ordinal),DefinitionHash)]);
            var catalog=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n5 203 1\n",
                primary?ground:NativeGoldGround.Replace("1 5 10000 0 0 0 0","1 5 0 0 0 0 0",StringComparison.Ordinal),
                [Candidate()],[definition],secondary:secondary);
            string hash=primary?catalog.Hash:secondary!.Sources.Single().Hash;
            var amounts=new HashSet<uint>();int hits=0;
            for(uint seed=0;seed<512;seed++)
            {
                var run=Run(definition,seed) with {RewardLevel=5};
                var oracle=run;
                if(objectSource)
                {
                    Check.True(catalog.SupportsObject(run,room,500));
                    oracle=run with {Definition=definition with {Start=room with {Monsters=[new(500,5,0,BlocksRoom:false)]}}};
                }
                ushort actor=objectSource?(ushort)500:(ushort)402;
                bool expected=ReferenceDraw(oracle,hash,0,10000,actor)<vector.Threshold;
                var result=objectSource?catalog.RollObject(run,room,500):catalog.Roll(run,402,room.Monsters[0]);
                Check.Equal(expected?1:0,result.Length);
                if(!expected)continue;
                hits++;int step=(int)ReferenceDraw(oracle,hash,1,3,actor);
                uint[] allowed=[201U,203U,205U];
                Check.True(result[0].Template is null);Check.Equal(allowed[step],result[0].Gold);amounts.Add(result[0].Gold);
                Check.True(result.SequenceEqual(objectSource?catalog.RollObject(run,room,500):catalog.Roll(run,402,room.Monsters[0])));
            }
            if(vector.Threshold==10000)
            {
                Check.Equal(512,hits);Check.Equal(3,amounts.Count);
            }
            if(vector.Threshold==0)Check.Equal(0,hits);
            // A rare trigger need not visit multiple quantities in 512 seeds.
            // Every hit is checked against the independent amount oracle;
            // the guaranteed-hit vector above covers all three amount steps.
            if(vector.Threshold>0)Check.True(hits>0);
        }
        return Task.CompletedTask;
    }
}
