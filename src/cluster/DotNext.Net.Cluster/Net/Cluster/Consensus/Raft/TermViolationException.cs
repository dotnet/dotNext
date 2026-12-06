using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace DotNext.Net.Cluster.Consensus.Raft;

/// <summary>
/// Indicates that the log entry has a term lower than the term of the last log entry.
/// </summary>
/// <param name="actualTerm">The term of the input log entry.</param>
/// <param name="expectedTerm">The minimum expected term.</param>
/// <param name="paramName">The name of the parameter that caused the exception.</param>
public sealed class TermViolationException(long actualTerm, long expectedTerm, string? paramName = null)
    : ArgumentException(ExceptionMessages.InvalidEntryTerm(actualTerm, expectedTerm), paramName)
{
    /// <summary>
    /// Gets the actual term of the log entry.
    /// </summary>
    public long ActualTerm => actualTerm;

    /// <summary>
    /// Gets the minimum expected term.
    /// </summary>
    public long ExpectedTerm => expectedTerm;

    [StackTraceHidden]
    internal static void ThrowIfNeeded(long actualTerm, long expectedTerm, string actualTermParamName)
    {
        if (actualTerm < expectedTerm)
            throw new TermViolationException(actualTerm, expectedTerm, actualTermParamName);
    }
}
