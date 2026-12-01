using System.Linq.Expressions;

namespace DotNext.Linq.Expressions;

using static Reflection.TypeExtensions;
using Runtime.CompilerServices;
using Threading.Tasks;

/// <summary>
/// Represents return from asynchronous lambda function.
/// </summary>
/// <remarks>
/// This expression turns async state machine into final state.
/// </remarks>
/// <seealso cref="Metaprogramming.CodeGenerator.AsyncLambda{D}(Action{Metaprogramming.LambdaContext})"/>
public sealed class AsyncResultExpression : CustomExpression
{
    private readonly TaskType taskType;

    internal AsyncResultExpression(Expression? result, TaskType taskType)
    {
        this.taskType = taskType;
        AsyncResult = result ?? Default(taskType.ResultType);
    }

    internal AsyncResultExpression(TaskType taskType)
        : this(null, taskType)
    {
    }

    /// <summary>
    /// Constructs non-void return from asynchronous lambda function.
    /// </summary>
    /// <param name="result">An expression representing result to be returned from asynchronous lambda function.</param>
    /// <param name="valueTask"><see langword="true"/>, to represent the result as <see cref="ValueTask"/> or <see cref="ValueTask{TResult}"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    public AsyncResultExpression(Expression result, bool valueTask)
    {
        ArgumentNullException.ThrowIfNull(result);
        AsyncResult = result;
        taskType = new TaskType(result.Type, valueTask);
    }

    /// <summary>
    /// Constructs void return from asynchronous lambda function.
    /// </summary>
    /// <param name="valueTask"><see langword="true"/>, to represent the result as <see cref="ValueTask"/>.</param>
    public AsyncResultExpression(bool valueTask)
        : this(Empty(), valueTask)
    {
    }

    /// <summary>
    /// An expression representing result to be returned from asynchronous lambda function.
    /// </summary>
    public Expression AsyncResult { get; }

    /// <summary>
    /// Type of this expression.
    /// </summary>
    /// <remarks>
    /// The type of this expression is <see cref="Task"/>, <see cref="Task{TResult}"/>, <see cref="ValueTask"/> or <see cref="ValueTask{TResult}"/>.
    /// </remarks>
    public override Type Type => taskType;

    // indicates that AsyncResult cannot throw exception and cannot be changed by the subsequent code
    // (such as finally block), so it can be inlined
    internal bool IsSimpleResult
        => AsyncResult is ConstantExpression or DefaultExpression;

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        Expression completedTask, failedTask;
        var caughtException = Variable(typeof(Exception));
        if (AsyncResult.Type.IsVoid)
        {
            completedTask = Block(AsyncResult, Default(typeof(CompletedTask)));
            failedTask = typeof(CompletedTask).New([caughtException]);
        }
        else
        {
            completedTask = typeof(CompletedTask<>).MakeGenericType(AsyncResult.Type).New([AsyncResult]);
            failedTask = completedTask.Type.New([caughtException]);
        }

        return AsyncResult is ConstantExpression or DefaultExpression ?
            completedTask.Convert(taskType) :
            TryCatch(completedTask, Catch(caughtException, failedTask)).Convert(taskType);
    }

    internal Expression Reduce(ParameterExpression stateMachine, LabelTarget endOfAsyncMethod)
    {
        // if state machine is non-void then use Result property
        return stateMachine.Type.GetProperty(nameof(AsyncStateMachine<,>.Result)) is { } resultProperty
            ? Block(Property(stateMachine, resultProperty).Assign(AsyncResult), endOfAsyncMethod.Return())
            : Block(AsyncResult, stateMachine.Call(nameof(AsyncStateMachine<>.Complete)), endOfAsyncMethod.Return());
    }

    /// <summary>
    /// Visit children expressions.
    /// </summary>
    /// <param name="visitor">Expression visitor.</param>
    /// <returns>Potentially modified expression if one of children expressions is modified during visit.</returns>
    protected override AsyncResultExpression VisitChildren(ExpressionVisitor visitor)
    {
        var expression = visitor.Visit(AsyncResult);
        return ReferenceEquals(expression, AsyncResult) ? this : new(expression, taskType);
    }

    internal AsyncResultExpression Update(Expression asyncResult)
        => new(asyncResult, taskType);
}