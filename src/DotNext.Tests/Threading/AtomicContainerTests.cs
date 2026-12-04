using System.Runtime.CompilerServices;

namespace DotNext.Threading;

public sealed class AtomicContainerTests : Test
{
    [Fact]
    public static void ReadWrite()
    {
        var container = new Atomic<Guid>();
        var value = Guid.NewGuid();
        container.Value = value;
        Equal(value, container.Value);
    }

    [Fact]
    public static void CompareExchangeAliasedExpected()
    {
        var container = new Atomic<decimal> { Value = 10M };
        var value = 43M;
        False(container.CompareExchange(100M, in value, out value));
        Equal(10M, value);
        Equal(10M, container.Value);
    }

    [Fact]
    public static void CompareExchangeAliasedUpdate()
    {
        var container = new Atomic<decimal> { Value = 10M };
        var value = 20M;
        True(container.CompareExchange(in value, 10M, out value));
        Equal(10M, value);
        Equal(20M, container.Value);
    }

    [Fact]
    public static void ExchangeAliased()
    {
        var container = new Atomic<decimal> { Value = 10M };
        var value = 20M;
        container.Exchange(in value, out value);
        Equal(10M, value);
        Equal(20M, container.Value);
    }

    [Fact]
    public static void GetAndAccumulateAliased()
    {
        var container = new Atomic<decimal> { Value = 10M };
        var value = 5M;
        container.GetAndAccumulate(in value, static (ref current, in x) => current += x, out value);
        Equal(10M, value);
        Equal(15M, container.Value);
    }

    [Fact]
    public static void AtomicExchange()
    {
        var container = new Atomic<Guid>();
        Equal(Guid.Empty, container.Value);

        container.Exchange(Guid.NewGuid(), out var value);
        Equal(Guid.Empty, value);
        NotEqual(Guid.Empty, container.Value);
    }

    [Fact]
    public static void AtomicUpdate()
    {
        static void Update(ref decimal value) => value = 42M;

        var container = new Atomic<decimal>() { Value = 1M };
        container.GetAndUpdate(Update, out var value);
        Equal(1M, value);
        Equal(42M, container.Value);
        container.Value = 0M;
        container.UpdateAndGet(Update, out value);
        Equal(42M, value);
        Equal(42M, container.Value);
    }

    [Fact]
    public static void CompareAndSet()
    {
        var container = new Atomic<Guid>();
        True(container.CompareAndSet(Guid.Empty, Guid.NewGuid()));
        NotEqual(Guid.Empty, container.Value);
        False(container.CompareAndSet(Guid.Empty, Guid.NewGuid()));
        False(container.CompareAndSet(static (x, y) => x == y, Guid.Empty, Guid.NewGuid()));
        NotEqual(Guid.Empty, container.Value);
    }

    private static void Add(ref decimal current, in decimal value) => current += value;

    [Fact]
    public static void Accumulation()
    {
        var container = new Atomic<decimal>();
        container.GetAndAccumulate(10M, Add, out var value);
        Equal(decimal.Zero, value);
        Equal(10M, container.Value);
        value = 42M;
        container.Swap(ref value);
        Equal(10M, value);
        Equal(42M, container.Value);
        container.AccumulateAndGet(1M, Add, out value);
        Equal(43M, value);
        Equal(43M, container.Value);
    }

    [Fact]
    public static void Cloning()
    {
        ICloneable container = new Atomic<decimal> { Value = 42M };
        IStrongBox clone = container.Clone() as IStrongBox;
        NotNull(clone);
        Equal(42M, clone.Value);
        clone.Value = 2M;
        Equal(2M, clone.Value);
    }

    [Fact]
    public static void Exchange()
    {
        var container = new Atomic<decimal> { Value = 42M };
        False(container.CompareExchange(10M, 43M, out var value));
        False(container.CompareExchange(static (x, y) => x == y, 10M, 43M, out _));
        Equal(42M, value);
        Equal(42M, container.Value);
    }

    [Fact]
    public static void StringConversion()
    {
        var container = new Atomic<decimal> { Value = 42M };
        Equal(42M.ToString(), container.ToString());
    }

    [Fact]
    public static void SwapValues()
    {
        var x = new Atomic<int> { Value = 42 };
        var y = new Atomic<int> { Value = 43 };

        Equal(42, x.Value);
        Equal(43, y.Value);

        x.Swap(ref y);
        Equal(43, x.Value);
        Equal(42, y.Value);
    }

    [Fact]
    public static void TryUpdateValue()
    {
        var x = new Atomic<decimal> { Value = 42 };
        True(x.TryUpdate(static (x, y) => x == y, 42M, 43M));
        False(x.TryUpdate(42M, 43M));
    }

    [Fact]
    public static void OptionalValue()
    {
        var atomic = new Atomic<Optional<int>>();
        True(atomic.IsUndefined);

        True(atomic.TrySet(42));
        False(atomic.IsUndefined);

        Equal(42, atomic.GetOrSet(43, out var isSet));
        False(isSet);
        
        atomic.Clear();
        Equal(42, atomic.GetOrSet(42, out isSet));
        True(isSet);
    }

    [Fact]
    public static void WriteLockScope()
    {
        var atomic = new Atomic<long>();
        False(atomic.IsWriteLockHeld);
        var scope = atomic.EnterLock();
        try
        {
            True(atomic.IsWriteLockHeld);
            True(scope.IsValid);
            scope.Value = 42L;
        }
        finally
        {
            scope.Dispose();
        }

        False(scope.IsValid);
        False(atomic.IsWriteLockHeld);
        Equal(42L, atomic.Value);
    }

    [Fact]
    public static void WriteLockScopeDoubleDispose()
    {
        var atomic = new Atomic<long>();
        var scope1 = atomic.EnterLock();
        var scope1Copy = scope1;
        True(scope1.IsValid);
        True(scope1Copy.IsValid);
        scope1.Value = 42L;
        scope1Copy.Dispose();
        False(scope1.IsValid);
        False(scope1Copy.IsValid);
        False(atomic.IsWriteLockHeld);

        using (var scope2 = atomic.EnterLock())
        {
            True(atomic.IsWriteLockHeld);
            True(scope2.IsValid);
            False(scope1.IsValid);
            scope1.Dispose();
            True(atomic.IsWriteLockHeld);
            True(scope2.IsValid);
            scope2.Value = 43L;
        }

        False(atomic.IsWriteLockHeld);
        Equal(43L, atomic.Value);

        Atomic<long>.WriteLockScope empty = default;
        False(empty.IsValid);
        empty.Dispose();
    }

    [Fact]
    public static void ReadField()
    {
        var atomic = new Atomic<Point> { Value = new() { X = 10L, Y = 20L } };
        Equal(10L, atomic.Read<long, XReference>());
        Equal(20L, atomic.Read<long, YReference>());
    }

    private struct XReference : Atomic<Point>.IFieldReference<long>
    {
        static ref readonly long Atomic<Point>.IFieldReference<long>.GetReference(in Point value)
            => ref value.X;
    }
    
    private struct YReference : Atomic<Point>.IFieldReference<long>
    {
        static ref readonly long Atomic<Point>.IFieldReference<long>.GetReference(in Point value)
            => ref value.Y;
    }
}