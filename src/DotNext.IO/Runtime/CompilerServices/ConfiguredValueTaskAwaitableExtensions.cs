using System.Runtime.CompilerServices;

namespace DotNext.Runtime.CompilerServices;

internal static class ConfiguredValueTaskAwaitableExtensions
{
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<TResult> WaitAsync<TResult>(this ConfiguredValueTaskAwaitable task, TResult result)
    {
        await task;
        return result;
    }
}