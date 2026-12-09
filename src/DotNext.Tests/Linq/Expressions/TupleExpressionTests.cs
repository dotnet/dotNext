using System.Linq.Expressions;
using DotNext.Metaprogramming;

namespace DotNext.Linq.Expressions;

public sealed class TupleExpressionTests : Test
{
    [Fact]
    public static void EmptyTuple()
    {
        var expr = new TupleExpression();
        Equal(typeof(ValueTuple), expr.Type);
        Empty(expr.Elements);
        True(expr.CanReduce);
        IsAssignableFrom<NewExpression>(expr.Reduce());

        var compiled = Expression.Lambda<Func<ValueTuple>>(expr).Compile();
        Equal(ValueTuple.Create(), compiled());
    }

    [Fact]
    public static void SingleElementTuple()
    {
        var expr = new TupleExpression(42.Quoted);
        Equal(typeof(ValueTuple<int>), expr.Type);
        Single(expr.Elements);
        IsAssignableFrom<NewExpression>(expr.Reduce());

        var compiled = Expression.Lambda<Func<ValueTuple<int>>>(expr).Compile();
        Equal(ValueTuple.Create(42), compiled());
    }

    [Fact]
    public static void SevenElementsTuple()
    {
        var expr = new TupleExpression(
            1.Quoted,
            "two".Quoted,
            3.0.Quoted,
            true.Quoted,
            'e'.Quoted,
            6L.Quoted,
            7m.Quoted);

        Equal(typeof(ValueTuple<int, string, double, bool, char, long, decimal>), expr.Type);
        Equal(7, expr.Elements.Count);

        var compiled = Expression.Lambda<Func<(int, string, double, bool, char, long, decimal)>>(expr).Compile();
        Equal((1, "two", 3.0, true, 'e', 6L, 7m), compiled());
    }

    [Fact]
    public static void EightElementsTuple()
    {
        var expr = new TupleExpression(
            1.Quoted,
            2.Quoted,
            3.Quoted,
            4.Quoted,
            5.Quoted,
            6.Quoted,
            7.Quoted,
            "eight".Quoted);

        Equal(typeof(ValueTuple<int, int, int, int, int, int, int, ValueTuple<string>>), expr.Type);
        Equal(8, expr.Elements.Count);

        var compiled = Expression.Lambda<Func<(int, int, int, int, int, int, int, string)>>(expr).Compile();
        Equal((1, 2, 3, 4, 5, 6, 7, "eight"), compiled());
    }

    [Fact]
    public static void FifteenElementsTuple()
    {
        var elements = Enumerable.Range(1, 15).Select(static i => i.Quoted);
        var expr = new TupleExpression(elements);

        Equal(15, expr.Elements.Count);
        Equal(typeof(ValueTuple<,,,,,,,>), expr.Type.GetGenericTypeDefinition());

        var compiled = Expression.Lambda<Func<(int, int, int, int, int, int, int, int, int, int, int, int, int, int, int)>>(expr).Compile();
        Equal((1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15), compiled());
    }

    [Fact]
    public static void ConstructFromArrayAndCollectionExpression()
    {
        Expression[] array = [10.Quoted, "abc".Quoted];
        var fromArray = new TupleExpression(array);
        var fromCollectionExpr = new TupleExpression([10.Quoted, "abc".Quoted]);

        Equal(typeof((int, string)), fromArray.Type);
        Equal(typeof((int, string)), fromCollectionExpr.Type);

        // Mutating original array must not affect TupleExpression
        array[0] = 99.Quoted;
        Equal(10, ((ConstantExpression)fromArray.Elements[0]).Value);
    }

    [Fact]
    public static void VisitAndUpdate()
    {
        var param = Expression.Parameter(typeof(int), "x");
        var hello = "hello".Quoted;
        var expr = new TupleExpression(param, hello);

        Same(expr, expr.Update(param, hello));
        NotSame(expr, expr.Update(param, "hello".Quoted));
        Same(expr, new IdentityVisitor().Visit(expr));

        var lambda = CodeGenerator.Lambda<Func<int, (int, string)>>((ctx, _) =>
        {
            var replaced = new ReplaceParamVisitor(param, ctx[0]).Visit(expr);
            CodeGenerator.Return(replaced);
        }).Compile();

        Equal((123, "hello"), lambda(123));

        var updated = expr.Update(1.Quoted, 2L.Quoted, 3.0.Quoted);
        Equal(typeof((int, long, double)), updated.Type);
    }

    [Fact]
    public static void ArgumentValidation()
    {
        Throws<ArgumentNullException>(static () => new TupleExpression((IEnumerable<Expression>)null!));
        Throws<ArgumentException>(static () => new TupleExpression(Expression.Empty()));
        Throws<ArgumentException>(static () => new TupleExpression(typeof(Span<int>).DefaultExpr));
        Throws<ArgumentException>(static () => new TupleExpression(typeof(int).MakeByRefType().DefaultExpr));
    }

    private sealed class IdentityVisitor : ExpressionVisitor
    {
    }

    private sealed class ReplaceParamVisitor(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => ReferenceEquals(node, from) ? to : base.VisitParameter(node);
    }
}
