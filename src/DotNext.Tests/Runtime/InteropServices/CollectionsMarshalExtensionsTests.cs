using System.Runtime.InteropServices;

namespace DotNext.Runtime.InteropServices;

public sealed class CollectionsMarshalExtensionsTests : Test
{
    [Fact]
    public static void NullAndEmptyLists()
    {
        True(CollectionsMarshal.AsMemory<int>(null).IsEmpty);
        True(CollectionsMarshal.AsMemory(new List<int>()).IsEmpty);
        True(CollectionsMarshal.AsMemory(new List<string>(8)).IsEmpty);
    }

    [Fact]
    public static void ValueTypeListView()
    {
        var list = new List<int>(8) { 10, 20, 30 };
        var memory = CollectionsMarshal.AsMemory(list);

        Equal(3, memory.Length);
        Equal([10, 20, 30], memory.Span);

        memory.Span[1] = 200;
        Equal(200, list[1]);

        list[0] = 100;
        Equal(100, memory.Span[0]);
    }

    [Fact]
    public static void ReferenceTypeListView()
    {
        var list = new List<string> { "a", "b", "c" };
        var memory = CollectionsMarshal.AsMemory(list);

        Equal(3, memory.Length);
        Equal(["a", "b", "c"], memory.Span);

        memory.Span[2] = "z";
        Equal("z", list[2]);

        True(MemoryMarshal.TryGetArray<string>(memory, out var segment));
        Equal(3, segment.Count);
        Equal("z", segment[2]);
    }
}
