using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Runtime.InteropServices;

using CompilerServices;

partial struct Pointer<T>
{
    internal static unsafe Pointer<T> Allocate()
    {
        var address = Unsafe.IsNaturallyAligned<T>()
            ? NativeMemory.Alloc((uint)sizeof(T))
            : NativeMemory.AlignedAlloc((uint)sizeof(T), (uint)Unsafe.AlignOf<T>());

        return new((T*)address);
    }

    internal unsafe void Free()
    {
        if (IsNull)
        {
            // nothing to do
        }
        else if (Unsafe.IsNaturallyAligned<T>())
        {
            NativeMemory.Free(value);
        }
        else
        {
            NativeMemory.AlignedFree(value);
        }
    }
}