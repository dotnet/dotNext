namespace DotNext.Net.Multiplexing;

public sealed class ReconnectManagerTests : Test
{
    [Fact]
    public static void ReconnectDelaySequence()
    {
        var manager = new MultiplexedClient.ReconnectManager(TimeSpan.FromMilliseconds(100), reconnectBackoffLimit: 3);

        Equal(TimeSpan.FromMilliseconds(100), manager.GetReconnectDelay(1));
        Equal(TimeSpan.FromMilliseconds(200), manager.GetReconnectDelay(2));
        Equal(TimeSpan.FromMilliseconds(400), manager.GetReconnectDelay(3));
        Equal(TimeSpan.FromMilliseconds(800), manager.GetReconnectDelay(4));

        // the maximum delay is reached after ReconnectBackoffLimit retries
        Equal(TimeSpan.FromMilliseconds(800), manager.GetReconnectDelay(5));
        Equal(TimeSpan.FromMilliseconds(800), manager.GetReconnectDelay(int.MaxValue));
    }

    [Fact]
    public static void ReconnectDelayIsCappedByMaxTimeout()
    {
        var manager = new MultiplexedClient.ReconnectManager(TimeSpan.FromDays(30), reconnectBackoffLimit: 30);

        Equal(Threading.Timeout.MaxTimeoutParameterTicks, manager.GetReconnectDelay(int.MaxValue).Ticks);
    }

    [Fact]
    public static void ConstantReconnectDelay()
    {
        var manager = new MultiplexedClient.ReconnectManager(TimeSpan.FromMilliseconds(100), reconnectBackoffLimit: 0);

        Equal(TimeSpan.FromMilliseconds(100), manager.GetReconnectDelay(10));
    }
}