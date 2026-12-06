using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;

namespace DotNext.Linq.Expressions;

using Reflection;

/// <summary>
/// Represents access to the collection element using <see cref="System.Index"/>.
/// </summary>
public sealed class CollectionAccessExpression : CustomExpression
{
    private const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly PropertyInfo? indexer; // if null then collection is array
    private readonly PropertyInfo? count;   // if null then indexer != null because it has explicit Index parameter type

    /// <summary>
    /// Initializes a new collection access expression.
    /// </summary>
    /// <param name="collection">The expression representing collection.</param>
    /// <param name="index">The index of the element. Should be of type <see cref="System.Index"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="collection"/> doesn't provide implicit support of Index expression.</exception>
    /// <seealso href="https://docs.microsoft.com/en-us/dotnet/csharp/language-reference/proposals/csharp-8.0/ranges">Ranges and Indices</seealso>
    public CollectionAccessExpression(Expression collection, Expression index)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(index);
        if (index.Type != typeof(Index))
            throw new ArgumentException(ExceptionMessages.ExpressionTypeExpected<Index>(), nameof(index));
        var resolved = false;
        if (collection.Type.IsSZArray)
        {
            indexer = count = null;
            resolved = true;
        }
        else
        {
            PropertyInfo? intIndexer = null;
            foreach (var candidate in GetIndexers(collection.Type))
            {
                var parameters = candidate.GetIndexParameters();
                if (parameters.Length != 1)
                    continue;

                var firstParam = parameters[0].ParameterType;
                if (firstParam == typeof(Index))
                {
                    count = null;
                    indexer = candidate;
                    resolved = true;
                    break;
                }

                if (firstParam == typeof(int) && intIndexer is null)
                {
                    intIndexer = candidate;
                }
            }

            if (!resolved && intIndexer is not null && GetCountProperty(collection.Type) is { } countProperty)
            {
                count = countProperty;
                indexer = intIndexer;
                resolved = true;
            }
        }

        Index = resolved ? index : throw new ArgumentException(ExceptionMessages.CollectionExpected(collection.Type), nameof(collection));
        Collection = collection;
    }

    internal static PropertyInfo? GetCountProperty(Type collection)
    {
        var intType = typeof(int);
        foreach (var lookup in collection.GetBaseTypes(includeTopLevel: true, includeInterfaces: collection.IsInterface))
        {
            if (GetProperty(lookup, "Length") is { } lengthProperty)
                return lengthProperty;

            if (GetProperty(lookup, "Count") is { } countProperty)
                return countProperty;
        }

        return null;

        PropertyInfo? GetProperty(Type lookup, string name)
            => lookup.GetProperty(name, PublicInstance, binder: null, returnType: null, types: Type.EmptyTypes, modifiers: null) is { GetMethod: not null } property
                && property.PropertyType == intType
                ? property
                : null;
    }

    private static IEnumerable<PropertyInfo> GetIndexers(Type collection)
    {
        foreach (var lookup in collection.GetBaseTypes(includeTopLevel: true, includeInterfaces: collection.IsInterface))
        {
            if (lookup.GetCustomAttribute<DefaultMemberAttribute>(inherit: true) is not { MemberName: { } memberName })
                continue;

            foreach (var property in lookup.GetProperties(PublicInstance))
            {
                if (property.Name == memberName && property.GetMethod is not null)
                    yield return property;
            }
        }
    }

    /// <summary>
    /// Gets the index of the collection element.
    /// </summary>
    /// <value>The index of the item.</value>
    public Expression Index { get; }

    /// <summary>
    /// Gets the collection.
    /// </summary>
    /// <value>The collection.</value>
    public Expression Collection { get; }

    /// <summary>
    /// Gets the type of the collection element.
    /// </summary>
    public override Type Type
    {
        get
        {
            var result = indexer?.PropertyType ?? Collection.Type.GetElementType();
            Debug.Assert(result is not null);
            return result;
        }
    }

    private static Expression ArrayAccess(Expression array, Expression index)
        => ArrayIndex(array, ItemIndexExpression.GetOffset(index, ArrayLength(array)));

    private static Expression GetOffset(Expression collection, PropertyInfo count, Expression index)
        => ItemIndexExpression.GetOffset(index, Property(collection, count));

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        Expression temp;
        ParameterExpression? tempVar;
        if (Collection is ParameterExpression or ConstantExpression
            || (indexer is not null && count is null)
            || Index is ItemIndexExpression { IsFromEnd: false })
        {
            temp = Collection;
            tempVar = null;
        }
        else
        {
            tempVar = Variable(Collection.Type);
            temp = tempVar;
        }

        Expression result;
        if (indexer is null)
            result = ArrayAccess(temp, Index);
        else if (count is null)
            result = MakeIndex(temp, indexer, [Index]);
        else
            result = MakeIndex(temp, indexer, [GetOffset(temp, count, Index)]);

        return tempVar is null ? result : Block(Type, [tempVar], Assign(tempVar, Collection), result);
    }

    /// <summary>
    /// Visit children expressions.
    /// </summary>
    /// <param name="visitor">Expression visitor.</param>
    /// <returns>Potentially modified expression if one of children expressions is modified during visit.</returns>
    protected override CollectionAccessExpression VisitChildren(ExpressionVisitor visitor)
    {
        var index = visitor.Visit(Index);
        var collection = visitor.Visit(Collection);
        return ReferenceEquals(index, Index) && ReferenceEquals(collection, Collection) ? this : new(collection, index);
    }
}