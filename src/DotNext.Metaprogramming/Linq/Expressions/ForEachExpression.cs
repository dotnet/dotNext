using System.Collections;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;

namespace DotNext.Linq.Expressions;

using Collections.Generic;
using Reflection;

/// <summary>
/// Represents iteration over collection elements as expression.
/// </summary>
/// <seealso href="https://docs.microsoft.com/en-us/dotnet/csharp/language-reference/keywords/foreach-in">foreach Statement</seealso>
public sealed class ForEachExpression : CustomExpression, ILoopLabels
{
    private const string EnumeratorVarName = "enumerator";
    private const string BreakLabelName = "break";
    private const string ContinueLabelName = "continue";

    /// <summary>
    /// Represents constructor of iteration over collection elements.
    /// </summary>
    /// <param name="current">An expression representing current collection item in the iteration.</param>
    /// <param name="continueLabel">A label that can be used to produce <see cref="Expression.Continue(LabelTarget)"/> expression.</param>
    /// <param name="breakLabel">A label that can be used to produce <see cref="Expression.Break(LabelTarget)"/> expression.</param>
    /// <returns>The constructed loop body.</returns>
    public delegate Expression Statement(MemberExpression current, LabelTarget continueLabel, LabelTarget breakLabel);

    private readonly ParameterExpression enumeratorVar;
    private readonly BinaryExpression enumeratorAssignment;
    private readonly MethodCallExpression moveNextCall;
    private readonly bool? configureAwait;  // null for synchronous expression

    // for synchronous collection
    internal ForEachExpression(Expression collection, LabelTarget? continueLabel = null, LabelTarget? breakLabel = null)
    {
        collection.Type.GetItemType(out var enumerable);
        const string getEnumeratorMethod = nameof(IEnumerable.GetEnumerator);
        MethodCallExpression getEnumerator;

        if (enumerable is null)
        {
            var method = collection.Type.GetMethod(getEnumeratorMethod, 0, BindingFlags.Public | BindingFlags.Instance, null, [], null)
                ?? throw new ArgumentException(ExceptionMessages.EnumerablePatternExpected, nameof(collection));
            getEnumerator = collection.Call(method);
            enumeratorVar = Variable(getEnumerator.Method.ReturnType, EnumeratorVarName);
            moveNextCall = Call(enumeratorVar, nameof(IEnumerator.MoveNext), []);
        }
        else
        {
            getEnumerator = collection.Call(enumerable, getEnumeratorMethod);
            enumeratorVar = Variable(getEnumerator.Method.ReturnType, EnumeratorVarName);

            // enumerator.MoveNext()
            moveNextCall = enumeratorVar.Call(typeof(IEnumerator), nameof(IEnumerator.MoveNext));
        }

        // enumerator = enumerable.GetEnumerator();
        enumeratorAssignment = Assign(enumeratorVar, getEnumerator);
        Element = Property(enumeratorVar, nameof(IEnumerator.Current));
        BreakLabel = breakLabel ?? Label(typeof(void), BreakLabelName);
        ContinueLabel = continueLabel ?? Label(typeof(void), ContinueLabelName);
    }

    // for asynchronous collection
    internal ForEachExpression(Expression collection, Expression cancellationToken, bool configureAwait, LabelTarget? continueLabel = null,
        LabelTarget? breakLabel = null)
    {
        collection.Type.GetItemType(out var enumerable);
        if (enumerable is null or { IsConstructedGenericType: false } || enumerable.GetGenericTypeDefinition() != typeof(IAsyncEnumerable<>))
            throw new ArgumentException(ExceptionMessages.AsyncEnumerableExpected, nameof(collection));
        if (cancellationToken.Type != typeof(CancellationToken))
            throw new ArgumentException(ExceptionMessages.ExpressionTypeExpected<CancellationToken>(), nameof(cancellationToken));

        this.configureAwait = configureAwait;

        // enumerator = enumerable.GetAsyncEnumerator(token);
        const string getAsyncEnumeratorMethod = nameof(IAsyncEnumerable<>.GetAsyncEnumerator);
        var getEnumerator = collection.Call(enumerable, getAsyncEnumeratorMethod, cancellationToken);
        enumeratorVar = Variable(getEnumerator.Type, EnumeratorVarName);
        enumeratorAssignment = Assign(enumeratorVar, getEnumerator);

        // discover async MoveNext
        moveNextCall = enumeratorVar.Call(nameof(IAsyncEnumerator<>.MoveNextAsync));

        Element = Property(enumeratorVar, nameof(IAsyncEnumerator<>.Current));
        BreakLabel = breakLabel ?? Label(typeof(void), BreakLabelName);
        ContinueLabel = continueLabel ?? Label(typeof(void), ContinueLabelName);
    }

    /// <summary>
    /// Creates a new loop expression.
    /// </summary>
    /// <param name="collection">The collection to iterate through.</param>
    /// <param name="body">A delegate that is used to construct the body of the loop.</param>
    /// <returns>The expression instance.</returns>
    public static ForEachExpression Create(Expression collection, Statement body)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(body);

        var result = new ForEachExpression(collection);
        result.Body = body(result.Element, result.ContinueLabel, result.BreakLabel);
        return result;
    }

    /// <summary>
    /// Creates asynchronous loop expression.
    /// </summary>
    /// <param name="collection">The collection to iterate through.</param>
    /// <param name="cancellationToken">The expression of type <see cref="CancellationToken"/>.</param>
    /// <param name="configureAwait"><see langword="true"/> to call <see cref="ValueTask.ConfigureAwait(bool)"/> with <see langword="false"/> argument when awaiting <see cref="IAsyncEnumerator{T}.MoveNextAsync"/> method.</param>
    /// <param name="body">A delegate that is used to construct the body of the loop.</param>
    /// <returns>The expression instance.</returns>
    /// <seealso cref="IAsyncEnumerable{T}"/>
    /// <seealso cref="IsAwaitable"/>
    public static ForEachExpression Create(Expression collection, Expression cancellationToken, bool configureAwait, Statement body)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(cancellationToken);
        ArgumentNullException.ThrowIfNull(body);

        var result = new ForEachExpression(collection, cancellationToken, configureAwait);
        result.Body = body(result.Element, result.ContinueLabel, result.BreakLabel);
        return result;
    }

    /// <summary>
    /// Creates a new loop expression.
    /// </summary>
    /// <param name="collection">The collection to iterate through.</param>
    /// <param name="body">The body of the loop.</param>
    /// <returns>The expression instance.</returns>
    public static ForEachExpression Create(Expression collection, Expression body)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(body);

        return new(collection) { Body = body };
    }

    /// <summary>
    /// Creates asynchronous loop expression.
    /// </summary>
    /// <param name="collection">The collection to iterate through.</param>
    /// <param name="cancellationToken">The expression of type <see cref="CancellationToken"/>.</param>
    /// <param name="configureAwait"><see langword="true"/> to call <see cref="ValueTask.ConfigureAwait(bool)"/> with <see langword="false"/> argument when awaiting <see cref="IAsyncEnumerator{T}.MoveNextAsync"/> method.</param>
    /// <param name="body">The body of the loop.</param>
    /// <returns>The expression instance.</returns>
    /// <seealso cref="IAsyncEnumerable{T}"/>
    /// <seealso cref="IsAwaitable"/>
    public static ForEachExpression Create(Expression collection, Expression cancellationToken, bool configureAwait, Expression body)
        => new(collection, cancellationToken, configureAwait) { Body = body };

    /// <summary>
    /// Indicates that this expression represents enumeration over asynchronous collection.
    /// </summary>
    public bool IsAwaitable => configureAwait.HasValue;

    /// <summary>
    /// Gets label that is used by the loop body as a break statement target.
    /// </summary>
    public LabelTarget BreakLabel { get; }

    /// <summary>
    /// Gets label that is used by the loop body as a continue statement target.
    /// </summary>
    public LabelTarget ContinueLabel { get; }

    /// <summary>
    /// Gets loop body.
    /// </summary>
    public Expression Body
    {
        get => field ?? Empty();
        internal set;
    }

    /// <summary>
    /// Gets collection element in the iteration.
    /// </summary>
    public MemberExpression Element { get; }

    /// <summary>
    /// Always returns <see cref="Void"/>.
    /// </summary>
    public override Type Type => typeof(void);

    private BlockExpression Reduce(Expression moveNextCall, Expression? disposeCall)
    {
        Expression loopBody = Condition(moveNextCall, Body, Goto(BreakLabel), Type);
        loopBody = Loop(loopBody, BreakLabel, ContinueLabel);
        Expression @finally = disposeCall is null ?
                Assign(enumeratorVar, Default(enumeratorVar.Type)) :
                Block(disposeCall, Assign(enumeratorVar, Default(enumeratorVar.Type)));
        loopBody = TryFinally(loopBody, @finally);
        return Block(Type, IReadOnlyList<ParameterExpression>.Singleton(enumeratorVar), enumeratorAssignment, loopBody);
    }

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        Expression moveNextCall = this.moveNextCall;
        Expression? disposeCall;
        MethodInfo? disposeMethod;

        if (this.configureAwait is { } configureAwait)
        {
            moveNextCall = moveNextCall.Await(configureAwait);
            disposeMethod = enumeratorVar.Type.DisposeAsyncMethod;
            Debug.Assert(disposeMethod is not null);
            disposeCall = Call(enumeratorVar, disposeMethod).Await(configureAwait);
        }
        else
        {
            disposeMethod = enumeratorVar.Type.DisposeMethod;
            disposeCall = disposeMethod is null ? null : Call(enumeratorVar, disposeMethod);
        }

        return Reduce(moveNextCall, disposeCall);
    }
}