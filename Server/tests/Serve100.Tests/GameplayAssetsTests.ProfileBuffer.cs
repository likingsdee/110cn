using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private sealed class ProfileBufferPool(int? throwOnRent=null) : ArrayPool<byte>
    {
        private readonly HashSet<byte[]> _leased=new(ReferenceEqualityComparer.Instance);
        private int _rentAttempts;
        public List<int> RentedLengths {get;}=[];
        public int Returned {get;private set;}
        public override byte[] Rent(int minimumLength)
        {
            if(++_rentAttempts==throwOnRent)throw new OutOfMemoryException("Injected profile buffer rent failure");
            byte[] array=new byte[Math.Max(1,minimumLength)];array.AsSpan().Fill(0xcc);
            Check.True(_leased.Add(array));RentedLengths.Add(array.Length);return array;
        }
        public override void Return(byte[] array,bool clearArray=false)
        {
            Check.True(_leased.Remove(array),"Profile buffer was returned twice or to a different pool");
            if(clearArray)array.AsSpan().Clear();
            Check.True(array.All(value=>value==0),"Profile buffer returned player bytes or unwritten poisoned capacity");
            Returned++;
        }
        public void AssertDrained()
        {Check.Equal(RentedLengths.Count,Returned);Check.Equal(0,_leased.Count);}
    }
    private sealed class ProfileReverseHash : IEqualityComparer<ushort>
    {
        public bool Equals(ushort left,ushort right)=>left==right;
        public int GetHashCode(ushort value)=>~value.GetHashCode();
    }
    private static LocalGameplayProfile BufferedProfile()=>LocalGameplayProfile.Empty with
    {
        Initialized=true,Skills=[new(1,2,3),new(4,5,6)],
        Progression=LocalProgressionState.Empty with {Experience=ulong.MaxValue,Hp=uint.MaxValue},
        Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7,
            new("完整中文与转义\"\\\n",[1,2],ImmutableHashSet.Create("kill:1"),Answer:3)),
            Enumerable.Range(10000,2905).ToImmutableDictionary(value=>(ushort)value,_=>(byte)1))
    };
    private static void CompareBufferedProfile(LocalGameplayProfile left,LocalGameplayProfile right,ProfileBufferPool pool)
    {
        bool expected=JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left),JsonSerializer.SerializeToNode(right));
        Check.Equal(expected,LocalGameplayJsonEquality.Same(left,right,pool,16));pool.AssertDrained();
    }
    private static Task ProfileBufferSemantics()
    {
        var profile=BufferedProfile();
        var cold=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(profile))!;
        var reordered=profile with {Quests=profile.Quests with {Cleared=
            ImmutableDictionary.Create<ushort,byte>(new ProfileReverseHash()).AddRange(profile.Quests.Cleared.Reverse())}};
        // Different hash traversal forces a genuinely different JSON member order.
        Check.True(JsonSerializer.Serialize(profile)!=JsonSerializer.Serialize(reordered));
        var pool=new ProfileBufferPool();CompareBufferedProfile(profile,cold,pool);
        Check.True(pool.RentedLengths.Distinct().Count()>=3,"Small initial buffer did not exercise multiple growths");
        CompareBufferedProfile(profile,reordered,pool);
        CompareBufferedProfile(profile,cold with {Skills=cold.Skills.Reverse().ToImmutableArray()},pool);
        CompareBufferedProfile(profile,cold with {Progression=cold.Progression with {Experience=ulong.MaxValue-1}},pool);
        return Task.CompletedTask;
    }
    private static Task ProfileBufferFailureAndMutation()
    {
        var backing=new[]{new LocalLearnedSkill(1,2,3),new LocalLearnedSkill(4,5,6)};
        var profile=BufferedProfile() with {Skills=ImmutableCollectionsMarshal.AsImmutableArray(backing)};
        var cold=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(profile))!;
        var invalid=cold with {Skills=default};Exception? oracleFailure=null,actualFailure=null;
        try{JsonSerializer.SerializeToNode(invalid);}catch(Exception error){oracleFailure=error;}
        Check.True(oracleFailure is not null,"Default ImmutableArray fixture must fail the existing serializer");
        var pool=new ProfileBufferPool();
        try{LocalGameplayJsonEquality.Same(profile,invalid,pool,16);}catch(Exception error){actualFailure=error;}
        Check.Equal(oracleFailure!.GetType(),actualFailure?.GetType());
        Check.True(pool.RentedLengths.Count>=2,"Failure did not exercise rented serialization buffers");pool.AssertDrained();
        foreach(int rent in new[]{2,3})
        {
            // Fail right-buffer construction, then left-buffer growth, without allocating large arrays.
            var faultPool=new ProfileBufferPool(throwOnRent:rent);
            Check.Throws<OutOfMemoryException>(()=>LocalGameplayJsonEquality.Same(profile,cold,faultPool,16));
            Check.Equal(rent-1,faultPool.RentedLengths.Count);faultPool.AssertDrained();
            CompareBufferedProfile(profile,cold,faultPool);
        }
        CompareBufferedProfile(profile,cold,pool);
        var original=backing[0];backing[0]=original with {Level=(byte)(original.Level+1)};
        // The profile references have not changed; their serialized facts have.
        CompareBufferedProfile(profile,cold,pool);
        Check.True(!LocalItemRules.SameProfile(profile,cold));
        backing[0]=original;CompareBufferedProfile(profile,cold,pool);
        return Task.CompletedTask;
    }
}
