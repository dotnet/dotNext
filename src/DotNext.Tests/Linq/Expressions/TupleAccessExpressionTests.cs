using System.Linq.Expressions;
using DotNext.Metaprogramming;

namespace DotNext.Linq.Expressions;

public sealed class TupleAccessExpressionTests : Test
{
    [Fact]
    public static void SimpleTupleAccess()
    {
        var param = Expression.Parameter(typeof((int, string, double)));

        var first = new TupleAccessExpression(param, 0);
        Equal(typeof(int), first.Type);
        Equal(0, first.Index);
        Same(param, first.Tuple);
        Equal(nameof(ValueTuple<>.Item1), first.ElementField.Name);
        True(first.CanReduce);
        IsAssignableFrom<MemberExpression>(first.Reduce());

        var second = new TupleAccessExpression(param, 1);
        Equal(typeof(string), second.Type);
        Equal(nameof(ValueTuple<,>.Item2), second.ElementField.Name);

        var third = new TupleAccessExpression(param, 2);
        Equal(typeof(double), third.Type);
        Equal(nameof(ValueTuple<,,>.Item3), third.ElementField.Name);

        var lambda = Expression.Lambda<Func<(int, string, double), string>>(second, param).Compile();
        Equal("hello", lambda((42, "hello", 3.14)));
    }

    [Fact]
    public static void SevenElementsAccess()
    {
        var param = Expression.Parameter(typeof((int, int, int, int, int, int, string)));
        var seventh = new TupleAccessExpression(param, 6);

        Equal(typeof(string), seventh.Type);
        Equal(nameof(ValueTuple<,,,,,,>.Item7), seventh.ElementField.Name);
        IsAssignableFrom<MemberExpression>(seventh.Reduce());

        var lambda = Expression.Lambda<Func<(int, int, int, int, int, int, string), string>>(seventh, param).Compile();
        Equal("seventh", lambda((1, 2, 3, 4, 5, 6, "seventh")));
    }

    [Fact]
    public static void EightAndMoreElementsAccess()
    {
        var tuple = new TupleExpression(Enumerable.Range(1, 15).Select(static i => i.Quoted));
        var param = Expression.Parameter(tuple.Type);

        var eighth = new TupleAccessExpression(param, 7);
        Equal(typeof(int), eighth.Type);
        Equal(nameof(ValueTuple<>.Item1), eighth.ElementField.Name);
        IsAssignableFrom<MemberExpression>(eighth.Reduce());

        var fifteenth = new TupleAccessExpression(param, 14);
        Equal(typeof(int), fifteenth.Type);
        Equal(nameof(ValueTuple<>.Item1), fifteenth.ElementField.Name);
        IsAssignableFrom<MemberExpression>(fifteenth.Reduce());

        // Access directly on TupleExpression (rvalue)
        var rvalueAccess = new TupleAccessExpression(tuple, 13);
        Equal(typeof(int), rvalueAccess.Type);
        Equal(nameof(ValueTuple<,,,,,,>.Item7), rvalueAccess.ElementField.Name);
        var rvalueLambda = Expression.Lambda<Func<int>>(rvalueAccess).Compile();
        Equal(14, rvalueLambda());

        var lambda15 = Expression.Lambda<Func<(int, int, int, int, int, int, int, int, int, int, int, int, int, int, int), int>>(fifteenth, param).Compile();
        Equal(15, lambda15((1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15)));
    }

    [Fact]
    public static void AssignTupleFieldThroughReducedExpression()
    {
        var param = Expression.Parameter(typeof((int, int, int, int, int, int, int, string)));
        var access = new TupleAccessExpression(param, 7);

        var lambda = CodeGenerator.Lambda<Func<(int, int, int, int, int, int, int, string), string>>((ctx, _) =>
        {
            var local = CodeGenerator.DeclareVariable("t", ctx[0]);
            var field = (MemberExpression)new TupleAccessExpression(local, 7).Reduce();
            CodeGenerator.Assign(field, "updated".Quoted);
            CodeGenerator.Return(new TupleAccessExpression(local, 7));
        }).Compile();

        Equal("updated", lambda((1, 2, 3, 4, 5, 6, 7, "initial")));
    }

    [Fact]
    public static void VisitAndUpdate()
    {
        var param = Expression.Parameter(typeof((int, string)));
        var expr = new TupleAccessExpression(param, 1);

        Same(expr, expr.Update(param));
        Same(expr, new IdentityVisitor().Visit(expr));

        var lambda = CodeGenerator.Lambda<Func<(int, string), string>>((ctx, _) =>
        {
            var replaced = new ReplaceParamVisitor(param, ctx[0]).Visit(expr);
            CodeGenerator.Return(replaced);
        }).Compile();

        Equal("world", lambda((1, "world")));
    }

    [Fact]
    public static void ArgumentValidation()
    {
        Throws<ArgumentNullException>(static () => new TupleAccessExpression(null!, 0));
        Throws<ArgumentOutOfRangeException>(static () => new TupleAccessExpression(ValueTuple.Create().Quoted, -1));
        Throws<ArgumentOutOfRangeException>(static () => new TupleAccessExpression(ValueTuple.Create().Quoted, 0));
        Throws<ArgumentOutOfRangeException>(static () => new TupleAccessExpression((1, 2).Quoted, 2));
        Throws<ArgumentOutOfRangeException>(static () => new TupleAccessExpression((1, 2).Quoted, 7));
        Throws<ArgumentOutOfRangeException>(static () => new TupleAccessExpression((1, 2, 3, 4, 5, 6, 7).Quoted, 7));
        Throws<ArgumentOutOfRangeException>(static () => new TupleAccessExpression((1, 2, 3, 4, 5, 6, 7, 8).Quoted, 8));

        Throws<ArgumentException>(static () => new TupleAccessExpression(42.Quoted, 0));
        Throws<ArgumentException>(static () => new TupleAccessExpression(Tuple.Create(1, 2).Quoted, 0));
        Throws<ArgumentException>(static () => new TupleAccessExpression(new int?(1).Quoted, 0));
        Throws<ArgumentException>(static () => new TupleAccessExpression(new (int, int)?((1, 2)).Quoted, 0));
        Throws<ArgumentException>(static () => new TupleAccessExpression(default(ValueTuple<int, int, int, int, int, int, int, int>).Quoted, 7));
    }
}

file sealed class IdentityVisitor : ExpressionVisitor;

file sealed class ReplaceParamVisitor(ParameterExpression from, Expression to) : ExpressionVisitor
{
    protected override Expression VisitParameter(ParameterExpression node)
        => ReferenceEquals(node, from) ? to : base.VisitParameter(node);
}