using System.Linq.Expressions;

namespace DotNext.Linq.Expressions;

/// <summary>
/// Represents null-coalescing assignment operator.
/// </summary>
/// <seealso href="https://docs.microsoft.com/en-us/dotnet/csharp/language-reference/proposals/csharp-8.0/null-coalescing-assignment">Null-coalescing assignment.</seealso>
public sealed class NullCoalescingAssignmentExpression : CustomExpression
{
    private NullCoalescingAssignmentExpression(Expression left, Expression right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (!left.Type.IsAssignableFrom(right.Type))
            throw new ArgumentException(ExceptionMessages.ExpressionTypeExpected(left.Type), nameof(right));

        Left = left;
        Right = right;
    }

    /// <summary>
    /// Initializes a new assignment expression.
    /// </summary>
    /// <param name="left">The left operand of the assignment.</param>
    /// <param name="right">The right operand of the assignment.</param>
    /// <exception cref="ArgumentException"><paramref name="right"/> is not assignable to <paramref name="left"/>.</exception>
    public NullCoalescingAssignmentExpression(ParameterExpression left, Expression right)
        : this(left.As<Expression>(), right)
    {
    }

    /// <summary>
    /// Initializes a new assignment expression.
    /// </summary>
    /// <param name="left">The left operand of the assignment.</param>
    /// <param name="right">The right operand of the assignment.</param>
    /// <exception cref="ArgumentException"><paramref name="right"/> is not assignable to <paramref name="left"/>.</exception>
    public NullCoalescingAssignmentExpression(MemberExpression left, Expression right)
        : this(left.As<Expression>(), right)
    {
    }

    /// <summary>
    /// Initializes a new assignment expression.
    /// </summary>
    /// <param name="left">The left operand of the assignment.</param>
    /// <param name="right">The right operand of the assignment.</param>
    /// <exception cref="ArgumentException"><paramref name="right"/> is not assignable to <paramref name="left"/>.</exception>
    public NullCoalescingAssignmentExpression(IndexExpression left, Expression right)
        : this(left.As<Expression>(), right)
    {
    }

    /// <summary>
    /// Gets the left operand of the assignment operation.
    /// </summary>
    public Expression Left { get; }

    /// <summary>
    /// Gets the right operand of the assignment operation.
    /// </summary>
    public Expression Right { get; }

    /// <summary>
    /// Gets the type of this expression.
    /// </summary>
    public override Type Type => Left.Type;

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        if (Left.Type.IsValueType && Nullable.GetUnderlyingType(Left.Type) is null || Left.Type is { IsPrimitive: true } or { IsPointer: true })
            return Left;

        if (Left is ParameterExpression localVar)
            return Coalesce(localVar, Assign(localVar, Right));

        var temps = new List<ParameterExpression>();
        var statements = new List<Expression>();
        var target = Left switch
        {
            MemberExpression { Expression: { } expr } member => member.Update(Spill(expr, temps, statements)),
            IndexExpression index => SpillIndex(index, temps, statements),
            _ => Left,
        };

        localVar = Variable(Left.Type);
        temps.Add(localVar);
        statements.Add(Assign(localVar, target));
        statements.Add(Coalesce(localVar, Assign(target, Right)));
        return Block(Left.Type, temps, statements);

        static Expression Spill(Expression expr, List<ParameterExpression> temps, List<Expression> statements)
        {
            if (expr is ParameterExpression or ConstantExpression)
                return expr;

            var temp = Variable(expr.Type);
            temps.Add(temp);
            statements.Add(Assign(temp, expr));
            return temp;
        }

        static IndexExpression SpillIndex(IndexExpression index, List<ParameterExpression> temps, List<Expression> statements)
        {
            var obj = index.Object is null ? null! : Spill(index.Object, temps, statements);
            var args = new Expression[index.Arguments.Count];
            for (var i = 0; i < args.Length; i++)
                args[i] = Spill(index.Arguments[i], temps, statements);

            return index.Update(obj, args);
        }
    }

    /// <summary>
    /// Visit children expressions.
    /// </summary>
    /// <param name="visitor">Expression visitor.</param>
    /// <returns>Potentially modified expression if one of children expressions is modified during visit.</returns>
    protected override NullCoalescingAssignmentExpression VisitChildren(ExpressionVisitor visitor)
    {
        var left = visitor.Visit(Left);
        var right = visitor.Visit(Right);
        return ReferenceEquals(left, Left) && ReferenceEquals(right, Right) ? this : new(left, right);
    }
}