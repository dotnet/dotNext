using System.Collections;
using System.Collections.Frozen;
using System.Numerics;

namespace DotNext.Collections.Generic;

using Specialized;

/// <summary>
/// Represents various extension methods for sets.
/// </summary>
public static class Set
{
    /// <summary>
    /// Extends <see cref="IReadOnlySet{T}"/> type.
    /// </summary>
    /// <typeparam name="T">The type of the elements in the set.</typeparam>
    extension<T>(IReadOnlySet<T>)
    {
        /// <summary>
        /// Constructs read-only set with a single item in it.
        /// </summary>
        /// <param name="item">An item to be placed into set.</param>
        /// <returns>Read-only set containing single item.</returns>
        public static IReadOnlySet<T> Singleton(T item)
            => new SingletonList<T> { Item = item };

        /// <summary>
        /// Gets the empty set.
        /// </summary>
        public static IReadOnlySet<T> Empty => FrozenSet<T>.Empty;
    }

    /// <summary>
    /// Extends <see cref="IReadOnlySet{T}"/> type.
    /// </summary>
    /// <typeparam name="T">The type of the elements in the set.</typeparam>
    extension<T>(IReadOnlySet<T>)
        where T : IBinaryInteger<T>
    {
        /// <summary>
        /// Creates a range using the specified bounds.
        /// </summary>
        /// <typeparam name="TLowerBound">The type of lower bound.</typeparam>
        /// <typeparam name="TUpperBound">The type of upper bound.</typeparam>
        /// <param name="lowerBound">The lower bound of the range.</param>
        /// <param name="upperBound">The upper bound of the range.</param>
        /// <returns>An ordered set of elements in the range.</returns>
        public static IReadOnlySet<T> Range<TLowerBound, TUpperBound>(TLowerBound lowerBound, TUpperBound upperBound)
            where TLowerBound : IFiniteRangeEndpoint<T>, allows ref struct
            where TUpperBound : IFiniteRangeEndpoint<T>, allows ref struct
        {
            switch (lowerBound.Value.CompareTo(upperBound.Value))
            {
                case > 0:
                    return IReadOnlySet<T>.Empty;
                case 0:
                    return lowerBound.IsOnRight(lowerBound.Value) && upperBound.IsOnLeft(upperBound.Value)
                        ? Singleton(lowerBound.Value)
                        : IReadOnlySet<T>.Empty;
            }

            var minValue = lowerBound.IsOnRight(lowerBound.Value)
                ? lowerBound.Value
                : lowerBound.Value + T.One;

            var maxValue = upperBound.IsOnLeft(upperBound.Value)
                ? upperBound.Value
                : upperBound.Value - T.One;

            return minValue.CompareTo(maxValue) switch
            {
                > 0 => IReadOnlySet<T>.Empty,
                0 => Singleton(minValue),
                < 0 => new RangeSet<T>(minValue, maxValue),
            };
        }
    }
}

file sealed class RangeSet<T>(T lowerBound, T upperBound) : IReadOnlySet<T>
    where T : IBinaryInteger<T>
{
    private readonly T lowerBound = lowerBound;
    private readonly T upperBound = upperBound;

    private bool TryGetCount(out int count)
    {
        if (lowerBound >= T.Zero || upperBound < T.Zero)
        {
            var diff = int.CreateSaturating(upperBound - lowerBound);
            if (diff < int.MaxValue)
            {
                count = diff + 1;
                return true;
            }
        }
        else
        {
            var hi = int.CreateSaturating(upperBound);
            var loMinusOne = int.CreateSaturating(-(lowerBound + T.One));
            if ((long)hi + loMinusOne + 2 <= int.MaxValue)
            {
                count = hi + loMinusOne + 2;
                return true;
            }
        }

        count = 0;
        return false;
    }

    int IReadOnlyCollection<T>.Count
        => TryGetCount(out var count) ? count : throw new OverflowException();

    public IEnumerator<T> GetEnumerator()
    {
        return GetEnumerator(lowerBound, upperBound);

        static IEnumerator<T> GetEnumerator(T fromInclusive, T toInclusive)
        {
            for (var i = fromInclusive; ; i++)
            {
                yield return i;
                if (i == toInclusive)
                    yield break;
            }
        }
    }

    public bool Contains(T item) => item >= lowerBound && item <= upperBound;

    private static bool HasDefaultComparer(IReadOnlySet<T> set) => set switch
    {
        HashSet<T> hashSet => ReferenceEquals(hashSet.Comparer, EqualityComparer<T>.Default),
        FrozenSet<T> frozenSet => ReferenceEquals(frozenSet.Comparer, EqualityComparer<T>.Default),
        _ => false,
    };

    bool IReadOnlySet<T>.SetEquals(IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        switch (other)
        {
            case RangeSet<T> range:
                return lowerBound == range.lowerBound && upperBound == range.upperBound;
            case SingletonList<T>:
                return false;
        }

        if (!TryGetCount(out var count))
            return false;

        if (other is IReadOnlySet<T> existingSet && HasDefaultComparer(existingSet))
            return existingSet.Count == count && existingSet.All(Contains);

        if (other.TryGetNonEnumeratedCount(out var otherCount) && otherCount < count)
            return false;

        var seen = new HashSet<T>();
        foreach (var item in other)
        {
            if (!Contains(item))
                return false;

            seen.Add(item);
        }

        return seen.Count == count;
    }

    bool IReadOnlySet<T>.Overlaps(IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return other switch
        {
            RangeSet<T> range => range.lowerBound <= upperBound && range.upperBound >= lowerBound,
            SingletonList<T> list => Contains(list.Item),
            _ when other.TryGetNonEnumeratedCount(out var count) && count is 0 => false,
            _ => other.Any(Contains),
        };
    }

    bool IReadOnlySet<T>.IsSubsetOf(IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        switch (other)
        {
            case RangeSet<T> range:
                return lowerBound >= range.lowerBound && upperBound <= range.upperBound;
            case SingletonList<T>:
                return false;
        }

        if (!TryGetCount(out var count))
            return false;

        if (other.TryGetNonEnumeratedCount(out var otherCount) && otherCount < count)
            return false;

        if (other is IReadOnlySet<T> existingSet && HasDefaultComparer(existingSet))
        {
            for (var i = lowerBound; ; i++)
            {
                if (!existingSet.Contains(i))
                    return false;

                if (i == upperBound)
                    return true;
            }
        }

        var matched = new HashSet<T>();
        foreach (var item in other)
        {
            if (Contains(item) && matched.Add(item) && matched.Count == count)
                return true;
        }

        return false;
    }

    bool IReadOnlySet<T>.IsProperSubsetOf(IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        switch (other)
        {
            case RangeSet<T> range:
                return lowerBound >= range.lowerBound && upperBound <= range.upperBound && (lowerBound > range.lowerBound || upperBound < range.upperBound);
            case SingletonList<T>:
                return false;
        }

        if (!TryGetCount(out var count))
            return false;

        if (other.TryGetNonEnumeratedCount(out var otherCount) && otherCount <= count)
            return false;

        if (other is IReadOnlySet<T> existingSet && HasDefaultComparer(existingSet))
        {
            for (var i = lowerBound; ; i++)
            {
                if (!existingSet.Contains(i))
                    return false;

                if (i == upperBound)
                    return true;
            }
        }

        var matched = new HashSet<T>();
        var hasExtra = false;
        foreach (var item in other)
        {
            if (Contains(item))
                matched.Add(item);
            else
                hasExtra = true;

            if (hasExtra && matched.Count == count)
                return true;
        }

        return false;
    }

    bool IReadOnlySet<T>.IsSupersetOf(IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return other switch
        {
            RangeSet<T> range => lowerBound <= range.lowerBound && upperBound >= range.upperBound,
            SingletonList<T> list => Contains(list.Item),
            _ => other.TryGetNonEnumeratedCount(out var count) && count is 0 || other.All(Contains),
        };
    }

    bool IReadOnlySet<T>.IsProperSupersetOf(IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        switch (other)
        {
            case RangeSet<T> range:
                return lowerBound <= range.lowerBound && upperBound >= range.upperBound && (lowerBound < range.lowerBound || upperBound > range.upperBound);
            case SingletonList<T> list:
                return Contains(list.Item);
        }

        if (!TryGetCount(out var count))
            return other.TryGetNonEnumeratedCount(out var emptyCheck) && emptyCheck is 0 || other.All(Contains);

        if (other.TryGetNonEnumeratedCount(out var otherCount) && otherCount < count)
            return otherCount is 0 || other.All(Contains);

        if (other is IReadOnlySet<T> existingSet && HasDefaultComparer(existingSet))
            return false;

        var seen = new HashSet<T>();
        foreach (var item in other)
        {
            if (!Contains(item))
                return false;

            if (seen.Add(item) && seen.Count == count)
                return false;
        }

        return true;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => $"[{lowerBound}..{upperBound}]";
}