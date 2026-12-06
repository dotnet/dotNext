using System.Runtime.InteropServices;

namespace DotNext.Threading;

using Runtime;
using Runtime.CompilerServices;

partial class AsyncBridge
{
    private static bool TryBumpPoolSize()
    {
        var incremented = false;
        Interlocked.UpdateAndGet(ref poolSize, new PoolSizeUpdater(ref incremented));
        return incremented;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct PoolSizeUpdater(ref bool incremented) : ISupplier<int, int>
    {
        private readonly ref bool incremented = ref incremented;

        int ISupplier<int, int>.Invoke(int poolSize)
        {
            if (incremented = poolSize < maxPoolSize)
            {
                poolSize++;
            }

            return poolSize;
        }

        void IFunctional.DynamicInvoke(scoped ref readonly Variant args, int count, scoped Variant result)
            => throw new NotSupportedException();
    }
}