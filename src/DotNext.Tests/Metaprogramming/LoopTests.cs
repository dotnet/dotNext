namespace DotNext.Metaprogramming;

using Linq.Expressions;
using static CodeGenerator;

public sealed class LoopTests : Test
{
    public struct CustomEnumerator
    {
        private int counter;

        public bool MoveNext()
        {
            if (counter < 4)
            {
                counter += 1;
                return true;
            }
            else
                return false;
        }

        public int Current => counter;
    }

    public sealed class CustomEnumerable
    {
        public CustomEnumerator GetEnumerator() => new();
    }

    [Fact]
    public static void CustomForEach()
    {
        var sum = Lambda<Func<CustomEnumerable, int>>((fun, result) =>
        {
            ForEach(fun[0], item =>
            {
                Assign(result, result + item);
            });
        })
        .Compile();
        Equal(10, sum(new CustomEnumerable()));
    }

    [Fact]
    public static void ArrayForEach()
    {
        var sum = Lambda<Func<long[], long>>((fun, result) =>
        {
            ForEach(fun[0], item =>
            {
                Assign(result, result + item);
            });
        })
        .Compile();
        Equal(10L, sum(new[] { 1L, 5L, 4L }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task ForEachAsync(bool configureAwait)
    {
        var sum = AsyncLambda<Func<IAsyncEnumerable<long>, Task<long>>>((fun, result) =>
        {
            AwaitForEach(fun[0], item =>
            {
                Assign(result, result + item);
            }, configureAwait: configureAwait);
        })
        .Compile();
        Equal(10L, await sum(new[] { 1L, 5L, 4L }.ToAsyncEnumerable()));
    }

    [Fact]
    public static async Task RegressionIssue46()
    {
        var result = AsyncLambda<Func<IAsyncEnumerable<char>, IAsyncEnumerable<char>, Task>>(fun =>
        {
            AwaitForEach(fun[0], ch =>
            {
                WriteLine(ch);
                AwaitForEach(fun[1], WriteLine);
            });
        }).Compile();

        var e = await ThrowsAsync<Exception>(() => result(GetData('1'), GetData('2')));
        Equal("Custom exception", e.Message);

        static async IAsyncEnumerable<char> GetData(char data)
        {
            await Task.Yield();
            yield return data;
            throw new Exception("Custom exception");
        }
    }

    [Fact]
    public static void DoWhileLoop()
    {
        var sum = Lambda<Func<long, long>>((fun, result) =>
        {
            var arg = fun[0];
            DoWhile(arg > 0L.Quoted, () =>
            {
                Assign(result, arg + result);
                Assign(arg, arg - 1L.Quoted);
            });
        })
        .Compile();
        Equal(6, sum(3));
    }

    [Fact]
    public static void ForLoop()
    {
        var sum = Lambda<Func<long, long>>((fun, result) =>
        {
            var arg = fun[0];
            For(0L.Quoted, i => i < arg, PostIncrementAssign, loopVar =>
            {
                Assign(result, result + loopVar);
            });
        })
        .Compile();
        Equal(6, sum(4));
    }

    [Fact]
    public static void FactorialUsingWhile()
    {
        var factorial = Lambda<Func<long, long>>((fun, result) =>
        {
            var arg = fun[0];
            Assign(result, 1L.Quoted);
            While(arg > 1L.Quoted, () =>
            {
                Assign(result, result * arg);
                Assign(arg, arg - 1L.Quoted);
            });
        })
        .Compile();
        Equal(6, factorial(3));
    }

    [Fact]
    public static void Factorial()
    {
        var factorial = Lambda<Func<long, long>>((fun, result) =>
        {
            var arg = fun[0];
            Assign(result, 1L.Quoted);
            Loop(() =>
            {
                If(arg > 1L.Quoted)
                    .Then(() =>
                    {
                        Assign(result, result * arg);
                        Assign(arg, arg - 1L.Quoted);
                    })
                    .Else(Break)
                .End();
            });
        })
        .Compile();
        Equal(6, factorial(3));
    }

    [Fact]
    public static void WhileUpdatePreservesLabels()
    {
        var counter = System.Linq.Expressions.Expression.Variable(typeof(int));
        var expr = WhileExpression.Create(
            counter < 10.Quoted,
            (continueLabel, breakLabel) => System.Linq.Expressions.Expression.Block(
                System.Linq.Expressions.Expression.PostIncrementAssign(counter),
                System.Linq.Expressions.Expression.IfThen(counter >= 5.Quoted, System.Linq.Expressions.Expression.Break(breakLabel)),
                System.Linq.Expressions.Expression.Continue(continueLabel)),
            checkConditionFirst: true);

        Same(expr, expr.Update(expr.Body));
        var updated = expr.Update(System.Linq.Expressions.Expression.Block(
            System.Linq.Expressions.Expression.PostIncrementAssign(counter),
            System.Linq.Expressions.Expression.IfThen(counter >= 3.Quoted, System.Linq.Expressions.Expression.Break(expr.BreakLabel)),
            System.Linq.Expressions.Expression.Continue(expr.ContinueLabel)));

        var lambda = System.Linq.Expressions.Expression.Lambda<Func<int>>(
            System.Linq.Expressions.Expression.Block([counter], System.Linq.Expressions.Expression.Assign(counter, 0.Quoted), updated, counter)).Compile();
        Equal(3, lambda());
    }

    private sealed class ExplicitAsyncEnumerable(params long[] items) : IAsyncEnumerable<long>
    {
        async IAsyncEnumerator<long> IAsyncEnumerable<long>.GetAsyncEnumerator(CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var item in items)
                yield return item;
        }
    }

    [Fact]
    public static async Task ExplicitAsyncEnumerableForEach()
    {
        var sum = AsyncLambda<Func<ExplicitAsyncEnumerable, Task<long>>>((fun, result) =>
        {
            AwaitForEach(fun[0], item =>
            {
                Assign(result, result + item);
            });
        }).Compile();

        Equal(10L, await sum(new ExplicitAsyncEnumerable(1L, 5L, 4L)));
    }
}