using System.Runtime.CompilerServices;
using System.Text;

namespace DotNext.Metaprogramming;

using Linq.Expressions;
using static CodeGenerator;

public sealed class BlockTests : Test
{
    private sealed class DisposableClass : Disposable, IAsyncDisposable
    {
        public new bool IsDisposed => base.IsDisposed;

        ValueTask IAsyncDisposable.DisposeAsync()
            => new(Task.Run(Dispose));
    }

    private struct DisposableStruct
    {
        internal readonly StrongBox<bool> Disposed;

        internal DisposableStruct(StrongBox<bool> disposedFlag)
            => Disposed = disposedFlag;

        public void Dispose() => Disposed.Value = true;
    }

    private delegate void DisposeLambda(ref DisposableStruct value);

    [Fact]
    public static void DisposableStructTest()
    {
        var lambda = Lambda<DisposeLambda>(static fun =>
        {
            Using(fun[0], () =>
            {
                InPlaceValue(42L);
            });
        })
       .Compile();
        var flag = new StrongBox<bool>(false);
        var value = new DisposableStruct(flag);
        False(flag.Value);
        lambda(ref value);
        True(flag.Value);
        Null(value.Disposed);
    }

    [Fact]
    public static void DisposableTest()
    {
        var lambda = Lambda<Func<DisposableClass, long>>(static fun =>
        {
            Using(fun[0], () =>
            {
                InPlaceValue(42L);
            });
        })
       .Compile();
        var disposable = new DisposableClass();
        False(disposable.IsDisposed);
        Equal(42L, lambda(disposable));
        True(disposable.IsDisposed);
    }

    [Fact]
    public static void WithBlockTest()
    {
        var lambda = Lambda<Func<int, int>>(static fun =>
        {
            With(fun[0] + 10.Quoted, static scopeVar =>
            {
                Assign(scopeVar, scopeVar * 2.Quoted);
            });
        })
        .Compile();
        Equal(28, lambda(4));
    }

    [Fact]
    public static void LockTest()
    {
        LockTest<object>(new());
        LockTest<Lock>(new());

        static void LockTest<T>(T obj)
            where T : class
        {
            var lambda = Lambda<Action<T, StringBuilder>>(static fun =>
                {
                    Lock(fun[0], () =>
                    {
                        Call(fun[1], nameof(StringBuilder.Append), 'a'.Quoted);
                    });
                })
                .Compile();

            var builder = new StringBuilder();
            lambda(obj, builder);
            Equal("a", builder.ToString());
        }
    }

    [Fact]
    public static void LockEnterExitVerificationTest()
    {
        var syncObj = new object();
        var monitorLambda = Lambda<Func<bool>>(fun =>
        {
            Lock(syncObj.Quoted, static syncRoot =>
            {
                Equal(typeof(object), syncRoot.Type);
                CallStatic(typeof(Monitor), nameof(Monitor.IsEntered), syncRoot);
            });
        }).Compile();

        True(monitorLambda());
        False(Monitor.IsEntered(syncObj));

        var lockObj = new Lock();
        var lockLambda = Lambda<Func<bool>>(fun =>
        {
            Lock(lockObj.Quoted, static syncRoot =>
            {
                Equal(typeof(Lock), syncRoot.Type);
                Statement(syncRoot.Property(nameof(System.Threading.Lock.IsHeldByCurrentThread)));
            });
        }).Compile();

        True(lockLambda());
        False(lockObj.IsHeldByCurrentThread);
    }

    [Fact]
    public static void LockExceptionReleasesLockTest()
    {
        var syncObj = new object();
        var monitorLambda = Lambda<Action<object>>(static fun =>
        {
            Lock(fun[0], static () => Throw<InvalidOperationException>());
        }).Compile();

        Throws<InvalidOperationException>(() => monitorLambda(syncObj));
        False(Monitor.IsEntered(syncObj));

        var lockObj = new Lock();
        var lockLambda = Lambda<Action>(fun =>
        {
            Lock(lockObj.Quoted, static () => Throw<InvalidOperationException>());
        }).Compile();

        Throws<InvalidOperationException>(lockLambda);
        False(lockObj.IsHeldByCurrentThread);
    }

    [Fact]
    public static void LockExpressionUpdateAndValidationTest()
    {
        Throws<ArgumentNullException>(static () => LockExpression.Create(null!, System.Linq.Expressions.Expression.Empty()));
        Throws<ArgumentNullException>(static () => LockExpression.Create(new object().Quoted, (LockExpression.Statement)null!));
        Throws<ArgumentException>(static () => LockExpression.Create(42.Quoted, System.Linq.Expressions.Expression.Empty()));
        Throws<ArgumentException>(static () => LockExpression.Create(System.Linq.Expressions.Expression.Parameter(typeof(int)), System.Linq.Expressions.Expression.Empty()));
        Throws<ArgumentException>(static () => LockExpression.Create(System.Linq.Expressions.Expression.Empty(), System.Linq.Expressions.Expression.Empty()));

        var lockObj = new Lock();
        var expr = LockExpression.Create(lockObj.Quoted, static syncRoot => syncRoot.Property(nameof(System.Threading.Lock.IsHeldByCurrentThread)));
        Same(expr, expr.Update(expr.Body));

        var updated = expr.Update(System.Linq.Expressions.Expression.Condition(
            expr.SyncRoot.Property(nameof(System.Threading.Lock.IsHeldByCurrentThread)),
            42.Quoted,
            0.Quoted));
        NotSame(expr, updated);
        Equal(typeof(int), updated.Type);

        var compiled = System.Linq.Expressions.Expression.Lambda<Func<int>>(updated).Compile();
        Equal(42, compiled());
        False(lockObj.IsHeldByCurrentThread);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AwaitDisposableTest(bool configureAwait)
    {
        var lambda = AsyncLambda<Func<DisposableClass, Task<long>>>((fun, result) =>
        {
            AwaitUsing(fun[0], () =>
            {
                Assign(result, 42L.Quoted);
            }, configureAwait);
        })
       .Compile();
        var disposable = new DisposableClass();
        False(disposable.IsDisposed);
        Equal(42L, await lambda(disposable));
        True(disposable.IsDisposed);
    }

    [Fact]
    public static void UsingExpressionUpdateAndNullResourceTest()
    {
        var expr = UsingExpression.Create(
            System.Linq.Expressions.Expression.New(typeof(DisposableClass)),
            static resource => resource.Property(nameof(DisposableClass.IsDisposed)));

        Same(expr, expr.Update(expr.Body));

        var updated = expr.Update(System.Linq.Expressions.Expression.Not(expr.Resource.Property(nameof(DisposableClass.IsDisposed))));
        var compiled = System.Linq.Expressions.Expression.Lambda<Func<bool>>(updated).Compile();
        True(compiled());

        var nullLambda = System.Linq.Expressions.Expression.Lambda<Action>(
            UsingExpression.Create(
                System.Linq.Expressions.Expression.Constant(null, typeof(DisposableClass)),
                System.Linq.Expressions.Expression.Empty())).Compile();
        nullLambda();
    }

    [Fact]
    public static void WithExpressionUpdateTest()
    {
        var expr = WithExpression.Create(40.Quoted, static scopeVar => scopeVar + 1.Quoted);
        Same(expr, expr.Update(expr.Body));

        var updated = expr.Update(expr.Variable + 2.Quoted);
        var compiled = System.Linq.Expressions.Expression.Lambda<Func<int>>(updated).Compile();
        Equal(42, compiled());
    }
}