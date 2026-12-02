using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DotNext.Runtime.InteropServices;

using CompilerServices;

public sealed class OpaqueValueTests : Test
{
    [Fact]
    public static void PrimitiveTypes()
    {
        using var opaque = new OpaqueValue<int>(42);
        Equal(42, opaque.Value);
        
        opaque.Value = 56;
        Equal(56, opaque.Value);
    }

    [Fact]
    public static void BlittableTypes()
    {
        var g = Guid.NewGuid();
        using var opaque = new OpaqueValue<Guid>(g);
        Equal(g, opaque.Value);
        
        opaque.Value = Guid.Empty;
        Equal(Guid.Empty, opaque.Value);
    }

    [Fact]
    public static void StructWithReferences()
    {
        using var opaque = new OpaqueValue<(string Text, int Number)>(("Hello", 42));
        Equal(("Hello", 42), opaque.Value);

        opaque.Value.Text = "World";
        opaque.Value.Number = 56;
        Equal(("World", 56), opaque.Value);
    }

    [Fact]
    public static unsafe void OverAlignedValueType()
    {
        False(Unsafe.IsNaturallyAligned<Vector256<byte>>());

        var expected = Vector256.Create((byte)42);
        using var opaque = new OpaqueValue<Vector256<byte>>(expected);
        Equal(expected, opaque.Value);

        var updated = Vector256.Create((byte)99);
        opaque.Value = updated;
        Equal(updated, opaque.Value);

        var owned = new OpaqueValue<Vector256<byte>>(expected);
        var cdeclPtr = (delegate*unmanaged[Cdecl]<nint, void>)owned;
        cdeclPtr(Unsafe.BitCast<OpaqueValue<Vector256<byte>>, nint>(owned));

        owned = new OpaqueValue<Vector256<byte>>(expected);
        var stdCallPtr = (delegate*unmanaged[Stdcall]<nint, void>)owned;
        stdCallPtr(Unsafe.BitCast<OpaqueValue<Vector256<byte>>, nint>(owned));

        owned = new OpaqueValue<Vector256<byte>>(expected);
        var cleanerPtr = (delegate*unmanaged<nint, void>)owned;
        cleanerPtr(Unsafe.BitCast<OpaqueValue<Vector256<byte>>, nint>(owned));
    }

    [Fact]
    public static void ReferenceTypes()
    {
        const string expected = "Hello, world!";
        var opaque = new OpaqueValue<string>(expected);
        Equal(expected, opaque.Value);

        opaque.Value = string.Empty;
        Same(string.Empty, opaque.Value);
        Throws<ArgumentNullException>(() => opaque.Value = null!);
        opaque.Dispose();
    }

    [Fact]
    public static void EmptyValue()
    {
        var emptyRef = new OpaqueValue<string>();
        Null(emptyRef.Value);
        Throws<InvalidOperationException>(() => emptyRef.Value = "abc");
        emptyRef.Dispose();

        using var emptyStruct = default(OpaqueValue<int>);
        True(Unsafe.IsNullRef(ref emptyStruct.Value));

        using var emptyRefStruct = default(OpaqueValue<(string, int)>);
        True(Unsafe.IsNullRef(ref emptyRefStruct.Value));

        using var emptyPtr = default(OpaqueValue<Pointer<int>>);
        True(Unsafe.IsNullRef(ref emptyPtr.Value));

        var emptyHandle = default(OpaqueValue<GCHandle>);
        Null(emptyHandle.Value);
        Throws<InvalidOperationException>(() => emptyHandle.Value = new object());
        Equal("0", emptyHandle.ToString());
        emptyHandle.Dispose();
    }

    [Fact]
    public static void Equality()
    {
        using var opaque = new OpaqueValue<int>(42);
        var actual = opaque;

        Equal(opaque, actual);

        actual = default;
        NotEqual(opaque, actual);
    }

    [Fact]
    public static void Marshalling()
    {
        using var expected = new OpaqueValue<int>(42);
        var handle = OpaqueValueMarshaller<int>.ConvertToUnmanaged(expected);
        var actual = OpaqueValueMarshaller<int>.ConvertToManaged(handle);
        Equal(expected.Value, actual.Value);
        Equal(((nuint)handle).ToString("X"), expected.ToString());
    }

    [Fact]
    public static unsafe void PointerType()
    {
        var i = 42;
        Pointer<int> ptr = &i;
        using var opaque = new OpaqueValue<Pointer<int>>(ptr);
        Equal(i, opaque.Value);

        opaque.Value = 56;
        Equal(i, opaque.Value);

        Null((byte*)(delegate*unmanaged[Cdecl]<nint, void>)opaque);
        Null((byte*)(delegate*unmanaged[Stdcall]<nint, void>)opaque);
        Null((byte*)(delegate*unmanaged<nint, void>)opaque);
    }

    [Fact]
    public static unsafe void UntypedValue()
    {
        var obj = new object();
        var handle = GCHandle.Alloc(obj);
        var opaque = new OpaqueValue<GCHandle>(handle);
        Same(obj, opaque.Value);

        opaque.Value = string.Empty;
        NotSame(obj, opaque.Value);
        Same(string.Empty, opaque.Value);

        Null((byte*)(delegate*unmanaged[Cdecl]<nint, void>)opaque);
        Null((byte*)(delegate*unmanaged[Stdcall]<nint, void>)opaque);
        Null((byte*)(delegate*unmanaged<nint, void>)opaque);

        opaque.Dispose();
        Same(string.Empty, handle.Target);
        handle.Free();
    }

    [Fact]
    public static void InvalidValue()
    {
        Throws<NotSupportedException>(static () => OpaqueValueType.get_Value(default(OpaqueValue<GCHandle>)));
        Throws<NotSupportedException>(static () => OpaqueValueType.get_Value<Pointer<int>>(default(OpaqueValue<Pointer<int>>)));
    }

    [Fact]
    public static unsafe void CleanUpValueType()
    {
        var opaque = new OpaqueValue<Guid>(Guid.Empty);
        var cdeclPtr = (delegate*unmanaged[Cdecl]<nint, void>)opaque;
        cdeclPtr(Unsafe.BitCast<OpaqueValue<Guid>, nint>(opaque));
        
        opaque = new OpaqueValue<Guid>(Guid.Empty);
        var stdCallPtr = (delegate*unmanaged[Stdcall]<nint, void>)opaque;
        stdCallPtr(Unsafe.BitCast<OpaqueValue<Guid>, nint>(opaque));
        
        opaque = new OpaqueValue<Guid>(Guid.Empty);
        var cleanerPtr = (delegate*unmanaged<nint, void>)opaque;
        cleanerPtr(Unsafe.BitCast<OpaqueValue<Guid>, nint>(opaque));
    }

    [Fact]
    public static unsafe void CleanUpStructWithReferences()
    {
        var opaque = new OpaqueValue<(string, int)>(("a", 1));
        var cdeclPtr = (delegate*unmanaged[Cdecl]<nint, void>)opaque;
        cdeclPtr(Unsafe.BitCast<OpaqueValue<(string, int)>, nint>(opaque));

        opaque = new OpaqueValue<(string, int)>(("b", 2));
        var stdCallPtr = (delegate*unmanaged[Stdcall]<nint, void>)opaque;
        stdCallPtr(Unsafe.BitCast<OpaqueValue<(string, int)>, nint>(opaque));

        opaque = new OpaqueValue<(string, int)>(("c", 3));
        var cleanerPtr = (delegate*unmanaged<nint, void>)opaque;
        cleanerPtr(Unsafe.BitCast<OpaqueValue<(string, int)>, nint>(opaque));
    }

    [Fact]
    public static unsafe void CleanUpRefType()
    {
        var opaque = new OpaqueValue<object>(new());
        var cdeclPtr = (delegate*unmanaged[Cdecl]<nint, void>)opaque;
        cdeclPtr(Unsafe.BitCast<OpaqueValue<object>, nint>(opaque));
        
        opaque = new OpaqueValue<object>(new());
        var stdCallPtr = (delegate*unmanaged[Stdcall]<nint, void>)opaque;
        stdCallPtr(Unsafe.BitCast<OpaqueValue<object>, nint>(opaque));
        
        opaque = new OpaqueValue<object>(new());
        var cleanerPtr = (delegate*unmanaged<nint, void>)opaque;
        cleanerPtr(Unsafe.BitCast<OpaqueValue<object>, nint>(opaque));
    }
    
    [Fact]
    public static unsafe void CleanUpEmpty()
    {
        var opaque = new OpaqueValue<object>();
        Null((byte*)(delegate*unmanaged[Cdecl]<nint, void>)opaque);
        
        opaque = new OpaqueValue<object>();
        Null((byte*)(delegate*unmanaged[Stdcall]<nint, void>)opaque);
        
        opaque = new OpaqueValue<object>();
        Null((byte*)(delegate*unmanaged<nint, void>)opaque);
    }
}