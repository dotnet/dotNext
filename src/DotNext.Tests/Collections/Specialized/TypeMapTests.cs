namespace DotNext.Collections.Specialized;

public sealed class TypeMapTests : Test
{
    public static TheoryData<ITypeMap<int>> GetMaps() => new()
    {
        new TypeMap<int>(),
        new TypeMap<int>(1),
        new ConcurrentTypeMap<int>(),
        new ConcurrentTypeMap<int>(1),
    };

    [Theory]
    [MemberData(nameof(GetMaps))]
    public static void MapInterfaceMethods(ITypeMap<int> map)
    {
        False(map.ContainsKey<string>());

        map.Add<string>(42);
        True(map.ContainsKey<string>());

        True(map.TryGetValue<string>(out var result));
        Equal(42, result);

        False(map.ContainsKey<object>());

        map.Clear();
        False(map.ContainsKey<string>());

        map.Set<string>(50);
        True(map.Remove<string>(out result));
        Equal(50, result);

        False(map.Set<string>(42, out _));
        True(map.TryGetValue<string>(out result));
        Equal(42, result);

        True(map.Set<string>(50, out var tmp));
        Equal(42, tmp);
        True(map.TryGetValue<string>(out result));
        Equal(50, result);

        True(map.Remove<string>());
        False(map.ContainsKey<string>());
    }

    [Fact]
    public static void GetValueRefOrAddDefaultMapMethod()
    {
        var map = new TypeMap<long>();
        ref var value = ref map.GetValueRefOrAddDefault<string>(out var exists);
        False(exists);
        Equal(0L, value);
        value = 42L;

        value = ref map.GetValueRefOrAddDefault<string>(out exists);
        True(exists);
        Equal(42L, value);
    }

    [Fact]
    public static void ConcurrentMapMethods()
    {
        var map = new ConcurrentTypeMap<long>();
        True(map.TryAdd<string>(42L));
        True(map.TryGetValue<string>(out var result));
        Equal(42L, result);

        Equal(42L, map.GetOrAdd<string>(60L, out var added));
        False(added);
        True(map.TryGetValue<string>(out result));
        Equal(42L, result);

        False(map.AddOrUpdate<string>(60L));
        True(map.TryGetValue<string>(out result));
        Equal(60L, result);

        True(map.Remove<string>());
        Equal(60L, map.GetOrAdd<string>(60L, out added));
        True(added);

        True(map.Remove<string>());
        True(map.AddOrUpdate<string>(60L));

        True(map.Set<string>(70L, out var tmp));
        Equal(60L, tmp);
    }
    
    [Fact]
    public static void ConcurrentMapOfReferenceTypeMethods()
    {
        var map = new ConcurrentTypeMap<object>();
        True(map.TryAdd<string>(42L));
        True(map.TryGetValue<string>(out var result));
        Equal(42L, result);

        Equal(42L, map.GetOrAdd<string>(60L, out var added));
        False(added);
        True(map.TryGetValue<string>(out result));
        Equal(42L, result);

        False(map.AddOrUpdate<string>(60L));
        True(map.TryGetValue<string>(out result));
        Equal(60L, result);

        True(map.Remove<string>());
        Equal(60L, map.GetOrAdd<string>(60L, out added));
        True(added);

        True(map.Remove<string>());
        True(map.AddOrUpdate<string>(60L));

        True(map.Set<string>(70L, out var tmp));
        Equal(60L, tmp);
    }

    [Theory]
    [MemberData(nameof(GetMaps))]
    public static void ResizeMap(ITypeMap<int> map)
    {
        map.Set<int>(42);
        map.Set<long>(43);
        map.Set<float>(44);
        map.Set<double>(45);

        True(map.TryGetValue<int>(out var result));
        Equal(42, result);

        True(map.TryGetValue<long>(out result));
        Equal(43, result);

        True(map.TryGetValue<float>(out result));
        Equal(44, result);

        True(map.TryGetValue<double>(out result));
        Equal(45, result);
    }

    [Fact]
    public static void DefaultMapEnumerator()
    {
        var enumerator = default(TypeMap<int>.Enumerator);
        False(enumerator.MoveNext());
    }

    [Fact]
    public static void DefaultConcurrentMapEnumerator()
    {
        var enumerator = default(ConcurrentTypeMap<int>.Enumerator);
        False(enumerator.MoveNext());
    }

    [Fact]
    public static void EmptyMapEnumerator()
    {
        Empty(new TypeMap<int>());
        Empty(new TypeMap());
    }

    [Fact]
    public static void EmptyConcurrentMapEnumerator()
    {
        Empty(new ConcurrentTypeMap<int>());
        Empty(new ConcurrentTypeMap());
    }

    [Fact]
    public static void NotEmptyMapEnumerator()
    {
        var map = new TypeMap<int>();
        map.Set<double>(42);
        Equal(42, Single(map));
    }
    
    [Fact]
    public static void NotEmptyMapEnumerator2()
    {
        var map = new TypeMap();
        map.Set(42);
        Equal(42, Single(map));
        
        using var enumerator = map.As<IEnumerable<object>>().GetEnumerator();
        True(enumerator.MoveNext());
        Equal(42, enumerator.Current);
        False(enumerator.MoveNext());
        
        enumerator.Reset();
        True(enumerator.MoveNext());
        Equal(42, enumerator.Current);
    }

    [Fact]
    public static void NotEmptyConcurrentMapEnumerator()
    {
        var map = new ConcurrentTypeMap<int>();
        map.Set<double>(42);
        Equal(42, Single(map));
    }
    
    [Fact]
    public static void NotEmptyConcurrentMapEnumerator2()
    {
        var map = new ConcurrentTypeMap();
        map.Set(42);
        Equal(42, Single(map));

        using var enumerator = map.As<IEnumerable<object>>().GetEnumerator();
        True(enumerator.MoveNext());
        Equal(42, enumerator.Current);
        False(enumerator.MoveNext());
        
        enumerator.Reset();
        True(enumerator.MoveNext());
        Equal(42, enumerator.Current);
    }

    public static TheoryData<ITypeMap> GetSets() => new()
    {
        new TypeMap(),
        new TypeMap(1),
        new ConcurrentTypeMap(),
        new ConcurrentTypeMap(1),
    };

    [Theory]
    [MemberData(nameof(GetSets))]
    public static void SetInterfaceMethods(ITypeMap set)
    {
        False(set.Contains<int>());

        set.Add(42);
        True(set.Contains<int>());

        True(set.TryGetValue<int>(out var result));
        Equal(42, result);

        False(set.Contains<string>());

        set.Clear();
        False(set.Contains<int>());

        set.Set(50);
        True(set.Remove(out result));
        Equal(50, result);

        False(set.Set(42, out _));
        True(set.TryGetValue(out result));
        Equal(42, result);

        True(set.Set(50, out var tmp));
        Equal(42, tmp);
        True(set.TryGetValue(out result));
        Equal(50, result);

        True(set.Remove<int>());
        False(set.Contains<int>());
    }

    [Fact]
    public static void GetValueRefOrAddDefaultSetMethod()
    {
        var map = new TypeMap();
        ref var value = ref map.GetValueRefOrAddDefault<long>(out var exists);
        False(exists);
        Equal(0L, value);
        value = 42L;

        value = ref map.GetValueRefOrAddDefault<long>(out exists);
        True(exists);
        Equal(42L, value);
    }

    [Theory]
    [MemberData(nameof(GetSets))]
    public static void ResizeSet(ITypeMap map)
    {
        map.Set(42);
        map.Set(43L);
        map.Set(44F);
        map.Set(45D);

        True(map.TryGetValue(out int i));
        Equal(42, i);

        True(map.TryGetValue(out long l));
        Equal(43L, l);

        True(map.TryGetValue(out float f));
        Equal(44F, f);

        True(map.TryGetValue(out double d));
        Equal(45, d);
    }

    [Fact]
    public static void MutateValues()
    {
        var map = new TypeMap<int>();
        map.Add<string>(42);
        map.Add<object>(43);

        foreach (ref var i in map)
        {
            i += 10;
        }
        
        True(map.TryGetValue<string>(out var result));
        Equal(52, result);
        
        True(map.TryGetValue<object>(out result));
        Equal(53, result);
    }

    [Fact]
    public static void TypeMapInit()
    {
        var map = new TypeMap { 10, "a", 40D };
        True(map.Contains<int>());
        True(map.Contains<string>());
        True(map.Contains<double>());
        False(map.Contains<byte>());
    }

    public static TheoryData<ITypeMap<int?>> GetNullableValueMaps() => new()
    {
        new TypeMap<int?>(),
        new ConcurrentTypeMap<int?>(),
    };

    public static TheoryData<ITypeMap<string>> GetNullableRefMaps() => new()
    {
        new TypeMap<string>(),
        new ConcurrentTypeMap<string>(),
    };

    [Theory]
    [MemberData(nameof(GetNullableValueMaps))]
    public static void NullValueInNullableValueMap(ITypeMap<int?> map)
    {
        map.Add<string>(null);
        True(map.ContainsKey<string>());
        Throws<GenericArgumentException<string>>(() => map.Add<string>(1));

        True(map.TryGetValue<string>(out var value));
        Null(value);
        Null(Single(map));

        True(map.Set<string>(42, out var oldValue));
        Null(oldValue);

        True(map.Set<string>(null, out oldValue));
        Equal(42, oldValue);

        True(map.Remove<string>(out var removed));
        Null(removed);
        False(map.ContainsKey<string>());

        map.Set<string>(null);
        True(map.Remove<string>());
        False(map.ContainsKey<string>());
    }

    [Theory]
    [MemberData(nameof(GetNullableRefMaps))]
    public static void NullValueInNullableRefMap(ITypeMap<string> map)
    {
        map.Add<int>(null);
        True(map.ContainsKey<int>());
        Throws<GenericArgumentException<int>>(() => map.Add<int>("x"));

        True(map.TryGetValue<int>(out var value));
        Null(value);
        Null(Single(map));

        True(map.Set<int>("abc", out var oldValue));
        Null(oldValue);

        True(map.Set<int>(null, out oldValue));
        Equal("abc", oldValue);

        True(map.Remove<int>(out var removed));
        Null(removed);
        False(map.ContainsKey<int>());
    }

    [Fact]
    public static void ConcurrentNullValueMapMethods()
    {
        var nullableMap = new ConcurrentTypeMap<int?>();
        Null(nullableMap.GetOrAdd<string>(null, out var added));
        True(added);
        False(nullableMap.TryAdd<string>(10));
        Null(nullableMap.GetOrAdd<string>(10, out added));
        False(added);
        False(nullableMap.AddOrUpdate<string>(10));
        True(nullableMap.TryGetValue<string>(out var v));
        Equal(10, v);

        var refMap = new ConcurrentTypeMap<string>();
        Null(refMap.GetOrAdd<int>(null, out added));
        True(added);
        False(refMap.TryAdd<int>("a"));
        Null(refMap.GetOrAdd<int>("a", out added));
        False(added);
        False(refMap.AddOrUpdate<int>("a"));
        True(refMap.TryGetValue<int>(out var s));
        Equal("a", s);
    }

    [Theory]
    [MemberData(nameof(GetSets))]
    public static void NullValueThrowsInSet(ITypeMap set)
    {
        Throws<ArgumentNullException>(() => set.Add<string>(null!));
        Throws<ArgumentNullException>(() => set.Set<string>(null!));
        Throws<ArgumentNullException>(() => set.Set<string>(null!, out _));
        False(set.Contains<string>());
    }

    [Fact]
    public static void ConcurrentSetNullThrows()
    {
        var set = new ConcurrentTypeMap();
        Throws<ArgumentNullException>(() => set.TryAdd<string>(null!));
        Throws<ArgumentNullException>(() => set.GetOrAdd<string>(null!, out _));
        Throws<ArgumentNullException>(() => set.AddOrUpdate<string>(null!));
        False(set.Contains<string>());
    }

    [Theory]
    [MemberData(nameof(GetMaps))]
    public static void DuplicateAddThrowsInMap(ITypeMap<int> map)
    {
        map.Add<string>(1);
        Throws<GenericArgumentException<string>>(() => map.Add<string>(2));
    }

    [Theory]
    [MemberData(nameof(GetSets))]
    public static void DuplicateAddThrowsInSet(ITypeMap set)
    {
        set.Add("first");
        Throws<GenericArgumentException<string>>(() => set.Add("second"));
    }

    [Fact]
    public static void ResizeAndClearConcurrentMaps()
    {
        var refMap = new ConcurrentTypeMap<string>(0);
        refMap.Set<int>("a");
        refMap.Set<long>("b");
        refMap.Set<double>("c");
        refMap.Clear();
        False(refMap.ContainsKey<int>());
        False(refMap.ContainsKey<long>());
        False(refMap.ContainsKey<double>());

        var valMap = new ConcurrentTypeMap<int>(0);
        valMap.Set<int>(1);
        valMap.Set<long>(2);
        valMap.Set<double>(3);
        valMap.Clear();
        False(valMap.ContainsKey<int>());
        False(valMap.ContainsKey<long>());
        False(valMap.ContainsKey<double>());
    }

    [Fact]
    public static void SingleReferenceStructInConcurrentMap()
    {
        var expected = new RefWrapper("hello");
        var map = new ConcurrentTypeMap<RefWrapper>(0);

        True(map.TryAdd<int>(expected));
        True(map.TryGetValue<int>(out var actual));
        Equal(expected, actual);

        True(map.Set<int>(default, out var oldValue));
        Equal(expected, oldValue);
        True(map.TryGetValue<int>(out actual));
        Equal(default, actual);

        True(map.Remove<int>(out oldValue));
        Equal(default, oldValue);
        False(map.ContainsKey<int>());
    }

    [Fact]
    public static void RefStructKeyInGetValueRefOrAddDefault()
    {
        var map = new TypeMap<int>();
        ref var value = ref map.GetValueRefOrAddDefault<ReadOnlySpan<char>>(out var exists);
        False(exists);
        value = 99;

        True(map.TryGetValue<ReadOnlySpan<char>>(out var stored));
        Equal(99, stored);
    }

    [Fact]
    public static void EnumeratorBoundsAndReset()
    {
        static void VerifyGeneric<TEnumerator>(TEnumerator enumerator, IEnumerable<int> boxed)
            where TEnumerator : struct, Generic.IEnumerator<TEnumerator, int>
        {
            Throws<InvalidOperationException>(() => _ = enumerator.Current);
            True(enumerator.MoveNext());
            Equal(42, enumerator.Current);
            False(enumerator.MoveNext());
            Throws<InvalidOperationException>(() => _ = enumerator.Current);

            using var e = boxed.GetEnumerator();
            True(e.MoveNext());
            Equal(42, e.Current);
            e.Reset();
            Throws<InvalidOperationException>(() => _ = e.Current);
            True(e.MoveNext());
            Equal(42, e.Current);
            False(e.MoveNext());
            Throws<InvalidOperationException>(() => _ = e.Current);
        }

        static void VerifyNonGeneric<TEnumerator>(TEnumerator enumerator, IEnumerable<object> boxed)
            where TEnumerator : struct, Generic.IEnumerator<TEnumerator, object>
        {
            Throws<InvalidOperationException>(() => _ = enumerator.Current);
            True(enumerator.MoveNext());
            Equal(42, enumerator.Current);
            False(enumerator.MoveNext());
            Throws<InvalidOperationException>(() => _ = enumerator.Current);

            using var e = boxed.GetEnumerator();
            True(e.MoveNext());
            Equal(42, e.Current);
            e.Reset();
            Throws<InvalidOperationException>(() => _ = e.Current);
            True(e.MoveNext());
            Equal(42, e.Current);
            False(e.MoveNext());
            Throws<InvalidOperationException>(() => _ = e.Current);
        }

        Throws<InvalidOperationException>(() => _ = default(TypeMap<int>.Enumerator).Current);
        Throws<InvalidOperationException>(() => _ = default(TypeMap.Enumerator).Current);
        Throws<InvalidOperationException>(() => _ = default(ConcurrentTypeMap<int>.Enumerator).Current);
        Throws<InvalidOperationException>(() => _ = default(ConcurrentTypeMap.Enumerator).Current);

        var map1 = new TypeMap<int>(1);
        map1.Set<int>(42);
        VerifyGeneric(map1.GetEnumerator(), map1);

        var map2 = new ConcurrentTypeMap<int>(1);
        map2.Set<int>(42);
        VerifyGeneric(map2.GetEnumerator(), map2);

        var set1 = new TypeMap(1) { 42 };
        VerifyNonGeneric(set1.GetEnumerator(), set1);

        var set2 = new ConcurrentTypeMap(1);
        set2.Set(42);
        VerifyNonGeneric(set2.GetEnumerator(), set2);
    }

    [Fact]
    public static async Task ConcurrentClearAndWriteStress()
    {
        var set = new ConcurrentTypeMap(0);
        var map = new ConcurrentTypeMap<string>(0);

        using var start = new Barrier(4);
        var tasks = new Task[4];

        for (var t = 0; t < tasks.Length; t++)
        {
            var threadId = t;
            tasks[t] = Task.Run(() =>
            {
                start.SignalAndWait();
                for (var i = 0; i < 500; i++)
                {
                    if (threadId == 0 && i % 25 == 0)
                    {
                        set.Clear();
                        map.Clear();
                    }
                    else
                    {
                        set.Set(i);
                        set.TryGetValue<int>(out _);
                        set.Set((long)i);
                        set.Contains<double>();

                        map.Set<int>("v");
                        map.GetOrAdd<long>("v2", out _);
                        map.TryGetValue<double>(out _);
                    }
                }
            }, TestContext.Current.CancellationToken);
        }

        await Task.WhenAll(tasks);

        // Writes after Clear must be visible and never lost to an orphaned atomic slot
        set.Clear();
        set.Set(123);
        True(set.TryGetValue(out int result));
        Equal(123, result);

        map.Clear();
        map.Set<int>("final");
        True(map.TryGetValue<int>(out var str));
        Equal("final", str);
    }

    private readonly record struct RefWrapper(string Value);
}