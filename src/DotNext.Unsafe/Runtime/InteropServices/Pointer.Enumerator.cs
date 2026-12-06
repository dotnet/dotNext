using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNext.Runtime.InteropServices;

using Collections.Generic;

partial struct Pointer<T>
{
    /// <summary>
    /// Represents enumerator over raw memory.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public unsafe struct Enumerator : IEnumerator<Enumerator, T>
    {
        private readonly T* ptr;
        private readonly nuint count;
        private nuint index;

        internal Enumerator(T* ptr, nuint count)
        {
            Debug.Assert(ptr is not null && count > 0);

            this.count = count;
            this.ptr = ptr;
            index = nuint.MaxValue;
        }

        /// <summary>
        /// Gets the current element.
        /// </summary>
        public readonly ref T Current => ref ptr[index];

        /// <inheritdoc/>
        readonly T IEnumerator<Enumerator, T>.Current => Current;

        /// <summary>
        /// Adjust pointer.
        /// </summary>
        /// <returns><see langword="true"/>, if next element is available; <see langword="false"/>, if end of sequence reached.</returns>
        public bool MoveNext()
        {
            nuint next;
            if (ptr is null
                || (next = unchecked(index + 1U)) >= count)
                return false;

            index = next;
            return true;
        }

        /// <summary>
        /// Sets the enumerator to its initial position.
        /// </summary>
        public void Reset() => index = nuint.MaxValue;
    }

    /// <summary>
    /// Gets enumerator over raw memory.
    /// </summary>
    /// <param name="length">A number of elements to iterate.</param>
    /// <returns>Iterator object.</returns>
    [CLSCompliant(false)]
    public unsafe Enumerator GetEnumerator(nuint length)
        => IsNull || length is 0 ? default : new Enumerator(value, length);
}