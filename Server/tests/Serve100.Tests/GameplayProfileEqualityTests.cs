using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayProfileEqualityTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gameplay structural equality matches complete JSON across dictionary sequence precision and optional fields",OracleSemantics);
        yield return("Gameplay structural equality rechecks mutable backing arrays after an equal comparison",MutableArrays);
        yield return("Gameplay structural equality covers every serialized scalar without a handwritten field list",SerializedMembers);
        yield return("Gameplay structural equality preserves shared invalid subtrees and serializer failures beyond an early difference",InvalidSubtrees);
        yield return("Gameplay structural equality allocates substantially less than pooled JSON for 2905 cleared quests",LargeProfileAllocations);
        yield return("Gameplay structural inequality allocates substantially less than pooled JSON when only experience changes",ExperienceDifferenceAllocations);
        yield return("Gameplay rich mailbox equipment profile matches complete JSON and retains derived field semantics",RichProfileComparison);
        yield return("Gameplay structural equality handles pet double clocks, DateTimeOffset, checkpoint deltas and collection lengths without JSON fallback",PetClockAndCheckpointNoFallback);
        yield return("Gameplay structural equality handles auction listings and sales without JSON fallback and preserves overflow semantics",AuctionListingAndSaleNoFallback);
    }

    private sealed class ReverseUshortHash : IEqualityComparer<ushort>
    {
        public bool Equals(ushort a,ushort b)=>a==b;
        public int GetHashCode(ushort value)=>~value.GetHashCode();
    }

    private static LocalGameplayProfile Profile()=>LocalGameplayProfile.Empty with
    {
        Initialized=true,Skills=[new(1,2,3),new(4,5,6)],ClassReplacementCount=2,
        Progression=LocalProgressionState.Empty with {Experience=ulong.MaxValue,Hp=uint.MaxValue,LuckPoints=3},
        Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7,
            new("完整中文与转义\"\\\n",[1,uint.MaxValue],ImmutableHashSet.Create("kill:1","kill:2"),Answer:3)),
            Enumerable.Range(10000,2905).ToImmutableDictionary(value=>(ushort)value,_=>(byte)1)),
        PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("A",long.MinValue).Add("b",long.MaxValue),
        BuffRegistration=new(1,ImmutableDictionary<byte,Guid>.Empty.Add(2,Guid.Parse("01020304-0506-0708-090a-0b0c0d0e0f10"))),
        CommunicatorUsedAt=123
    };

    private static bool Oracle(LocalGameplayProfile a,LocalGameplayProfile b)=>JsonElement.DeepEquals(
        JsonSerializer.SerializeToElement(a),JsonSerializer.SerializeToElement(b));

    private static LocalGameplayProfile Clone(LocalGameplayProfile profile)=>
        JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.SerializeToUtf8Bytes(profile))!;

    private static Task OracleSemantics()
    {
        var profile=Profile();var cold=Clone(profile);
        var reordered=profile with {Quests=profile.Quests with {Cleared=
            ImmutableDictionary.Create<ushort,byte>(new ReverseUshortHash()).AddRange(profile.Quests.Cleared.Reverse())}};
        Check.True(JsonSerializer.Serialize(profile)!=JsonSerializer.Serialize(reordered),"Fixture must alter JSON member order");
        var variants=new[]{LocalGameplayProfile.Empty,profile,cold,reordered,
            cold with {Skills=cold.Skills.Reverse().ToImmutableArray()},
            cold with {Progression=cold.Progression with {Experience=ulong.MaxValue-1}},
            cold with {Quests=cold.Quests with {Cleared=cold.Quests.Cleared.SetItem(10000,2)}},
            cold with {Quests=cold.Quests with {Active=cold.Quests.Active.SetItem(7,cold.Quests.Active[7] with {Remaining=[uint.MaxValue,1]})}},
            cold with {BuffRegistration=null},cold with {CommunicatorUsedAt=0},
            cold with {PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("\ud800",1)},
            cold with {PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("\ud801",1)},
            cold with {Quests=cold.Quests with {Active=cold.Quests.Active.SetItem(7,cold.Quests.Active[7] with {ObjectiveHash="\uFFFD"})}},
            cold with {Quests=cold.Quests with {Active=cold.Quests.Active.SetItem(7,cold.Quests.Active[7] with {ObjectiveHash="\ud800"})}},
            cold with {PotionCooldowns=ImmutableDictionary.Create<string,long>(StringComparer.OrdinalIgnoreCase).Add("a",long.MinValue).Add("b",long.MaxValue)}};
        foreach(var left in variants)foreach(var right in variants)
            Check.Equal(Oracle(left,right),LocalItemRules.SameProfile(left,right));
        return Task.CompletedTask;
    }

    private static Task InvalidSubtrees()
    {
        var invalid=LocalSpecialAssetsState.Empty with {Items=default};
        var left=LocalGameplayProfile.Empty with {SpecialAssets=invalid};
        RequireSameFailure(left,left with {});
        RequireSameFailure(left,left with {Skills=[new(1,2,3)]});
        // Both profiles keep the same supported shape. The early scalar is
        // definitely different, but the later shared default array must still
        // route the whole comparison through the original throwing serializer.
        RequireSameFailure(left with {Progression=left.Progression with {Experience=1}},
            left with {Progression=left.Progression with {Experience=2}});
        // Keep the original root-reference shortcut, including invalid roots.
        Check.True(LocalItemRules.SameProfile(left,left));
        return Task.CompletedTask;

        static void RequireSameFailure(LocalGameplayProfile a,LocalGameplayProfile b)
        {
            Exception? expected=null,actual=null;
            try{Oracle(a,b);}catch(Exception error){expected=error;}
            try{LocalItemRules.SameProfile(a,b);}catch(Exception error){actual=error;}
            Check.True(expected is not null,"Invalid subtree must fail the original serializer");
            Check.Equal(expected!.GetType(),actual?.GetType());
        }
    }

    private static Task MutableArrays()
    {
        var skills=new[]{new LocalLearnedSkill(1,2,3),new LocalLearnedSkill(4,5,6)};
        var remaining=new uint[]{1,2};var blessings=new int[]{0,1,2,3,4,5,6};
        var profile=Profile() with {Skills=ImmutableCollectionsMarshal.AsImmutableArray(skills)};
        profile=profile with {Quests=profile.Quests with {Active=profile.Quests.Active.SetItem(7,profile.Quests.Active[7] with
            {Remaining=ImmutableCollectionsMarshal.AsImmutableArray(remaining)})},
            Fate=profile.Fate with {Blessings=ImmutableCollectionsMarshal.AsImmutableArray(blessings)}};
        var cold=Clone(profile);
        for(int attempt=0;attempt<3;attempt++)Check.True(LocalItemRules.SameProfile(profile,cold));
        skills[0]=skills[0] with {Level=9};AssertCurrent();skills[0]=skills[0] with {Level=2};
        remaining[1]=3;AssertCurrent();remaining[1]=2;
        blessings[4]=99;AssertCurrent();blessings[4]=4;
        Check.True(LocalItemRules.SameProfile(profile,cold));
        return Task.CompletedTask;

        void AssertCurrent()
        {Check.True(!Oracle(profile,cold));Check.True(!LocalItemRules.SameProfile(profile,cold),"An earlier equality hid mutable array changes");}
    }

    private static Task SerializedMembers()
    {
        // Derive probes from the serialized contract so future public scalar
        // properties join coverage without adding a second production field list.
        var populated=Profile();
        populated=populated with {Quests=populated.Quests with {Cleared=populated.Quests.Cleared.Take(2).ToImmutableDictionary()}};
        foreach(var profile in new[]{LocalGameplayProfile.Empty,populated})
        {
            var source=JsonSerializer.SerializeToNode(profile)!;int differences=0;
            foreach(var path in Leaves(source))
            {
                var changed=source.DeepClone();var parent=changed;
                for(int i=0;i<path.Length-1;i++)parent=Child(parent,path[i]);
                var leaf=Child(parent,path[^1]);
                System.Text.Json.Nodes.JsonNode replacement=leaf.GetValueKind() switch
                {
                    JsonValueKind.Number=>System.Text.Json.Nodes.JsonValue.Create(leaf.ToJsonString()=="0"?1:0)!,
                    JsonValueKind.String=>System.Text.Json.Nodes.JsonValue.Create("changed-"+leaf.GetValue<string>())!,
                    JsonValueKind.True=>System.Text.Json.Nodes.JsonValue.Create(false)!,
                    JsonValueKind.False=>System.Text.Json.Nodes.JsonValue.Create(true)!,
                    _=>throw new InvalidOperationException()
                };
                if(parent is System.Text.Json.Nodes.JsonArray array)array[int.Parse(path[^1])]=replacement;else parent[path[^1]]=replacement;
                LocalGameplayProfile candidate;
                try{candidate=changed.Deserialize<LocalGameplayProfile>()!;}
                catch(JsonException){continue;} // A string leaf can be a Guid or enum representation.
                bool expected=Oracle(profile,candidate);
                Check.Equal(expected,LocalItemRules.SameProfile(profile,candidate));
                if(!expected)differences++;
            }
            Check.True(differences>10);
        }
        return Task.CompletedTask;

        static System.Text.Json.Nodes.JsonNode Child(System.Text.Json.Nodes.JsonNode node,string key)=>
            node is System.Text.Json.Nodes.JsonArray array?array[int.Parse(key)]!:node[key]!;
        static IEnumerable<string[]> Leaves(System.Text.Json.Nodes.JsonNode node)
        {
            if(node is System.Text.Json.Nodes.JsonObject obj)
            {foreach(var pair in obj)if(pair.Value is not null)foreach(var tail in Leaves(pair.Value))yield return [pair.Key,..tail];}
            else if(node is System.Text.Json.Nodes.JsonArray array)
            {for(int i=0;i<array.Count;i++)if(array[i] is {} child)foreach(var tail in Leaves(child))yield return [i.ToString(),..tail];}
            else yield return [];
        }
    }

    private static Task LargeProfileAllocations()
    {
        var left=Profile();
        var right=left with {Quests=left.Quests with {Cleared=
            ImmutableDictionary.Create<ushort,byte>(new ReverseUshortHash()).AddRange(left.Quests.Cleared.Reverse())}};
        Check.True(!ReferenceEquals(left,right)&&!ReferenceEquals(left.Quests,right.Quests)&&!ReferenceEquals(left.Quests.Cleared,right.Quests.Cleared));
        Check.True(Oracle(left,right));
        Func<bool> legacy=()=>LocalGameplayJsonEquality.Same(left,right,ArrayPool<byte>.Shared,4096);
        Func<bool> current=()=>LocalItemRules.SameProfile(left,right);
        for(int i=0;i<8;i++){Check.True(legacy());Check.True(current());}
        long oldBytes=Allocated(legacy),newBytes=Allocated(current);
        Console.WriteLine($"PROFILE_EQUALITY quests=2905 comparisons=32 legacyAllocatedBytes={oldBytes} structuralAllocatedBytes={newBytes}");
        Check.True(newBytes<oldBytes*3/4,$"Complete profile comparison still allocates like JSON: structural={newBytes}, legacy={oldBytes}");
        return Task.CompletedTask;

        static long Allocated(Func<bool> compare)
        {
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<32;i++)if(!compare())throw new InvalidOperationException("Equivalent large profiles differ");
            return GC.GetAllocatedBytesForCurrentThread()-start;
        }
    }

    private static Task ExperienceDifferenceAllocations()
    {
        var left=Profile();
        var right=left with {Progression=left.Progression with {Experience=left.Progression.Experience-1}};
        Check.True(!ReferenceEquals(left,right)&&ReferenceEquals(left.Quests,right.Quests));
        Check.True(!Oracle(left,right));
        Func<bool> legacy=()=>LocalGameplayJsonEquality.Same(left,right,ArrayPool<byte>.Shared,4096);
        Func<bool> current=()=>LocalItemRules.SameProfile(left,right);
        for(int i=0;i<8;i++){Check.True(!legacy());Check.True(!current());}
        // Fixed legacy-then-current order, within one process after warmup.
        // Timing is diagnostic; the end-to-end TCP workload owns latency claims.
        var old=MeasureDifference(legacy);var next=MeasureDifference(current);
        Console.WriteLine($"PROFILE_DIFFERENCE quests=2905 comparisons=32 changed=Experience legacyAllocatedBytes={old.Bytes} structuralAllocatedBytes={next.Bytes} legacyMs={old.Milliseconds:F3} structuralMs={next.Milliseconds:F3}");
        Check.True(next.Bytes<old.Bytes,$"Experience-only changes still allocate at least as much as JSON: structural={next.Bytes}, legacy={old.Bytes}");
        return Task.CompletedTask;

        static (long Bytes,double Milliseconds) MeasureDifference(Func<bool> compare)
        {
            var watch=Stopwatch.StartNew();
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<32;i++)if(compare())throw new InvalidOperationException("Different experience values compared equal");
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            watch.Stop();
            return(bytes,watch.Elapsed.TotalMilliseconds);
        }
    }

    private static Task PetClockAndCheckpointNoFallback()
    {
        string hash=new('C',64);
        var owner=Guid.NewGuid();
        var clock=new LocalPetSatietyClock(owner,5,1_700_000_000_000L,99.5d,LocalPetClockMode.Spending,60,360,100,hash);
        var petTpl=new LocalSpecialTemplate(100350001u,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,hash);
        var avatarTpl=new LocalSpecialTemplate(100350002u,LocalSpecialItemKind.Avatar,0,0,1,ushort.MaxValue,hash);
        var core=Enumerable.Range(0,153).Select(i=>(byte)(i&0xFF)).ToImmutableArray();
        var items=ImmutableArray.CreateBuilder<LocalSpecialAsset>(81);
        items.Add(new(Guid.NewGuid(),petTpl,3,26,new(0,0),core,
            Pet:new(Guid.NewGuid(),77u,"Pet110",50,1000,99,0,0,0,0,0){SatietyClock=clock}));
        for(int i=0;i<80;i++)
            items.Add(new(Guid.NewGuid(),avatarTpl,7,(ushort)i,new(0,0),core,
                Avatar:new(Guid.NewGuid(),[0,0],[0,0],0)));
        var baseProfile=Profile() with
        {
            SpecialAssets=new(items.ToImmutable(),TownDisplay:true),
            Quests=Profile().Quests with
            {
                Active=Profile().Quests.Active.SetItem(7,Profile().Quests.Active[7] with
                {
                    RaidAcceptedAt=new DateTimeOffset(2026,11,27,10,0,0,TimeSpan.FromHours(8))
                })
            }
        };
        var withCheckpoint=baseProfile with
        {
            DungeonCheckpoint=new(LocalDungeonCheckpoint.Version,"{\"DeadActors\":[401,402]}",1234)
        };
        // Use Remove+Add because ImmutableDictionary.SetItem skips replacement when record
        // equality treats +08:00 and +00:00 DateTimeOffsets at the same UTC instant as equal.
        var differentOffset=baseProfile with
        {
            Quests=baseProfile.Quests with
            {
                Active=baseProfile.Quests.Active.Remove(7).Add(7,baseProfile.Quests.Active[7] with
                {
                    RaidAcceptedAt=new DateTimeOffset(2026,11,27,2,0,0,TimeSpan.Zero)
                })
            }
        };
        var negativeZero=baseProfile with
        {
            SpecialAssets=baseProfile.SpecialAssets with
            {
                Items=baseProfile.SpecialAssets.Items.SetItem(0,baseProfile.SpecialAssets.Items[0] with
                {
                    Pet=baseProfile.SpecialAssets.Items[0].Pet! with {SatietyClock=clock with {Baseline=-0.0d}}
                })
            }
        };
        var positiveZero=baseProfile with
        {
            SpecialAssets=baseProfile.SpecialAssets with
            {
                Items=baseProfile.SpecialAssets.Items.SetItem(0,baseProfile.SpecialAssets.Items[0] with
                {
                    Pet=baseProfile.SpecialAssets.Items[0].Pet! with {SatietyClock=clock with {Baseline=0.0d}}
                })
            }
        };
        var extraSkill=baseProfile with {Skills=baseProfile.Skills.Add(new(99,1,10))};

        Check.Equal(Oracle(baseProfile,withCheckpoint),LocalItemRules.SameProfile(baseProfile,withCheckpoint));
        Check.Equal(Oracle(baseProfile,differentOffset),LocalItemRules.SameProfile(baseProfile,differentOffset));
        Check.Equal(Oracle(negativeZero,positiveZero),LocalItemRules.SameProfile(negativeZero,positiveZero));
        Check.Equal(Oracle(baseProfile,extraSkill),LocalItemRules.SameProfile(baseProfile,extraSkill));
        Check.True(LocalItemRules.SameProfile(negativeZero,positiveZero));
        Check.True(!LocalItemRules.SameProfile(baseProfile,differentOffset));

        // NaN baseline must still throw through the original serializer contract.
        var nanProfile=baseProfile with
        {
            SpecialAssets=baseProfile.SpecialAssets with
            {
                Items=baseProfile.SpecialAssets.Items.SetItem(0,baseProfile.SpecialAssets.Items[0] with
                {
                    Pet=baseProfile.SpecialAssets.Items[0].Pet! with {SatietyClock=clock with {Baseline=double.NaN}}
                })
            }
        };
        Check.Throws<ArgumentException>(()=>LocalItemRules.SameProfile(baseProfile,nanProfile));

        // Real-world kill diff (pet double clock + 80 avatars + DungeonCheckpoint added) must
        // avoid the double-serialize + JsonDocument.Parse fallback and stay orders of magnitude lighter.
        Func<bool> legacy=()=>LocalGameplayJsonEquality.Same(baseProfile,withCheckpoint,ArrayPool<byte>.Shared,4096);
        Func<bool> current=()=>LocalItemRules.SameProfile(baseProfile,withCheckpoint);
        for(int i=0;i<4;i++){Check.True(!legacy());Check.True(!current());}
        var oldWatch=Stopwatch.StartNew();
        long oldStart=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<32;i++)Check.True(!legacy());
        long oldBytes=GC.GetAllocatedBytesForCurrentThread()-oldStart;
        oldWatch.Stop();

        var newWatch=Stopwatch.StartNew();
        long newStart=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<32;i++)Check.True(!current());
        long newBytes=GC.GetAllocatedBytesForCurrentThread()-newStart;
        newWatch.Stop();
        Console.WriteLine($"PET_CHECKPOINT_DIFF avatars=80 comparisons=32 legacyBytes={oldBytes} structuralBytes={newBytes} legacyMs={oldWatch.Elapsed.TotalMilliseconds:F3} structuralMs={newWatch.Elapsed.TotalMilliseconds:F3}");
        Check.True(newBytes<oldBytes/10,$"Pet/checkpoint diff fell back to full JSON serialization: structural={newBytes}, legacy={oldBytes}");
        return Task.CompletedTask;
    }

    private static Task AuctionListingAndSaleNoFallback()
    {
        string hash=new('D',64);
        var template=new LocalItemTemplate(10000001u,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,0xFFFF,hash);
        var raw119=ImmutableArray.CreateRange(new byte[119]);
        var escrow=new LocalItemAsset(Guid.NewGuid(),template,5,0,65,new(0,0),raw119,[]);
        var listing=new LocalAuctionListing((1L<<32)|1,0,escrow,template.TemplateId,5,5000,0,1_700_000_000L,1_700_000_000L+LocalAuctionRules.LifetimeSeconds);
        var sale=new LocalAuctionSale((1L<<32)|1,1,2,template.TemplateId,0,5,5000,1250,1_700_000_000L,new(0,0));
        var avatarTpl=new LocalSpecialTemplate(100350002u,LocalSpecialItemKind.Avatar,0,0,1,ushort.MaxValue,hash);
        var core=ImmutableArray.CreateRange(new byte[153]);
        var avatars=Enumerable.Range(0,80).Select(i=>new LocalSpecialAsset(Guid.NewGuid(),avatarTpl,1,(ushort)i,new(123,50),core,
            Avatar:new(Guid.NewGuid(),[],[],0))).ToImmutableArray();
        var mails=Enumerable.Range(0,30).Select(i=>new LocalMail(1000+i,$"k:{i}","fp","System","Title","Body",0,1_700_000_000u,
            [new(i+1,escrow with {InstanceId=Guid.NewGuid()})])).ToImmutableArray();

        var left=Profile() with
        {
            SpecialAssets=new(avatars),
            Mailbox=new(mails,ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty),
            Auction=new(2,[listing]){Market=new([sale],[])}
        };
        var cold=Clone(left);
        var expChanged=left with {Progression=left.Progression with {Experience=left.Progression.Experience-1}};
        var listingPriceChanged=cold with {Auction=cold.Auction with {Listings=[listing with {UnitPrice=5001}]}};
        var saleGrossChanged=cold with {Auction=cold.Auction with {Market=cold.Auction.Market with {Sales=[sale with {UnitPrice=5001}]}}};

        foreach(var candidate in new[]{cold,expChanged,listingPriceChanged,saleGrossChanged})
            Check.Equal(Oracle(left,candidate),LocalItemRules.SameProfile(left,candidate));
        Check.True(LocalItemRules.SameProfile(left,cold));
        Check.True(!LocalItemRules.SameProfile(left,expChanged));
        Check.True(!LocalItemRules.SameProfile(left,listingPriceChanged));
        Check.True(!LocalItemRules.SameProfile(left,saleGrossChanged));

        // Overflowing derived Price / Gross must still throw identically to JsonSerializer,
        // even on shared references or after an earlier unequal scalar property.
        var overflowListing=left with {Auction=left.Auction with {Listings=[listing with {UnitPrice=long.MaxValue,Quantity=2}]}};
        var overflowSale=left with {Auction=left.Auction with {Market=left.Auction.Market with {Sales=[sale with {UnitPrice=long.MaxValue,Quantity=2}]}}};
        foreach(var broken in new[]{overflowListing,overflowSale})
        {
            var earlierDiff=broken with {Progression=broken.Progression with {Experience=1}};
            Check.Throws<OverflowException>(()=>Oracle(broken,earlierDiff));
            Check.Throws<OverflowException>(()=>LocalItemRules.SameProfile(broken,earlierDiff));
            Check.Throws<OverflowException>(()=>LocalItemRules.SameProfile(left,broken));
        }

        // Real-world kill diff with active auction listing + sale must avoid full JSON fallback.
        Func<bool> legacy=()=>LocalGameplayJsonEquality.Same(left,expChanged,ArrayPool<byte>.Shared,4096);
        Func<bool> current=()=>LocalItemRules.SameProfile(left,expChanged);
        for(int i=0;i<4;i++){Check.True(!legacy());Check.True(!current());}
        var oldWatch=Stopwatch.StartNew();
        long oldStart=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<32;i++)Check.True(!legacy());
        long oldBytes=GC.GetAllocatedBytesForCurrentThread()-oldStart;
        oldWatch.Stop();

        var newWatch=Stopwatch.StartNew();
        long newStart=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<32;i++)Check.True(!current());
        long newBytes=GC.GetAllocatedBytesForCurrentThread()-newStart;
        newWatch.Stop();
        Console.WriteLine($"AUCTION_DIFF avatars=80 mails=30 comparisons=32 legacyBytes={oldBytes} structuralBytes={newBytes} legacyMs={oldWatch.Elapsed.TotalMilliseconds:F3} structuralMs={newWatch.Elapsed.TotalMilliseconds:F3}");
        Check.True(newBytes<oldBytes/10,$"Auction profile diff fell back to full JSON serialization: structural={newBytes}, legacy={oldBytes}");
        return Task.CompletedTask;
    }
}
