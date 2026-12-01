using System.Diagnostics;

namespace DotNext.Threading.Channels;

using IO;

internal interface IChannelWriter<in T> : IChannel
{
    private const string InputTypeMeterAttribute = "dotnext.persistentchannel.input";

    private protected static void SetTags(ref TagList tags)
        => tags.Add(InputTypeMeterAttribute, typeof(T).Name);

    bool IsCompleted { get; }

    bool TryBeginWrite();

    void EndWrite(bool committed);

    ValueTask SerializeAsync(T input, Partition output, CancellationToken token);

    bool TryComplete(Exception? e = null);
}