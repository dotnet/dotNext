using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using Debug = System.Diagnostics.Debug;
using RuntimeHelpers = System.Runtime.CompilerServices.RuntimeHelpers;

namespace DotNext.Linq.Expressions;

using static Reflection.TypeExtensions;

/// <summary>
/// Represents slice of collection using range.
/// </summary>
public sealed class SliceExpression : CustomExpression
{
    private readonly MethodInfo? slice; // if null then array
    private readonly PropertyInfo? count;   // if null then object supports Slice method with Range parameter

    /// <summary>
    /// Initializes a new slice of collection or array.
    /// </summary>
    /// <param name="collection">The collection or array.</param>
    /// <param name="range">The requested range of collection or array. Should of type <see cref="Range"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="collection"/> doesn't implement <c>Slice</c> method, <c>Length</c> or <c>Count</c> property; or <paramref name="range"/> is not of type <see cref="Range"/>.</exception>
    public SliceExpression(Expression collection, Expression range)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(range);
        if (range.Type != typeof(Range))
            throw new ArgumentException(ExceptionMessages.ExpressionTypeExpected<Range>(), nameof(range));
        var resolved = false;
        if (collection.Type.IsSZArray && !collection.Type.GetElementType()!.IsPointer)
        {
            slice = null;
            count = null;
            resolved = true;
        }
        else if (collection.Type == typeof(string))
        {
            slice = Delegate.Infer(StringExtensions.Substring).Method;
            count = null;
            resolved = true;
        }
        else
        {
            MethodInfo? intSlice = null;
            var intType = typeof(int);
            foreach (var candidate in GetSliceMethods(collection.Type))
            {
                if (candidate.IsGenericMethodDefinition)
                    continue;

                var parameters = candidate.GetParameters();
                if (parameters.Length is 1 && parameters[0].ParameterType == typeof(Range))
                {
                    count = null;
                    slice = candidate;
                    resolved = true;
                    break;
                }

                if (parameters.Length is 2 && parameters[0].ParameterType == intType && parameters[1].ParameterType == intType && intSlice is null)
                {
                    intSlice = candidate;
                }
            }

            if (!resolved && intSlice is not null && CollectionAccessExpression.GetCountProperty(collection.Type) is { } countProperty)
            {
                count = countProperty;
                slice = intSlice;
                resolved = true;
            }
        }

        Range = resolved ? range : throw new ArgumentException(ExceptionMessages.CollectionExpected(collection.Type), nameof(collection));
        Collection = collection;
    }

    private static IEnumerable<MethodInfo> GetSliceMethods(Type collection)
        => from lookup in collection.GetBaseTypes(includeTopLevel: true, includeInterfaces: collection.IsInterface)
            from method in lookup.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            where method.Name is "Slice"
            select method;

    /// <summary>
    /// Gets the type of the slice result.
    /// </summary>
    public override Type Type => slice?.ReturnType ?? Collection.Type;

    /// <summary>
    /// Gets collection.
    /// </summary>
    public Expression Collection { get; }

    /// <summary>
    /// Gets slice range.
    /// </summary>
    public Expression Range { get; }

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(RuntimeHelpers))]
    private static MethodCallExpression SubArray(Expression array, Expression range)
    {
        var subArray = typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.GetSubArray), 1, [Type.MakeGenericMethodParameter(0).MakeArrayType(), typeof(Range)]);
        Debug.Assert(subArray is not null);
        subArray = subArray.MakeGenericMethod(array.Type.GetElementType()!);
        return Call(subArray, array, range);
    }

    private static BlockExpression SubCollection(Expression collection, MethodInfo slice, PropertyInfo count, Expression range)
    {
        var offsetAndLengthCall = RangeExpression.GetOffsetAndLength(range, Property(collection, count), out var offsetAndLength, out var offsetField, out var lengthField);
        return Block([offsetAndLength], Assign(offsetAndLength, offsetAndLengthCall), Call(collection, slice, offsetField, lengthField));
    }

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        Expression temp;
        ParameterExpression? tempVar;
        if (slice is null || count is null || Collection is ParameterExpression or ConstantExpression)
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
        if (slice is null)
            result = SubArray(temp, Range);
        else if (count is null)
            result = slice.IsStatic ? Call(slice, temp, Range) : Call(temp, slice, Range);
        else
            result = SubCollection(temp, slice, count, Range);

        return tempVar is null ? result : Block(Type, [tempVar], Assign(tempVar, Collection), result);
    }

    /// <summary>
    /// Visit children expressions.
    /// </summary>
    /// <param name="visitor">Expression visitor.</param>
    /// <returns>Potentially modified expression if one of children expressions is modified during visit.</returns>
    protected override SliceExpression VisitChildren(ExpressionVisitor visitor)
    {
        var range = visitor.Visit(Range);
        var collection = visitor.Visit(Collection);

        return ReferenceEquals(range, Range) && ReferenceEquals(collection, Collection) ? this : new(collection, range);
    }
}