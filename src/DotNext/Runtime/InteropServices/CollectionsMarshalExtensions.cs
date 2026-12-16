using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Runtime.InteropServices;

/// <summary>
/// Extends <see cref="CollectionsMarshal"/> type.
/// </summary>
public static class CollectionsMarshalExtensions
{
    /// <summary>
    /// Extends <see cref="CollectionsMarshal"/> type.
    /// </summary>
    extension(CollectionsMarshal)
    {
        /// <summary>
        /// Gets a <see cref="Memory{T}"/> view over the data in a list.
        /// </summary>
        /// <typeparam name="T">The type of the elements in the list.</typeparam>
        /// <param name="list">The list from which to create the <see cref="Memory{T}"/> view.</param>
        /// <returns>The <see cref="Memory{T}"/> view over the elements in <paramref name="list"/>.</returns>
        /// <remarks>
        /// Items should not be added to or removed from the <see cref="List{T}"/> while the returned <see cref="Memory{T}"/> is in use.
        /// Structural modifications (such as <see cref="List{T}.Add"/>, <see cref="List{T}.Remove"/>, <see cref="List{T}.Clear"/>,
        /// <see cref="List{T}.EnsureCapacity"/>, or <see cref="List{T}.TrimExcess"/>) may reallocate the backing array or change the
        /// element count, causing the returned <see cref="Memory{T}"/> to reference a stale array or out-of-date range.
        /// </remarks>
        public static Memory<T> AsMemory<T>(List<T>? list)
            => list is { Count: > 0 }
                ? new(ListMarshal<T>.GetBackingArray(list), 0, list.Count)
                : Memory<T>.Empty;
    }
}

file static class ListMarshal<T>
{
    public static T[] GetBackingArray(List<T> list)
    {
        return GetItemsField(list);

        // Very unlikely that '_items' field will be renamed in .NET, because of binary serialization compatibility
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_items")]
        static extern ref readonly T[] GetItemsField(List<T> list);
    }
}