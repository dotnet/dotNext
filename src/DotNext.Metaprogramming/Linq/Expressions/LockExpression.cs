using System.Linq.Expressions;
using System.Reflection;

namespace DotNext.Linq.Expressions;

using Collections.Generic;

/// <summary>
/// Represents synchronized block of code.
/// </summary>
/// <seealso href="https://docs.microsoft.com/en-us/dotnet/csharp/language-reference/keywords/lock-statement">lock Statement.</seealso>
public sealed class LockExpression : CustomExpression
{
    private static readonly MethodInfo MonitorEnterMethod;
    private static readonly MethodInfo MonitorExitMethod;
    private static readonly MethodInfo LockEnterMethod;
    private static readonly MethodInfo LockExitMethod;

    static LockExpression()
    {
        MonitorEnterMethod = new Action<object>(Monitor.Enter).Method;
        MonitorExitMethod = new Action<object>(Monitor.Exit).Method;

        var tinyLock = new Lock();
        LockEnterMethod = new Action(tinyLock.Enter).Method;
        LockExitMethod = new Action(tinyLock.Exit).Method;
    }

    /// <summary>
    /// Represents constructor of synchronized block of code.
    /// </summary>
    /// <param name="syncRoot">The variable representing monitor object.</param>
    /// <returns>The body of synchronized block of code.</returns>
    public delegate Expression Statement(ParameterExpression syncRoot);

    private readonly BinaryExpression? assignment;

    internal LockExpression(Expression syncRoot)
    {
        ArgumentNullException.ThrowIfNull(syncRoot);
        if (syncRoot.Type is { IsClass: false, IsInterface: false })
            throw new ArgumentException(ExceptionMessages.ReferenceTypeExpected(syncRoot.Type), nameof(syncRoot));

        if (syncRoot is ParameterExpression syncVar)
        {
            SyncRoot = syncVar;
        }
        else
        {
            SyncRoot = Variable(syncRoot.Type, "syncRoot");
            assignment = Assign(SyncRoot, syncRoot);
        }
    }

    private LockExpression(ParameterExpression syncRoot, BinaryExpression? assignment, Expression body)
    {
        SyncRoot = syncRoot;
        this.assignment = assignment;
        Body = body;
    }

    /// <summary>
    /// Creates a new synchronized block of code.
    /// </summary>
    /// <param name="syncRoot">The monitor object.</param>
    /// <param name="body">The delegate used to construct synchronized block of code.</param>
    /// <returns>The synchronized block of code.</returns>
    public static LockExpression Create(Expression syncRoot, Statement body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var result = new LockExpression(syncRoot);
        result.Body = body(result.SyncRoot);
        return result;
    }

    /// <summary>
    /// Creates a new synchronized block of code.
    /// </summary>
    /// <param name="syncRoot">The monitor object.</param>
    /// <param name="body">The body of the code block.</param>
    /// <returns>The synchronized block of code.</returns>
    public static LockExpression Create(Expression syncRoot, Expression body)
        => new(syncRoot) { Body = body };

    /// <summary>
    /// Represents monitor object.
    /// </summary>
    public ParameterExpression SyncRoot { get; }

    /// <summary>
    /// Gets body of the synchronized block of code.
    /// </summary>
    public Expression Body
    {
        get => field ??= Empty();
        internal set;
    }

    /// <summary>
    /// Gets type of this expression.
    /// </summary>
    public override Type Type => Body.Type;

    /// <summary>
    /// Reconstructs synchronized block of code with a new body.
    /// </summary>
    /// <param name="body">The new body of the synchronized block of code.</param>
    /// <returns>Updated expression.</returns>
    public LockExpression Update(Expression body)
        => ReferenceEquals(body, Body) ? this : new(SyncRoot, assignment, body);

    /// <summary>
    /// Translates this expression into predefined set of expressions
    /// using Lowering technique.
    /// </summary>
    /// <returns>Translated expression.</returns>
    public override Expression Reduce()
    {
        MethodCallExpression monitorEnterCall, monitorExitCall;
        if (SyncRoot.Type == typeof(Lock))
        {
            monitorEnterCall = Call(SyncRoot, LockEnterMethod);
            monitorExitCall = Call(SyncRoot, LockExitMethod);
        }
        else
        {
            monitorEnterCall = Call(MonitorEnterMethod, SyncRoot);
            monitorExitCall = Call(MonitorExitMethod, SyncRoot);
        }

        var body = TryFinally(Body, monitorExitCall);
        return assignment is null ?
                Block(monitorEnterCall, body) :
                Block(IReadOnlyList<ParameterExpression>.Singleton(SyncRoot), assignment, monitorEnterCall, body);
    }
}