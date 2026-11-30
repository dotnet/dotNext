using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Unsafe = System.Runtime.CompilerServices.Unsafe;

namespace DotNext.Collections.Specialized;

using Generic;
using static Runtime.ExceptionServices.ExceptionExtensions;

public partial class TypeMap<TValue>
{
    /// <summary>
    /// Gets the enumerator over the values.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public struct Enumerator : IEnumerator<Enumerator, TValue>
    {
        private readonly Entry[] entries;
        private nuint index;

        internal Enumerator(Entry[] entries)
        {
            this.entries = entries;
            index = nuint.MaxValue;
        }

        /// <summary>
        /// Gets the current element.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public readonly ref TValue Current
        {
            get
            {
                if (entries is null || index >= Array.GetLength(entries))
                    InvalidOperationException.Throw();

                return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(entries), index).Value!;
            }
        }

        /// <inheritdoc cref="IEnumerator.Current"/>
        readonly TValue IEnumerator<Enumerator, TValue>.Current => Current;

        /// <summary>
        /// Advances this enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the next element is available in the collection; otherwise, <see langword="false"/>.</returns>
        public bool MoveNext()
        {
            if (entries is not null)
            {
                var length = Array.GetLength(entries);
                for (nuint nextIndex; (nextIndex = index + 1U) < length; )
                {
                    index = nextIndex;
                    if (Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(entries), nextIndex).HasValue)
                        return true;
                }

                index = length;
            }

            return false;
        }
        
        /// <inheritdoc cref="IResettable.Reset()"/>
        void IResettable.Reset() => index = nuint.MaxValue;
    }

    /// <summary>
    /// Gets enumerator over the values.
    /// </summary>
    /// <returns>The enumerator over the values.</returns>
    public Enumerator GetEnumerator() => new(entries);
    
    /// <inheritdoc />
    IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => IEnumerator<TValue>.Create(GetEnumerator());

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => IEnumerator<TValue>.Create(GetEnumerator());
}

public partial class TypeMap
{
    /// <summary>
    /// Represents an enumerator over values stored in the map.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public struct Enumerator : IEnumerator<Enumerator, object>
    {
        private readonly object?[] entries;
        private int index;
        private object? current;

        internal Enumerator(object?[] entries) => this.entries = entries;

        /// <inheritdoc cref="IEnumerator.MoveNext()"/>
        public bool MoveNext()
        {
            while (entries is not null && index < entries.Length)
            {
                current = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(entries), index++);
                if (current is not null)
                    return true;
            }

            current = null;
            return false;
        }

        /// <inheritdoc cref="IEnumerator.Current"/>
        public readonly object Current => current ?? throw new InvalidOperationException();

        /// <inheritdoc cref="IResettable.Reset()"/>
        void IResettable.Reset()
        {
            index = 0;
            current = null;
        }
    }
    
    /// <summary>
    /// Gets an enumerator over values in this map.
    /// </summary>
    /// <returns>The enumerator over values in this map.</returns>
    public Enumerator GetEnumerator() => new(entries);
    
    /// <inheritdoc />
    IEnumerator<object> IEnumerable<object>.GetEnumerator() => IEnumerator<object>.Create(GetEnumerator());

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => IEnumerator<object>.Create(GetEnumerator());
}