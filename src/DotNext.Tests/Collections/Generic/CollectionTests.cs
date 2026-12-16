using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;

namespace DotNext.Collections.Generic;

using Buffers;

public sealed class CollectionTests : Test
{
    [Fact]
    public static void AddingItemsToList()
    {
        var expected = new HashSet<int>([1, 3, 5]);
        AddItems<List<int>>(expected);
        AddItems<HashSet<int>>(expected);
        AddItems<LinkedList<int>>(expected);

        static void AddItems<TCollection>(IReadOnlySet<int> expected)
            where TCollection : class, ICollection<int>, new()
        {
            var actual = new TCollection();
            actual.AddAll(expected);
            True(expected.SetEquals(actual));
        }
    }

    [Fact]
    public static void LinkedListToArray()
    {
        var list = new LinkedList<int>();
        list.AddLast(10);
        list.AddLast(20);
        list.AddLast(30);

        ICollection<int> collection = list;
        Equal(new[] { 10, 20, 30 }, Generic.Collection.ToArray(collection));

        IReadOnlyCollection<int> collection2 = list;
        Equal(new[] { 10, 20, 30 }, Generic.Collection.ToArray(collection2));
    }

    [Fact]
    public static void ReadOnlyView()
    {
        var view = new ReadOnlyCollectionView<string, int>(["1", "2", "3"], int.Parse);
        Equal(3, view.Count);
        NotEmpty(view);
        All(view, static value => True(value is >= 0 and <= 3));
    }

    internal sealed class Counter<T>
    {
        public int value;

        public void Accept(T item) => value += 1;

        public ValueTask AcceptAsync(T item, CancellationToken token)
        {
            ValueTask task = ValueTask.CompletedTask;
            try
            {
                Accept(item);
            }
            catch (Exception e)
            {
                task = ValueTask.FromException(e);
            }

            return task;
        }
    }

    [Fact]
    public static void ForEachTest()
    {
        IList<int> list = new List<int> { 1, 10, 20 };
        var counter = new Counter<int>();
        list.ForEach(counter.Accept);
        Equal(3, counter.value);
        counter.value = 0;
        var array2 = new[] { 1, 2, 10, 11, 15 };
        array2.ForEach(counter.Accept);
        Equal(5, counter.value);
    }
    
    [Fact]
    public static async Task ForEachTestAsync()
    {
        IList<int> list = new List<int> { 1, 10, 20 };
        var counter = new Counter<int>();
        await list.ForEachAsync(counter.AcceptAsync, TestToken);
        Equal(3, counter.value);
        counter.value = 0;
        
        var array2 = new[] { 1, 2, 10, 11, 15 };
        await array2.ForEachAsync(counter.AcceptAsync, TestToken);
        Equal(5, counter.value);
    }

    [Fact]
    public static void SkipNulls()
    {
        var list = new LinkedList<string>();
        list.AddLast("a");
        list.AddLast(default(string));
        list.AddLast("b");
        list.AddLast(default(string));
        Equal(4, list.Count);
        var array = list.SkipNulls().ToArray();
        Equal(2, array.Length);
        True(Array.Exists(array, "a".Equals));
        True(Array.Exists(array, "b".Equals));
    }
    
    [Fact]
    public static void SkipNullsValueType()
    {
        var list = new List<int?> { 42, null, 43, null };
        Equal([42, 43], list.SkipNulls().ToArray());
    }

    [Fact]
    public static void SkipEmptyOptionalValuesAsync()
    {
        var list = new List<Optional<int>> { 42, Optional<int>.None, 43, Optional<int>.None };
        Equal([42, 43], list.Flatten<int, Optional<int>>().ToArray());
    }

    [Fact]
    public static void ToStringTest()
    {
        var array = new[] { 10, 20, 30 };
        var str = array.ToString(":");
        Equal("10:20:30", str);
    }

    [Fact]
    public static void Prepend()
    {
        IEnumerable<string> items = ["One", "Two"];
        items = items.Prepend("Zero");
        NotEmpty(items);
        Equal(3, items.Count());
        Equal("Zero", items.First());
        Equal("Two", items.Last());
    }

    [Fact]
    public static void Append()
    {
        IEnumerable<string> items = ["One", "Two"];
        items = items.Append("Three", "Four");
        NotEmpty(items);
        Equal(4, items.Count());
        Equal("One", items.First());
        Equal("Four", items.Last());
    }

    [Fact]
    public static async Task IterationAsync()
    {
        var collection = Array.Empty<int>().ToAsyncEnumerable();
        Null(await collection.FirstOrNullAsync(TestToken));
        Equal(Optional<int>.None, await collection.FirstOrNoneAsync(TestToken));
        Equal(Optional<int>.None, await collection.FirstOrNoneAsync(Predicate<int>.Constant(true), TestToken));
        collection = new int[] { 42 }.ToAsyncEnumerable();
        Equal(42, await collection.FirstOrNullAsync(TestToken));
        Equal(42, await collection.FirstOrNoneAsync(TestToken));
        Equal(42, await collection.FirstOrNoneAsync(Predicate<int>.Constant(true), TestToken));
    }

    [Fact]
    public static async Task Iteration2Async()
    {
        var collection = Array.Empty<int>().ToAsyncEnumerable();
        Null(await collection.LastOrNullAsync(TestToken));
        Equal(Optional<int>.None, await collection.LastOrNoneAsync(TestToken));
        collection = new int[] { 42 }.ToAsyncEnumerable();
        Equal(42, await collection.LastOrNullAsync(TestToken));
        Equal(42, await collection.LastOrNoneAsync(TestToken));
    }

    [Fact]
    public static async Task ConversionToAsyncEnumerable()
    {
        int index = 0;
        await foreach (var item in new[] { 10, 20, 30 }.ToAsyncEnumerable())
        {
            switch (index++)
            {
                case 0:
                    Equal(10, item);
                    break;
                case 1:
                    Equal(20, item);
                    break;
                case 2:
                    Equal(30, item);
                    break;
                default:
                    Fail($"Unexpected element {item}");
                    break;
            }
        }
    }

    [Fact]
    public static void EmptyConsumingEnumerable()
    {
        var enumerable = new Collection.ConsumingEnumerable<int>();
        Empty(enumerable);
    }

    [Fact]
    public static void ConsumeQueue()
    {
        var queue = new ConcurrentQueue<int>();
        queue.Enqueue(42);
        queue.Enqueue(52);

        var consumer = queue.Consume();
        Collection(consumer, static i => Equal(42, i), static i => Equal(52, i));
    }

    [Fact]
    public static void ConsumeStack()
    {
        var queue = new ConcurrentStack<int>();
        queue.Push(42);
        queue.Push(52);

        var consumer = queue.Consume();
        Collection(consumer, static i => Equal(52, i), static i => Equal(42, i));
    }

    public static TheoryData<IEnumerable<int>> CopySources =>
    [
        new[] { 10, 20, 30 },
        new ArraySegment<int>([10, 20, 30]),
        new List<int> { 10, 20, 30 },
        new LinkedList<int>([10, 20, 30]),
        new ConcurrentQueue<int>([10, 20, 30]),
        new TheoryDataRow<IEnumerable<int>>(GetElements()),
        ImmutableList.Create(10, 20, 30),
    ];
    
    private static IEnumerable<int> GetElements()
    {
        yield return 10;
        yield return 20;
        yield return 30;
    }

    [Theory]
    [MemberData(nameof(CopySources))]
    public static void CopyToMemory(IEnumerable<int> enumerable)
    {
        using var copy = enumerable.Copy();

        var i = 0;
        foreach (var item in enumerable)
        {
            Equal(item, copy.Span[i++]);
        }
    }

    public static TheoryData<IEnumerable<int>, int, bool> CopyToSpanSources => new(from row in CopySources
        from bufferSize in ReadOnlyCollection.CreateCollection(2, 20)
        from poolingFlag in ReadOnlyCollection.CreateCollection(true, false)
        select (row.Data, bufferSize, poolingFlag));

    [Theory]
    [MemberData(nameof(CopyToSpanSources))]
    public static void CopyToSpan(IEnumerable<int> enumerable, int bufferSize, bool usePooling)
    {
        using var copy = enumerable.Copy(stackalloc int[bufferSize], usePooling);
        
        var i = 0;
        foreach (var item in enumerable)
        {
            Equal(item, copy.Span[i++]);
        }
    }

    [Fact]
    public static void CopyEmptyCollection()
    {
        using var copy = Enumerable.Empty<int>().Copy();
        True(copy.IsEmpty);
    }

    [Fact]
    public static void CopyString()
    {
        using var copy = "abcd".Copy();
        Equal("abcd", copy.Memory.ToString());
    }

    [Theory]
    [MemberData(nameof(CopySources))]
    public static void CopyToMemoryWithAllocators(IEnumerable<int> enumerable)
    {
        foreach (var allocator in new[] { MemoryAllocator<int>.Array, MemoryAllocator<int>.ArrayPool, MemoryAllocator<int>.ByteArrayPool })
        {
            using var copy = enumerable.Copy(sizeHint: 2, allocator: allocator);

            var i = 0;
            foreach (var item in enumerable)
            {
                Equal(item, copy.Span[i++]);
            }

            Equal(i, copy.Length);
        }
    }

    [Fact]
    public static void CopyArgumentValidation()
    {
        var ex1 = Throws<ArgumentNullException>(() => ((IEnumerable<int>)null!).Copy());
        Equal("enumerable", ex1.ParamName);

        var ex2 = Throws<ArgumentNullException>(() => ((IEnumerable<int>)null!).Copy(Span<int>.Empty));
        Equal("enumerable", ex2.ParamName);

        var ex3 = Throws<ArgumentOutOfRangeException>(() => Enumerable.Empty<int>().Copy(sizeHint: -1));
        Equal("sizeHint", ex3.ParamName);
    }

    [Fact]
    public static void CopyDisposesBufferOnFailure()
    {
        var allocations = new List<TrackingOwner>();
        MemoryAllocator<int> arrayAllocator = length =>
        {
            var owner = new TrackingOwner(length, arrayBacked: true);
            allocations.Add(owner);
            return new(() => owner);
        };

        var failingCollection = new CustomCollection([10, 20, 30], throwOnCopyTo: true);
        Throws<InvalidOperationException>(() => failingCollection.Copy(allocator: arrayAllocator));
        NotEmpty(allocations);
        True(allocations.TrueForAll(static o => o.DisposeCount is 1));

        allocations.Clear();
        MemoryAllocator<int> nonArrayAllocator = length =>
        {
            var owner = new TrackingOwner(length, arrayBacked: false);
            allocations.Add(owner);
            return new(() => owner);
        };

        var failingEnumeration = new CustomCollection([10, 20, 30], throwOnElementAt: 2);
        Throws<InvalidOperationException>(() => failingEnumeration.Copy(allocator: nonArrayAllocator));
        NotEmpty(allocations);
        True(allocations.TrueForAll(static o => o.DisposeCount is 1));

        allocations.Clear();
        var growingFail = new CustomCollection([10, 20, 30, 40, 50], firstCount: 2, throwOnElementAt: 4);
        Throws<InvalidOperationException>(() => growingFail.Copy(allocator: nonArrayAllocator));
        Equal(2, allocations.Count);
        True(allocations.TrueForAll(static o => o.DisposeCount is 1));
    }

    [Fact]
    public static void CopyCollectionNonArrayAllocatorSizeChanges()
    {
        MemoryAllocator<int> nonArrayAllocator = static length => new(() => new TrackingOwner(length, arrayBacked: false));

        // Exact match
        using (var copy = new CustomCollection([10, 20, 30]).Copy(allocator: nonArrayAllocator))
        {
            Equal([10, 20, 30], copy.Span.ToArray());
        }

        // Shrunk between Count and enumeration
        using (var copy = new CustomCollection([10, 20], firstCount: 5).Copy(allocator: nonArrayAllocator))
        {
            Equal([10, 20], copy.Span.ToArray());
        }

        // Grew between Count and enumeration
        using (var copy = new CustomCollection([10, 20, 30, 40, 50], firstCount: 2).Copy(allocator: nonArrayAllocator))
        {
            Equal([10, 20, 30, 40, 50], copy.Span.ToArray());
        }

        // Shrunk between Count and CopyTo
        using (var copy = new CustomCollection([10, 20], firstCount: 5).Copy())
        {
            Equal([10, 20], copy.Span.ToArray());
        }

        // Grew between Count and CopyTo (TryCopyTo returns false -> falls back to CopyEnumerated)
        using (var copy = new CustomCollection([10, 20, 30, 40, 50], firstCount: 2).Copy())
        {
            Equal([10, 20, 30, 40, 50], copy.Span.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void CopyToSpanThrowsAfterOverflow(bool usePooling)
    {
        Throws<InvalidOperationException>(() => ThrowingSequence().Copy(new int[2], usePooling));

        static IEnumerable<int> ThrowingSequence()
        {
            yield return 1;
            yield return 2;
            yield return 3;
            throw new InvalidOperationException();
        }
    }

    private sealed class TrackingOwner(int length, bool arrayBacked) : MemoryManager<int>, IMemoryOwner<int>
    {
        private readonly int[] buffer = new int[length];

        public int DisposeCount { get; private set; }

        public override Memory<int> Memory => arrayBacked ? buffer : base.Memory;

        public override Span<int> GetSpan() => buffer;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing) => DisposeCount++;
    }

    private sealed class CustomCollection(int[] items, int? firstCount = null, bool throwOnCopyTo = false, int throwOnElementAt = -1) : ICollection<int>
    {
        private int? pendingFirstCount = firstCount;

        public int Count
        {
            get
            {
                if (pendingFirstCount is { } count)
                {
                    pendingFirstCount = null;
                    return count;
                }

                return items.Length;
            }
        }

        public bool IsReadOnly => true;

        public void CopyTo(int[] array, int arrayIndex)
        {
            if (throwOnCopyTo)
                throw new InvalidOperationException();

            items.CopyTo(array, arrayIndex);
        }

        public IEnumerator<int> GetEnumerator()
        {
            for (var i = 0; i < items.Length; i++)
            {
                if (i == throwOnElementAt)
                    throw new InvalidOperationException();

                yield return items[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(int item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(int item) => items.Contains(item);

        public bool Remove(int item) => throw new NotSupportedException();
    }

    [Fact]
    public static void FirstOrNone()
    {
        Equal(5, new[] { 5, 6 }.FirstOrNone());
        Equal(5, new List<int> { 5, 6 }.FirstOrNone());
        Equal(5, new LinkedList<int>([5, 6]).FirstOrNone());
        Equal('5', "56".FirstOrNone());
        Equal(5, ImmutableArray.Create([5, 6]).FirstOrNone());
        Equal(5, GetValues().FirstOrNone());

        Equal(Optional<int>.None, Array.Empty<int>().FirstOrNone());
        Equal(Optional<int>.None, new List<int>().FirstOrNone());
        Equal(Optional<int>.None, new LinkedList<int>().FirstOrNone());
        Equal(Optional<char>.None, string.Empty.FirstOrNone());
        Equal(Optional<int>.None, ImmutableArray<int>.Empty.FirstOrNone());
        Equal(Optional<int>.None, EmptyEnumerable<int>().FirstOrNone());

        static IEnumerable<int> GetValues()
        {
            yield return 5;
            yield return 6;
        }
    }
    
    [Fact]
    public static void LastOrNone()
    {
        Equal(6, new[] { 5, 6 }.LastOrNone());
        Equal(6, new List<int> { 5, 6 }.LastOrNone());
        Equal(6, new LinkedList<int>([5, 6]).LastOrNone());
        Equal('6', "56".LastOrNone());
        Equal(6, ImmutableArray.Create([5, 6]).LastOrNone());
        Equal(6, GetValues().LastOrNone());

        Equal(Optional<int>.None, Array.Empty<int>().LastOrNone());
        Equal(Optional<int>.None, new List<int>().LastOrNone());
        Equal(Optional<int>.None, new LinkedList<int>().LastOrNone());
        Equal(Optional<char>.None, string.Empty.LastOrNone());
        Equal(Optional<int>.None, ImmutableArray<int>.Empty.LastOrNone());
        Equal(Optional<int>.None, EmptyEnumerable<int>().LastOrNone());

        static IEnumerable<int> GetValues()
        {
            yield return 5;
            yield return 6;
        }
    }

    private static IEnumerable<T> EmptyEnumerable<T>()
    {
        yield break;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void SequenceHashCode(bool salted)
    {
        ImmutableList<int> list = [1, 4, 5];
        ImmutableArray<int> array = [..list];

        True(list.SequenceHashCode(salted) == array.SequenceHashCode(salted));
    }
}