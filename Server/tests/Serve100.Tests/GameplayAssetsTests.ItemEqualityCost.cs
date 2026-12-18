using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static LocalAssetsSnapshot ItemEqualityInventory()
    {
        static Guid Id(int value) => new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var stack = Stack;
        var raw = new byte[119].ToImmutableArray();
        var items = Enumerable.Range(0, 382).Select(i => new LocalItemAsset(Id(i + 1), stack, (uint)(1 + i % 100),
            i < 192 ? (byte)2 : (byte)12, (ushort)(i % 192), new(0, 0), raw, [(byte)(i % 256)])).ToImmutableArray();
        var weapon = new LocalEquippedWeapon(Id(383), 120, 78, 40, 45, 1, 1, stack.ResourceHash)
            {Qualification = LocalWeaponQualification.None};
        return new(Id(500), 1, 1, 1, [new(weapon, 0, 9, raw), new(weapon with {InstanceId = Id(384)}, 3, 12, raw)])
            {Items = items, PersonalCargoCapacity = 200, AccountCargoCapacity = 200};
    }

    // This was the complete row comparison after checking the snapshot metadata and shared array roots.
    private static bool LegacyItemEquality(LocalAssetsSnapshot first, LocalAssetsSnapshot second)
    {
        var left = LocalItemRules.All(first);
        var right = LocalItemRules.All(second);
        return left.Length == right.Length && left.All(x => right.Any(y => LocalItemRules.Same(x, y)));
    }

    private static Task ItemEquality()
    {
        static void Verify(LocalAssetsSnapshot first, LocalAssetsSnapshot second, bool expected)
        {
            Check.Equal(expected, LegacyItemEquality(first, second));
            Check.Equal(expected, LocalItemRules.SameAssets(first, second));
        }

        var first = ItemEqualityInventory();
        var second = ItemEqualityInventory();
        Verify(first, second, true);
        Verify(first, second with {Items = second.Items.Reverse().ToImmutableArray(), Weapons = second.Weapons.Reverse().ToImmutableArray()}, true);
        var last = second.Items[^1];
        foreach (var changed in new[] {last with {Raw119 = last.Raw119.SetItem(118, 1)}, last with {Detail = [0]},
            last with {InstanceId = second.Owner}, last with {Attributes = last.Attributes with {Locked = true}}})
            Verify(first, second with {Items = second.Items.SetItem(second.Items.Length - 1, changed)}, false);
        Verify(first, second with {Items = second.Items.RemoveAt(second.Items.Length - 1)}, false);
        var weapon = second.Weapons[0];
        Verify(first, second with {Weapons = second.Weapons.SetItem(0, weapon with {Weapon = weapon.Weapon with {Durability = 39}})}, false);

        // Prepared grants can share Guid.Empty. Legacy comparison also permits a repeated left row to match the same right row twice.
        foreach (Guid uid in new[] {Guid.Empty, last.InstanceId})
        {
            var a = first.Items[0] with {InstanceId = uid};
            var b = first.Items[1] with {InstanceId = uid};
            var left = first with {Items = first.Items.SetItem(0, a).SetItem(1, b)};
            var reversed = second with {Items = second.Items.SetItem(0, b).SetItem(1, a).Reverse().ToImmutableArray()};
            Verify(left, reversed, true);
            var repeated = left with {Items = left.Items.SetItem(1, a)};
            Verify(repeated, reversed, true);
            Verify(reversed, repeated, false);
        }
        return Task.CompletedTask;
    }

    private static Task ItemEqualityCost()
    {
        const int iterations = 32;
        var first = ItemEqualityInventory();
        var ordered = ItemEqualityInventory();
        var reversed = ordered with {Items = ordered.Items.Reverse().ToImmutableArray(), Weapons = ordered.Weapons.Reverse().ToImmutableArray()};
        foreach (var (order, other) in new[] {("ordered", ordered), ("reversed", reversed)})
        {
            // Send both implementations through the same metadata checks. Build the shared-root control outside the timed loop.
            var metadata = other with {Items = first.Items, Weapons = first.Weapons};
            var before = Measure(() => LocalItemRules.SameAssets(first, metadata) && LegacyItemEquality(first, other));
            var after = Measure(() => LocalItemRules.SameAssets(first, other));
            Console.WriteLine($"ITEM_EQUALITY_COST order={order} rows={first.Items.Length + first.Weapons.Length} iterations={iterations} " +
                $"baselineMs={before.Milliseconds:F3} currentMs={after.Milliseconds:F3} baselineBytes={before.Bytes} currentBytes={after.Bytes}");
        }
        return Task.CompletedTask;

        static (double Milliseconds, long Bytes) Measure(Func<bool> compare)
        {
            for (int i = 0; i < 8; i++) Check.True(compare());
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int equal = 0;
            for (int i = 0; i < iterations; i++) if (compare()) equal++;
            double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Check.Equal(iterations, equal);
            return (milliseconds, bytes);
        }
    }
}
