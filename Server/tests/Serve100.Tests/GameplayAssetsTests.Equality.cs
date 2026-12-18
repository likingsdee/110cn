using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static Task CompleteEquality()
    {
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Skills=[new(1,2,3),new(4,5,6)],
            Progression=LocalProgressionState.Empty with {Experience=ulong.MaxValue,Hp=uint.MaxValue},
            Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7,new("synthetic-quest",[1,2],ImmutableHashSet.Create("kill:1"),Answer:3)),
                Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1))};
        var cold=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(profile))!;
        Check.True(LocalItemRules.SameProfile(profile,cold));
        Check.True(LocalItemRules.SameProfile(profile,profile));
        Check.True(LocalItemRules.SameProfile(profile,profile.MaterializePendingAssets(()=>throw new InvalidOperationException("No pending mail identity"))
            .MaterializeSpecialAssets(()=>throw new InvalidOperationException("No pending special identity"),()=>throw new InvalidOperationException("No pending pet serial"))));
        var character=new LocalCharacter(1,0,"Equal",0,100,0,1,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,3,new string('A',64))
            {Gameplay=profile};
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Characters=[character],Selected=character};
        Check.True(LocalAssetsRules.SameAccountFacts(account,account));
        Check.True(LocalAssetsRules.SameAccountFacts(account,account with {Selected=character with {},Characters=[character with {}]}));
        var different=character with {Gameplay=profile with {Progression=profile.Progression with {Hp=1}}};
        Check.True(!LocalAssetsRules.SameAccountFacts(account,account with {Selected=different}));
        Check.True(!LocalAssetsRules.SameAccountFacts(account,account with {Characters=[different]}));
        var variants=new[]{LocalGameplayProfile.Empty,profile,cold,
            cold with {Skills=cold.Skills.Reverse().ToImmutableArray()},
            cold with {Quests=cold.Quests with {Cleared=cold.Quests.Cleared.Remove(10000)}},
            cold with {Quests=cold.Quests with {Cleared=cold.Quests.Cleared.SetItem(10000,2)}},
            cold with {Progression=cold.Progression with {Experience=ulong.MaxValue-1}},
            cold with {Quests=cold.Quests with {Active=cold.Quests.Active.SetItem(7,cold.Quests.Active[7] with {Answer=null})}}};
        foreach(var left in variants)foreach(var right in variants)
            Check.Equal(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left),JsonSerializer.SerializeToNode(right)),LocalItemRules.SameProfile(left,right));
        // Change every writable scalar in the serialized default and populated
        // profile. Keep the old full-tree comparison as an independent oracle.
        foreach(var value in new[]{LocalGameplayProfile.Empty,profile})
        {
            var json=JsonSerializer.SerializeToNode(value)!;int checkedChanges=0;
            foreach(var path in Leaves(json))
            {
                var changed=json.DeepClone();var parent=changed;
                for(int i=0;i<path.Length-1;i++)parent=Child(parent,path[i]);
                var leaf=Child(parent,path[^1]);JsonNode replacement=leaf!.GetValueKind() switch
                {
                    JsonValueKind.Number=>JsonValue.Create(leaf.ToJsonString()=="0"?1:0)!,
                    JsonValueKind.String=>JsonValue.Create("different-"+leaf.GetValue<string>())!,
                    JsonValueKind.True=>JsonValue.Create(false)!,JsonValueKind.False=>JsonValue.Create(true)!,
                    _=>throw new InvalidOperationException()
                };
                if(parent is JsonArray array)array[int.Parse(path[^1])]=replacement;else parent[path[^1]]=replacement;
                var restored=changed.Deserialize<LocalGameplayProfile>()!;
                bool expected=JsonNode.DeepEquals(json,JsonSerializer.SerializeToNode(restored));
                Check.Equal(expected,LocalItemRules.SameProfile(value,restored));if(!expected)checkedChanges++;
            }
            Check.True(checkedChanges>10);
        }
        var item=new LocalItemAsset(Guid.NewGuid(),Stack,2,0,57,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[]){Items=[item]};
        Check.True(LocalItemRules.SameAssets(assets,assets with {Items=[item with {}]}));
        Check.True(!LocalItemRules.SameAssets(assets,assets with {AccountCargoGold=assets.AccountCargoGold+1}));
        foreach(var changed in new[]{item with {InstanceId=Guid.NewGuid()},item with {Count=1},item with {Slot=58},item with {Location=2},
            item with {Template=item.Template with {StackLimit=99}},item with {Attributes=item.Attributes with {Locked=true}},
            item with {Raw119=item.Raw119.SetItem(50,1)},item with {Detail=[1]}})
            Check.True(!LocalItemRules.SameAssets(assets,assets with {Items=[changed]}));
        return Task.CompletedTask;
        static JsonNode Child(JsonNode node,string key)=>node is JsonArray array?array[int.Parse(key)]!:node[key]!;
        static IEnumerable<string[]> Leaves(JsonNode node)
        {
            if(node is JsonObject obj)
            {
                foreach(var pair in obj)if(pair.Value is not null)foreach(var tail in Leaves(pair.Value))yield return new[]{pair.Key}.Concat(tail).ToArray();
            }
            else if(node is JsonArray array)
            {for(int i=0;i<array.Count;i++)if(array[i] is {} child)foreach(var tail in Leaves(child))yield return new[]{i.ToString()}.Concat(tail).ToArray();}
            else yield return [];
        }
    }
}
