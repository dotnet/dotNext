using System.ComponentModel;
using System.Runtime.InteropServices.Marshalling;

namespace DotNext.Runtime.InteropServices;

/// <summary>
/// Represents marshaller for <see cref="OpaqueValue{T}"/> data type.
/// </summary>
/// <typeparam name="T">The underlying type.</typeparam>
[CustomMarshaller(typeof(OpaqueValue<>), MarshalMode.Default, typeof(OpaqueValueMarshaller<>))]
[EditorBrowsable(EditorBrowsableState.Never)]
public static class OpaqueValueMarshaller<T>
    where T : notnull
{
    /// <summary>
    /// Converts an opaque value to its unmanaged handle.
    /// </summary>
    /// <param name="value">The opaque value.</param>
    /// <returns>The unmanaged handle representing the opaque value.</returns>
    public static nint ConvertToUnmanaged(OpaqueValue<T> value) => value.handle;

    /// <summary>
    /// Converts an unmanaged handle to an opaque value.
    /// </summary>
    /// <param name="handle">The unmanaged handle representing the opaque value.</param>
    /// <returns>The reconstructed opaque value.</returns>
    public static OpaqueValue<T> ConvertToManaged(nint handle) => new(handle);
}