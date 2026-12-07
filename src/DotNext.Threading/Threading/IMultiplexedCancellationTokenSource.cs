using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace DotNext.Threading;

using Runtime.CompilerServices;

/// <summary>
/// Represents multiplexed cancellation token source.
/// </summary>
public interface IMultiplexedCancellationTokenSource : IDisposable
{
    /// <summary>
    /// Gets the multiplexed token.
    /// </summary>
    CancellationToken Token { get; }
    
    /// <summary>
    /// Gets the cancellation origin.
    /// </summary>
    CancellationToken CancellationOrigin { get; }

    /// <summary>
    /// Creates a token source for the specified cancellation token state.
    /// </summary>
    /// <param name="canceled">The canceled state for the token.</param>
    /// <returns>The token source that represents the specific cancellation token state.</returns>
    public static IMultiplexedCancellationTokenSource Create(bool canceled)
        => canceled ? CancellationTokenWrapper.Canceled : CancellationTokenWrapper.NonCanceled;

    internal static IMultiplexedCancellationTokenSource Create(CancellationToken token)
    {
        CancellationTokenWrapper result;
        if (CancellationTokenWrapper.Canceled.Token == token)
        {
            result = CancellationTokenWrapper.Canceled;
        }
        else if (CancellationTokenWrapper.NonCanceled.Token == token)
        {
            result = CancellationTokenWrapper.NonCanceled;
        }
        else
        {
            result = new(token);
        }

        return result;
    }
}

file sealed class CancellationTokenWrapper(CancellationToken token) : IMultiplexedCancellationTokenSource
{
    public static readonly CancellationTokenWrapper Canceled = new(canceled: true);
    public static readonly CancellationTokenWrapper NonCanceled = new(canceled: false);

    private CancellationTokenWrapper(bool canceled)
        : this(new CancellationToken(canceled))
    {
    }
    
    void IDisposable.Dispose()
    {
        // nothing to do
    }

    public CancellationToken Token => token;

    CancellationToken IMultiplexedCancellationTokenSource.CancellationOrigin => token;
}

internal interface IMultiplexedCancellationTokenSourceWithTimeout : IMultiplexedCancellationTokenSource
{
    bool IsTimedOut { get; }
}

/// <summary>
/// Provides extension methods for <see cref="IMultiplexedCancellationTokenSource"/>
/// </summary>
public static class MultiplexedCancellationTokenSource
{
    /// <summary>
    /// Determines whether the operation was canceled by the specified source.
    /// </summary>
    /// <param name="source">The linked token source.</param>
    /// <param name="e">The exception to analyze.</param>
    /// <param name="token">The token to check</param>
    /// <returns><see langword="true"/> indicates that the cancellation caused by <paramref name="source"/> and <see cref="IMultiplexedCancellationTokenSource.CancellationOrigin"/> is <paramref name="token"/>.</returns>
    public static bool CausedBy<TSource>(this OperationCanceledException e, TSource source, CancellationToken token)
        where TSource : IMultiplexedCancellationTokenSource
        => e.CancellationToken == source.Token && source.CancellationOrigin == token;

    private static bool CausedByTimeout<TSource>(OperationCanceledException e, ref TSource scope)
        where TSource : struct, IMultiplexedCancellationTokenSourceWithTimeout
        => e.CancellationToken == scope.Token && scope.IsTimedOut;

    /// <summary>
    /// Determines whether the operation was canceled by the specified source due to timeout.
    /// </summary>
    /// <param name="scope">The linked token source.</param>
    /// <param name="e">The exception to analyze.</param>
    /// <returns><see langword="true"/> indicates that the <paramref name="e"/> is triggered by the timeout
    /// associated with <paramref name="scope"/>; otherwise, <see langword="false"/>.</returns>
    public static bool CausedByTimeout(this OperationCanceledException e, CancellationTokenMultiplexer.Scope scope)
        => CausedByTimeout(e, ref scope);

    /// <summary>
    /// Determines whether the operation was canceled by the specified source due to timeout.
    /// </summary>
    /// <param name="scope">The linked token source.</param>
    /// <param name="e">The exception to analyze.</param>
    /// <returns><see langword="true"/> indicates that the <paramref name="e"/> is triggered by the timeout
    /// associated with <paramref name="scope"/>; otherwise, <see langword="false"/>.</returns>
    public static bool CausedByTimeout(this OperationCanceledException e, CancellationTokenMultiplexer.ScopeWithTimeout scope)
        => CausedByTimeout(e, ref scope);

    /// <summary>
    /// Extends <see cref="CancellationToken"/> type.
    /// </summary>
    extension(CancellationToken)
    {
        /// <summary>
        /// Combines multiple cancellation tokens.
        /// </summary>
        /// <param name="tokens">The tokens that can be combined.</param>
        /// <returns>The multiplexed cancellation token source.</returns>
        public static IMultiplexedCancellationTokenSource Combine(params ReadOnlySpan<CancellationToken> tokens)
            => CancellationTokenMultiplexer.Create(tokens);

        internal static LinkedCancellationTokenSource? Combine(ref CancellationToken first, CancellationToken second)
        {
            var result = default(LinkedCancellationTokenSource);

            if (first == second)
            {
                // nothing to do, just return from this method
            }
            else if (!first.CanBeCanceled || second.IsCancellationRequested)
            {
                first = second;
            }
            else if (second.CanBeCanceled && !first.IsCancellationRequested)
            {
                result = new Linked2CancellationTokenSource(in first, in second);
                first = result.Token;
            }

            return result;
        }
        
        // This property checks whether the reinterpret cast CancellationToken => CancellationTokenSource
        // is safe. If not, just box the token.
        internal static bool CanBeInlined => Unsafe.AreCompatible<CancellationToken, ValueTuple<object>>()
                                               && RuntimeHelpers.IsReferenceOrContainsReferences<CancellationToken>();

        internal static CancellationToken Canceled => new(canceled: true);
    }
}

file sealed class Linked2CancellationTokenSource : LinkedCancellationTokenSource
{
    private readonly CancellationTokenRegistration registration1, registration2;

    internal Linked2CancellationTokenSource(in CancellationToken token1, in CancellationToken token2)
    {
        Debug.Assert(token1.CanBeCanceled);
        Debug.Assert(token2.CanBeCanceled);

        registration1 = Attach(token1);
        registration2 = Attach(token2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            registration1.Unregister();
            registration2.Unregister();
        }

        base.Dispose(disposing);
    }
}