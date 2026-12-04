using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Threading;

using Diagnostics.CodeAnalysis;

partial struct Atomic<T>
{
    /// <summary>
    /// Enters write lock.
    /// </summary>
    /// <returns>The scope of the write lock.</returns>
    [UnscopedRef]
    [MemoryOrdering(MemoryOrdering.Acquire)]
    public WriteLockScope EnterLock() => new(ref this);

    /// <summary>
    /// Represents scope of the write lock.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly ref struct WriteLockScope : IDisposable
    {
        private readonly nuint stamp;
        private readonly ref Atomic<T> atomic;

        internal WriteLockScope(ref Atomic<T> atomic)
        {
            this.atomic = ref atomic;
            stamp = atomic.seqLock.EnterWriteLock();
        }

        /// <summary>
        /// Gets a value indicating that the write lock is still held by this scope.
        /// </summary>
        public bool IsValid
        {
            [MemoryOrdering(MemoryOrdering.Acquire)]
            get => !Unsafe.IsNullRef(in atomic) && atomic.seqLock.IsWriteLockValid(stamp);
        }

        /// <summary>
        /// Gets a value that can be modified within the scope safely.
        /// </summary>
        public ref T Value => ref atomic.value;

        /// <summary>
        /// Releases write lock.
        /// </summary>
        [MemoryOrdering(MemoryOrdering.Release)]
        public void Dispose()
        {
            if (!Unsafe.IsNullRef(in atomic))
                atomic.seqLock.TryExitWriteLock(stamp);
        }
    }
}