using System.Linq.Expressions;

namespace DotNext.Linq.Expressions;

using Collections.Generic;
using static Reflection.TypeExtensions;

/// <summary>
/// Represents expression that is protected by null check, e.g. safe navigation operator (?. in C#).
/// </summary>
public sealed class NullSafetyExpression : CustomExpression
{
    private readonly BinaryExpression? assignment;
    private readonly bool alwaysNotNull;

    private NullSafetyExpression(ParameterExpression target, BinaryExpression? assignment, bool alwaysNotNull, Expression body)
    {
        Target = target;
        this.assignment = assignment;
        this.alwaysNotNull = alwaysNotNull;
        Body = body;
    }

    private NullSafetyExpression(Expression target)
    {
        if (target.Type is { IsPointer: true } or { IsByRefLike: true } or { IsVoid: true })
            throw new NotSupportedException(ExceptionMessages.UnsupportedSafeNavigationType(target.Type));

        alwaysNotNull = target.Type.IsValueType && Nullable.GetUnderlyingType(target.Type) is null && Optional.GetUnderlyingType(target.Type) is null;
        if (target is ParameterExpression variable)
        {
            assignment = null;
            Target = variable;
        }
        else
        {
            assignment = Assign(Target = Variable(target.Type, "tmp"), target);
        }
    }

    /// <summary>
    /// Creates a new safe navigation expression.
    /// </summary>
    /// <param name="target">The expression that is guarded by <see langword="null"/> check.</param>
    /// <param name="body">The body to be executed if <paramref name="target"/> is not <see langword="null"/>. </param>
    /// <returns>The expression representing safe navigation.</returns>
    public static NullSafetyExpression Create(Expression target, Func<ParameterExpression, Expression> body)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(body);

        var result = new NullSafetyExpression(target);
        result.Body = body(result.Target);
        return result;
    }

    /// <summary>
    /// Gets expression augmented by <see langword="null"/> check.
    /// </summary>
    public ParameterExpression Target
    {
        get;
    }

    /// <summary>
    /// Gets the body to be executed if <see cref="Target"/> is not <see langword="null"/>.
    /// </summary>
    public Expression Body
    {
        get => field ?? Empty();
        private set;
    }

    /// <summary>
    /// Gets type of this expression.
    /// </summary>
    public override Type Type =>
        alwaysNotNull || Body.Type is { IsValueType: false } or { IsByRefLike: true } or { IsVoid: true } ||
        Nullable.GetUnderlyingType(Body.Type) is not null || Optional.GetUnderlyingType(Body.Type) is not null
            ? Body.Type
            : typeof(Nullable<>).MakeGenericType(Body.Type);

    /// <summary>
    /// Reconstructs expression with a new body.
    /// </summary>
    /// <param name="body">The new body of this expression.</param>
    /// <returns>Updated expression.</returns>
    public NullSafetyExpression Update(Expression body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ReferenceEquals(body, Body) ? this : new(Target, assignment, alwaysNotNull, body);
    }

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        // fast path, Target is value type that cannot be null
        if (alwaysNotNull)
        {
            return assignment is null ?
                Body :
                Block(Body.Type, IReadOnlyList<ParameterExpression>.Singleton(Target), assignment, Body);
        }

        if (Body.Type.IsVoid)
        {
            var ifThen = IfThen(Target.IsNotNull, Body);
            return assignment is null ?
                ifThen :
                Block(typeof(void), IReadOnlyList<ParameterExpression>.Singleton(Target), assignment, ifThen);
        }

        var body = Body.Type == Type ? Body : Convert(Body, Type);
        var conditional = Condition(Target.IsNotNull, body, Default(body.Type));
        return assignment is null
            ? conditional
            : Block(body.Type, IReadOnlyList<ParameterExpression>.Singleton(Target), assignment, conditional);
    }
}