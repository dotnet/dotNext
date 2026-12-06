using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;

namespace DotNext.Linq.Expressions;

using Runtime.CompilerServices;
using static Reflection.ValueTupleType;

/// <summary>
/// Represents access to the element of <see cref="ValueTuple"/> by its zero-based index.
/// </summary>
/// <seealso cref="TupleExpression"/>
/// <seealso cref="ValueTuple"/>
public sealed class TupleAccessExpression : CustomExpression
{
    private readonly FieldInfo[]? restFields;

    /// <summary>
    /// Initializes a new tuple element access expression.
    /// </summary>
    /// <param name="tuple">The expression of a <see cref="ValueTuple"/> type.</param>
    /// <param name="index">The zero-based index of the tuple element.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tuple"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tuple"/> is not of a <see cref="ValueTuple"/> type.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or exceeds the number of elements in <paramref name="tuple"/>.</exception>
    public TupleAccessExpression(Expression tuple, int index)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        var tupleType = tuple.Type;
        if (!tupleType.IsValueTuple)
            throw new ArgumentException(ExceptionMessages.ValueTupleExpected(tupleType), nameof(tuple));

        var restCount = index / ValueTupleBuilder.MaxTupleSize;
        var elementIndex = index % ValueTupleBuilder.MaxTupleSize;
        const BindingFlags fieldFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        if (restCount > 0)
        {
            restFields = new FieldInfo[restCount];
            for (var i = 0; i < restCount; i++)
            {
                if (tupleType.GetField(nameof(ValueTuple<,,,,,,,>.Rest), fieldFlags) is not { } restField)
                    throw new ArgumentOutOfRangeException(nameof(index));

                tupleType = restField.FieldType;
                if (!tupleType.IsValueTuple)
                    throw new ArgumentException(ExceptionMessages.ValueTupleExpected(tupleType), nameof(tuple));

                restFields[i] = restField;
            }
        }

        ElementField = tupleType.GetField(GetItemFieldName(elementIndex), fieldFlags) ?? throw new ArgumentOutOfRangeException(nameof(index));
        Tuple = tuple;
        Index = index;

        static string GetItemFieldName(int index) => index switch
        {
            0 => nameof(ValueTuple<>.Item1),
            1 => nameof(ValueTuple<,>.Item2),
            2 => nameof(ValueTuple<,,>.Item3),
            3 => nameof(ValueTuple<,,,>.Item4),
            4 => nameof(ValueTuple<,,,,>.Item5),
            5 => nameof(ValueTuple<,,,,,>.Item6),
            6 => nameof(ValueTuple<,,,,,,>.Item7),
            _ => throw new UnreachableException(),
        };
    }

    /// <summary>
    /// Gets the tuple expression.
    /// </summary>
    public Expression Tuple { get; }

    /// <summary>
    /// Gets the zero-based index of the tuple element.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the field representing the tuple element.
    /// </summary>
    public FieldInfo ElementField { get; }

    /// <summary>
    /// Gets the type of the tuple element.
    /// </summary>
    public override Type Type => ElementField.FieldType;

    /// <summary>
    /// Creates a new expression that is like this one, but using the supplied tuple expression.
    /// </summary>
    /// <param name="tuple">The new tuple expression.</param>
    /// <returns>This expression if <paramref name="tuple"/> did not change; otherwise, an updated expression.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tuple"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tuple"/> is not of a <see cref="ValueTuple"/> type.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="Index"/> exceeds the number of elements in <paramref name="tuple"/>.</exception>
    public TupleAccessExpression Update(Expression tuple)
        => ReferenceEquals(tuple, Tuple) ? this : new(tuple, Index);

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression representing the tuple field access.</returns>
    public override MemberExpression Reduce()
    {
        var result = Field(Tuple, restFields?[0] ?? ElementField);
        if (restFields is not null)
        {
            for (var i = 1; i < restFields.Length; i++)
                result = Field(result, restFields[i]);

            result = Field(result, ElementField);
        }

        return result;
    }

    /// <summary>
    /// Visit children expressions.
    /// </summary>
    /// <param name="visitor">Expression visitor.</param>
    /// <returns>Potentially modified expression if one of children expressions is modified during visit.</returns>
    protected override TupleAccessExpression VisitChildren(ExpressionVisitor visitor)
        => Update(visitor.Visit(Tuple));
}
