using System.Collections.Immutable;

namespace DotNext.Collections.Generic;

public sealed class SetTests : Test
{
    [Fact]
    public static void SingletonSet()
    {
        var set = IReadOnlySet<int>.Singleton(10);

        // contains
        True(set.Contains(10));
        False(set.Contains(20));
        Contains(10, set);
        DoesNotContain(20, set);

        True(set.IsSupersetOf(ImmutableHashSet<int>.Empty));
        True(set.IsProperSupersetOf(ImmutableHashSet<int>.Empty));

        var superset = new[] { 10, 20 };
        True(set.IsSubsetOf(superset));
        True(set.IsProperSubsetOf(superset));

        True(set.Overlaps(superset));
        False(set.Overlaps([30, 40]));

        True(set.SetEquals(ImmutableHashSet.Create(10)));
        False(set.SetEquals(ImmutableHashSet.Create([10, 20])));
    }

    [Fact]
    public static void EmptySet()
    {
        var set = IReadOnlySet<long>.Range(0L.Disclosed, 1L.Disclosed);
        Empty(set);
        Same(IReadOnlySet<long>.Empty, set);
    }

    [Fact]
    public static void SingletonSet2()
    {
        var set = IReadOnlySet<long>.Range(0L.Enclosed, 1L.Disclosed);
        NotEmpty(set);
        Single(set, 0L);
    }

    [Fact]
    public static void SetEquals()
    {
        var expected = IReadOnlySet<long>.Range(0L.Enclosed, 3L.Disclosed);
        True(expected.Contains(0L));
        True(expected.Contains(1L));
        True(expected.Contains(2L));
        False(expected.Contains(3L));
        Equal(3, expected.Count);

        var actual = ImmutableHashSet.CreateRange(expected);
        True(expected.SetEquals(actual));
    }

    [Fact]
    public static void SetOperations()
    {
        var set = IReadOnlySet<long>.Range(0L.Enclosed, 3L.Disclosed);

        True(set.IsSupersetOf(ImmutableHashSet<long>.Empty));
        True(set.IsProperSupersetOf(ImmutableHashSet<long>.Empty));

        True(set.Overlaps(ImmutableHashSet.Create([-1L, 0L])));
        False(set.Overlaps(ImmutableHashSet<long>.Empty));
        False(set.Overlaps([]));

        False(set.IsProperSubsetOf(ImmutableHashSet.Create([-1L, 0L])));
        True(set.IsSubsetOf(ImmutableHashSet.Create([0L, 1L, 2L, 3L])));
        True(set.IsProperSubsetOf(ImmutableHashSet.Create([0L, 1L, 2L, 3L])));
    }

    [Fact]
    public static void SetEqualsEdgeCases()
    {
        var set = IReadOnlySet<int>.Range(0.Enclosed, 2.Enclosed);

        False(set.SetEquals([0, 1]));
        False(set.SetEquals([0, 0, 0]));
        False(set.SetEquals(ImmutableHashSet.Create(0, 1)));
        False(set.SetEquals(new HashSet<int> { 0, 1 }));
        False(set.SetEquals(new[] { 0, 1 }.Select(static x => x)));
        False(set.SetEquals([0, 1, 2, 3]));
        False(set.SetEquals(IReadOnlySet<int>.Singleton(0)));
        False(set.SetEquals([]));

        True(set.SetEquals([0, 1, 1, 2]));
        True(set.SetEquals(new HashSet<int> { 0, 1, 2 }));
        True(set.SetEquals(IReadOnlySet<int>.Range(0.Enclosed, 3.Disclosed)));
        False(set.SetEquals(IReadOnlySet<int>.Range(0.Enclosed, 3.Enclosed)));
    }

    [Fact]
    public static void ProperSubsetAndSupersetBetweenRanges()
    {
        var inner = IReadOnlySet<int>.Range(1.Enclosed, 3.Enclosed);
        var sameLower = IReadOnlySet<int>.Range(1.Enclosed, 4.Enclosed);
        var sameUpper = IReadOnlySet<int>.Range(0.Enclosed, 3.Enclosed);
        var strictlyLarger = IReadOnlySet<int>.Range(0.Enclosed, 4.Enclosed);
        var equal = IReadOnlySet<int>.Range(1.Enclosed, 3.Enclosed);
        var disjoint = IReadOnlySet<int>.Range(4.Enclosed, 5.Enclosed);

        True(inner.IsSubsetOf(sameLower));
        True(inner.IsProperSubsetOf(sameLower));
        True(inner.IsSubsetOf(sameUpper));
        True(inner.IsProperSubsetOf(sameUpper));
        True(inner.IsProperSubsetOf(strictlyLarger));
        True(inner.IsSubsetOf(equal));
        False(inner.IsProperSubsetOf(equal));
        False(inner.IsSubsetOf(disjoint));
        False(inner.IsProperSubsetOf(disjoint));

        True(sameLower.IsSupersetOf(inner));
        True(sameLower.IsProperSupersetOf(inner));
        True(sameUpper.IsSupersetOf(inner));
        True(sameUpper.IsProperSupersetOf(inner));
        True(strictlyLarger.IsProperSupersetOf(inner));
        True(equal.IsSupersetOf(inner));
        False(equal.IsProperSupersetOf(inner));
        False(disjoint.IsSupersetOf(inner));
        False(disjoint.IsProperSupersetOf(inner));
    }

    [Fact]
    public static void ProperSubsetAndSupersetWithDuplicatesAndEnumerables()
    {
        var set = IReadOnlySet<int>.Range(0.Enclosed, 2.Enclosed);

        False(set.IsProperSubsetOf([0, 1, 1, 2]));
        False(set.IsProperSubsetOf(new[] { 0, 1, 1, 2 }.Select(static x => x)));
        True(set.IsSubsetOf(new[] { 0, 1, 1, 2 }.Select(static x => x)));
        True(set.IsProperSubsetOf(new[] { 0, 1, 2, 3 }.Select(static x => x)));

        True(set.IsProperSupersetOf([0, 0, 1]));
        True(set.IsProperSupersetOf(new[] { 0, 0, 1 }.Select(static x => x)));
        False(set.IsProperSupersetOf([0, 1, 2]));
        False(set.IsProperSupersetOf(new[] { 0, 1, 2 }.Select(static x => x)));
        False(set.IsProperSupersetOf(new HashSet<int> { 0, 1, 2 }));
        True(set.IsProperSupersetOf(new HashSet<int> { 0, 1 }));
        False(set.IsProperSupersetOf([0, 3]));
    }

    [Fact]
    public static void MaxValueAndOverflowBoundaries()
    {
        var byteTail = IReadOnlySet<byte>.Range(((byte)253).Enclosed, byte.MaxValue.Enclosed);
        Equal([(byte)253, (byte)254, (byte)255], [.. byteTail]);
        True(byteTail.IsSubsetOf(new HashSet<byte> { 253, 254, 255 }));
        True(byteTail.IsProperSubsetOf(new HashSet<byte> { 252, 253, 254, 255 }));

        var fullByte = IReadOnlySet<byte>.Range(byte.MinValue.Enclosed, byte.MaxValue.Enclosed);
        Equal(256, fullByte.Count);
        True(fullByte.IsProperSupersetOf([(byte)0, (byte)1]));
        False(fullByte.IsProperSupersetOf(fullByte));

        var signedByte = IReadOnlySet<sbyte>.Range(((sbyte)-100).Enclosed, ((sbyte)100).Enclosed);
        Equal(201, signedByte.Count);
        True(signedByte.IsProperSupersetOf(Enumerable.Range(-100, 200).Select(static i => (sbyte)i)));
        False(signedByte.IsProperSupersetOf(Enumerable.Range(-100, 201).Select(static i => (sbyte)i)));

        var smallSignedByte = IReadOnlySet<sbyte>.Range(((sbyte)0).Enclosed, ((sbyte)5).Enclosed);
        var largeSignedSet = new HashSet<sbyte>(Enumerable.Range(-100, 200).Select(static i => (sbyte)i));
        True(smallSignedByte.IsProperSubsetOf(largeSignedSet));

        var intTail = IReadOnlySet<int>.Range((int.MaxValue - 2).Enclosed, int.MaxValue.Enclosed);
        Equal([int.MaxValue - 2, int.MaxValue - 1, int.MaxValue], [.. intTail]);
        True(intTail.IsSubsetOf(new HashSet<int> { int.MaxValue - 2, int.MaxValue - 1, int.MaxValue }));
        True(intTail.IsProperSubsetOf(new HashSet<int> { int.MaxValue - 3, int.MaxValue - 2, int.MaxValue - 1, int.MaxValue }));

        var maxInt32Count = IReadOnlySet<int>.Range((int.MinValue + 1).Enclosed, (-1).Enclosed);
        Equal(int.MaxValue, maxInt32Count.Count);

        var maxInt32CrossZero = IReadOnlySet<int>.Range((-1).Enclosed, (int.MaxValue - 2).Enclosed);
        Equal(int.MaxValue, maxInt32CrossZero.Count);

        var hugeRange = IReadOnlySet<int>.Range(int.MinValue.Enclosed, int.MaxValue.Enclosed);
        Throws<OverflowException>(() => _ = hugeRange.Count);
        False(hugeRange.SetEquals([0, 1]));
        False(hugeRange.IsSubsetOf([0, 1]));
        False(hugeRange.IsProperSubsetOf([0, 1]));
        True(hugeRange.IsProperSupersetOf([0, 1]));
        True(hugeRange.IsProperSupersetOf(new[] { 0, 1 }.Select(static x => x)));

        Int128 bigStart = long.MaxValue;
        var bigRange = IReadOnlySet<Int128>.Range(bigStart.Enclosed, (bigStart + 2).Enclosed);
        Equal(3, bigRange.Count);
        Equal([bigStart, bigStart + 1, bigStart + 2], [.. bigRange]);

        var hugeBigRange = IReadOnlySet<Int128>.Range((-bigStart).Enclosed, bigStart.Enclosed);
        Throws<OverflowException>(() => _ = hugeBigRange.Count);
        True(hugeBigRange.IsProperSupersetOf([bigStart]));
    }

    [Fact]
    public static void EmptyRangesAtTypeBoundaries()
    {
        Same(IReadOnlySet<int>.Empty, IReadOnlySet<int>.Range(int.MaxValue.Disclosed, int.MaxValue.Enclosed));
        Same(IReadOnlySet<int>.Empty, IReadOnlySet<int>.Range(int.MinValue.Enclosed, int.MinValue.Disclosed));
        Same(IReadOnlySet<uint>.Empty, IReadOnlySet<uint>.Range(0u.Enclosed, 0u.Disclosed));
        Same(IReadOnlySet<uint>.Empty, IReadOnlySet<uint>.Range(0u.Disclosed, 1u.Disclosed));
        Single(IReadOnlySet<uint>.Range(0u.Enclosed, 1u.Disclosed), 0u);
    }

    [Fact]
    public static void CustomComparerSet()
    {
        var mod2Comparer = EqualityComparer<int>.Create((x, y) => (x & 1) == (y & 1), x => x & 1);
        var mod2Set = new HashSet<int>(mod2Comparer) { 0, 1 };
        var range = IReadOnlySet<int>.Range(0.Enclosed, 3.Enclosed);

        False(range.SetEquals(mod2Set));
        False(range.IsSubsetOf(mod2Set));
        False(range.IsProperSubsetOf(mod2Set));
    }

    [Fact]
    public static void NullArgumentsThrowArgumentNullException()
    {
        var range = IReadOnlySet<int>.Range(0.Enclosed, 2.Enclosed);

        Throws<ArgumentNullException>(() => range.SetEquals(null!));
        Throws<ArgumentNullException>(() => range.Overlaps(null!));
        Throws<ArgumentNullException>(() => range.IsSubsetOf(null!));
        Throws<ArgumentNullException>(() => range.IsProperSubsetOf(null!));
        Throws<ArgumentNullException>(() => range.IsSupersetOf(null!));
        Throws<ArgumentNullException>(() => range.IsProperSupersetOf(null!));
    }
}