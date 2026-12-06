using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace DotNext.Text;

using Buffers;

partial interface IInterpolatedStringHandler
{
    private static bool UnsafeTryFormatEnum<TEnum>(TEnum value,
        Span<char> destination,
        out int charsWritten,
        [StringSyntax(StringSyntaxAttribute.EnumFormat)]
        ReadOnlySpan<char> format = default)
    {
        Debug.Assert(typeof(TEnum).IsEnum);
        return TryFormatUnconstrained(declaringType: null, value, destination, out charsWritten, format);
        
        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = nameof(TryFormatUnconstrained))]
        static extern bool TryFormatUnconstrained(
            Enum? declaringType,
            TEnum value,
            Span<char> destination,
            out int charsWritten,
            [StringSyntax(StringSyntaxAttribute.EnumFormat)]
            ReadOnlySpan<char> format);
    }
    
    private static string UnsafeEnumToString<T>(T value)
    {
        Debug.Assert(typeof(T).IsEnum);

        const int initialBufferSize = 32;
        return UnsafeEnumToStringOnStack(value) ?? UnsafeEnumToStringExtraSpace(value);
        
        static string UnsafeEnumToStringExtraSpace(T value)
        {
            var writer = new BufferWriterSlim<char>(initialBufferSize << 1, MemoryAllocator<char>.Default);
            try
            {
                UnsafeWriteEnum(value, new BufferWriterSlim<char>.Ref(ref writer));
                return new(writer.WrittenSpan);
            }
            finally
            {
                writer.Dispose();
            }
        }

        static string? UnsafeEnumToStringOnStack(T value)
        {
            Span<char> buffer = stackalloc char[initialBufferSize];
            return UnsafeTryFormatEnum(value, buffer, out var charsWritten)
                ? new(buffer.Slice(0, charsWritten))
                : null;
        }
    }
}