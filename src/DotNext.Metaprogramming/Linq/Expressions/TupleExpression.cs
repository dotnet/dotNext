using System.Linq.Expressions;
using System.Reflection;

namespace DotNext.Linq.Expressions;

using Runtime.CompilerServices;

/// <summary>
/// Represents value tuple construction expression.
/// </summary>
/// <seealso cref="ValueTuple"/>
/// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/value-tuples">Value tuples</seealso>
public sealed class TupleExpression : CustomExpression
{
    private readonly Expression[] elements;

    private TupleExpression(Expression[] elements, Type type)
    {
        this.elements = elements;
        Type = type;
    }

    /// <summary>
    /// Initializes a new tuple expression.
    /// </summary>
    /// <param name="elements">The tuple elements.</param>
    /// <exception cref="ArgumentException">One of the elements cannot be used as a tuple item type.</exception>
    public TupleExpression(params ReadOnlySpan<Expression> elements)
    {
        if (elements.IsEmpty)
        {
            this.elements = [];
            Type = typeof(ValueTuple);
            return;
        }

        var copy = new Expression[elements.Length];
        var builder = new ValueTupleBuilder();
        for (var i = 0; i < elements.Length; i++)
        {
            var element = elements[i];
            builder.Add(element.Type);
            copy[i] = element;
        }

        this.elements = copy;
        Type = builder.Build();
    }

    /// <summary>
    /// Initializes a new tuple expression.
    /// </summary>
    /// <param name="elements">The tuple elements.</param>
    /// <exception cref="ArgumentNullException"><paramref name="elements"/> or one of its elements is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One of the elements cannot be used as a tuple item type.</exception>
    public TupleExpression(IEnumerable<Expression> elements)
        : this([.. elements])
    {
    }

    /// <summary>
    /// Gets the type of this expression.
    /// </summary>
    public override Type Type { get; }

    /// <summary>
    /// Gets the elements of the tuple.
    /// </summary>
    public IReadOnlyList<Expression> Elements => elements;

    /// <summary>
    /// Creates a new expression that is like this one, but using the supplied elements.
    /// </summary>
    /// <param name="elements">The tuple elements for the updated expression.</param>
    /// <returns>This expression if no elements changed, or an expression with the updated elements.</returns>
    /// <exception cref="ArgumentNullException">One of the elements is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One of the elements cannot be used as a tuple item type.</exception>
    public TupleExpression Update(params ReadOnlySpan<Expression> elements)
    {
        bool changed;
        if (elements.Length == this.elements.Length)
        {
            changed = false;
            for (var i = 0; i < elements.Length; i++)
            {
                if (!ReferenceEquals(elements[i], this.elements[i]))
                {
                    changed = true;
                    break;
                }
            }
        }
        else
        {
            changed = true;
        }

        return changed ? new(elements) : this;
    }

    /// <inheritdoc/>
    public override Expression Reduce() => Reduce(Type, elements);

    private static NewExpression Reduce(Type tupleType, ReadOnlySpan<Expression> elements)
    {
        if (elements.IsEmpty)
            return New(tupleType);

        var ctor = tupleType
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .First();

        if (elements.Length <= ValueTupleBuilder.MaxTupleSize)
            return New(ctor, elements.ToArray());

        var rest = Reduce(tupleType.GetGenericArguments()[ValueTupleBuilder.MaxTupleSize], elements.Slice(ValueTupleBuilder.MaxTupleSize));
        return New(ctor, elements[0], elements[1], elements[2], elements[3], elements[4], elements[5], elements[6], rest);
    }

    /// <summary>
    /// Visit children expressions.
    /// </summary>
    /// <param name="visitor">Expression visitor.</param>
    /// <returns>Potentially modified expression if one of children expressions is modified during visit.</returns>
    protected override TupleExpression VisitChildren(ExpressionVisitor visitor)
    {
        var updated = default(Expression[]);
        var builder = new ValueTupleBuilder();
        for (var i = 0; i < elements.Length; i++)
        {
            var oldItem = elements[i];
            var newItem = visitor.Visit(oldItem);
            if (!ReferenceEquals(oldItem, newItem))
            {
                ArgumentNullException.ThrowIfNull(newItem);
                if (updated is null)
                {
                    updated = new Expression[elements.Length];
                    for (var j = 0; j < i; j++)
                    {
                        var item = elements[j];
                        updated[j] = item;
                        builder.Add(item.Type);
                    }
                }
            }

            if (updated is not null)
            {
                updated[i] = newItem;
                builder.Add(newItem.Type);
            }
        }

        return updated is null ? this : new(updated, builder.Build());
    }
}