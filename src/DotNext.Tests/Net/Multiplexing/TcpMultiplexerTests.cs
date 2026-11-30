using System.Diagnostics.Metrics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace DotNext.Net.Multiplexing;

using Diagnostics.Metrics;
using IO.Pipelines;

public sealed class TcpMultiplexerTests : Test
{
    private static readonly IPEndPoint LocalEndPoint = new(IPAddress.Loopback, 3280);

    [Fact]
    public static async Task SuccessfulDataExchange()
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await client.StartAsync(TestToken);

        var clientStream1 = await client.OpenStreamAsync(TestToken);
        var clientStream2 = await client.OpenStreamAsync(TestToken);

        var expectedData1 = RandomBytes(1024);
        var expectedData2 = RandomBytes(1024);

        var result = await clientStream1.Output.WriteAsync(expectedData1, TestToken);
        False(result.IsCanceled);
        False(result.IsCompleted);
        
        result = await clientStream2.Output.WriteAsync(expectedData2, TestToken);
        False(result.IsCompleted);
        False(result.IsCanceled);

        var serverStream1 = await server.AcceptAsync(TestToken);
        var serverStream2 = await server.AcceptAsync(TestToken);

        var actualData1 = new byte[expectedData1.Length];
        await serverStream1.Input.ReadExactlyAsync(actualData1, TestToken);
        
        var actualData2 = new byte[expectedData2.Length];
        await serverStream2.Input.ReadExactlyAsync(actualData2, TestToken);

        Equal(expectedData1, actualData1);
        Equal(expectedData2, actualData2);
    }

    [Fact]
    public static async Task LargeDataExchangeAsync()
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new()
        {
            Timeout = DefaultTimeout
        });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new()
        {
            Timeout = DefaultTimeout
        });
        await client.StartAsync(TestToken);

        var expectedData = RandomBytes(1024 * 1024);

        await Task.WhenAll(SendAsync(), ReceiveAsync());

        async Task SendAsync()
        {
            var stream = await client.OpenStreamAsync(TestToken);
            await stream.Output.WriteAsync(expectedData);
            await stream.Output.CompleteAsync();
            await stream.Input.CompleteAsync();
        }

        async Task ReceiveAsync()
        {
            var stream = await server.AcceptAsync(TestToken);
            var offset = 0;
            var actualData = new byte[expectedData.Length];
            
            await foreach (var block in stream.Input.ReadAllAsync())
            {
                block.CopyTo(actualData.AsMemory(offset));
                offset += block.Length;
            }

            Equal(expectedData, actualData);
        }
    }

    [Fact]
    public static async Task HeartbeatAsync()
    {
        var timeout = TimeSpan.FromSeconds(1);
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new()
        {
            Timeout = timeout,
            BufferOptions = PipeOptions.Default,
            Backlog = 3,
        });
        await server.StartAsync(TestToken);
        
        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = timeout });
        await client.StartAsync(TestToken);

        var clientStream = await client.OpenStreamAsync(TestToken);

        // no traffic for a long time
        await Task.Delay(timeout * 2, TestToken);
        
        // ensure that the client is alive
        var expectedData = RandomBytes(1024);
        var flushResult = await clientStream.Output.WriteAsync(expectedData, TestToken);
        await clientStream.Output.CompleteAsync();
        False(flushResult.IsCompleted);
        False(flushResult.IsCanceled);

        var serverStream = await server.AcceptAsync(TestToken);
        
        var actualData = new byte[expectedData.Length];
        var offset = 0;
        await foreach (var block in serverStream.Input.ReadAllAsync(TestToken))
        {
            block.CopyTo(actualData.AsMemory(offset));
            offset += block.Length;
        }

        Equal(expectedData, actualData);
    }

    [Fact]
    public static async Task RequestResponseAsync()
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await client.StartAsync(TestToken);
        var expectedData = RandomBytes(1024);

        var serverTask = PongPingServer();
        var clientTask = PingPongClient(await client.OpenStreamAsync(TestToken));

        await Task.WhenAll(clientTask, serverTask);

        async Task PingPongClient(IDuplexPipe stream)
        {
            var result = await stream.Output.WriteAsync(expectedData);
            False(result.IsCompleted);
            False(result.IsCanceled);

            await stream.Output.CompleteAsync();

            var actualData = new byte[expectedData.Length];
            var offset = 0;
            await foreach (var block in stream.Input.ReadAllAsync())
            {
                block.CopyTo(actualData.AsMemory(offset));
                offset += block.Length;
            }

            Equal(expectedData, actualData);
        }

        async Task PongPingServer()
        {
            var stream = await server.AcceptAsync(TestToken);
            var actualData = new byte[expectedData.Length];
            var offset = 0;
            await foreach (var block in stream.Input.ReadAllAsync(TestToken))
            {
                block.CopyTo(actualData.AsMemory(offset));
                offset += block.Length;
            }

            Equal(expectedData, actualData);

            var result = await stream.Output.WriteAsync(expectedData, TestToken);
            False(result.IsCompleted);
            False(result.IsCanceled);

            await stream.Output.CompleteAsync();
        }
    }

    [Theory]
    [InlineData(64 * 1024)]
    [InlineData(1024 * 1024)]
    public static async Task LargeResponseAfterHalfCloseAsync(int responseSize)
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await client.StartAsync(TestToken);

        var request = RandomBytes(16);
        var response = RandomBytes(responseSize);

        await Task.WhenAll(ClientAsync(), ServerAsync()).WaitAsync(DefaultTimeout, TestToken);

        async Task ClientAsync()
        {
            var stream = await client.OpenStreamAsync(TestToken);
            await stream.Output.WriteAsync(request, TestToken);
            await stream.Output.CompleteAsync();

            // the response (including the final empty frame) exceeds the flow control window,
            // so the client must adjust the window even though its own output is completed
            var actualData = new byte[response.Length];
            var offset = 0;
            await foreach (var block in stream.Input.ReadAllAsync(TestToken))
            {
                block.CopyTo(actualData.AsMemory(offset));
                offset += block.Length;
            }

            Equal(response.Length, offset);
            Equal(response, actualData);
        }

        async Task ServerAsync()
        {
            var stream = await server.AcceptAsync(TestToken);
            var actualData = new byte[request.Length];
            await stream.Input.ReadExactlyAsync(actualData, TestToken);
            Equal(request, actualData);

            await stream.Output.WriteAsync(response, TestToken);
            await stream.Output.CompleteAsync();
            await stream.Input.CompleteAsync();
        }
    }

    [Fact]
    public static async Task StreamRejectedAsync()
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout, Backlog = 1 });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await client.StartAsync(TestToken);

        var stream1 = await client.OpenStreamAsync(TestToken);
        var stream2 = await client.OpenStreamAsync(TestToken);
        var data1 = RandomBytes(1024);
        var data2 = RandomBytes(1024);
        await stream1.Output.WriteAsync(data1, TestToken);
        await stream2.Output.WriteAsync(data2, TestToken);

        // the backlog holds a single stream, so the stream that arrives second is rejected
        var read1 = stream1.Input.ReadAsync(TestToken).AsTask();
        var read2 = stream2.Input.ReadAsync(TestToken).AsTask();
        var rejectedRead = await Task.WhenAny(read1, read2).WaitAsync(DefaultTimeout, TestToken);
        await ThrowsAsync<StreamRejectedException>(() => rejectedRead);

        var (rejectedStream, acceptedRead, expectedData) = rejectedRead == read1
            ? (stream1, read2, data2)
            : (stream2, read1, data1);

        await rejectedStream.Output.WriteAsync(RandomBytes(1024), TestToken);
        await rejectedStream.Output.CompleteAsync();
        await rejectedStream.Input.CompleteAsync();

        var serverStream = await server.AcceptAsync(TestToken);
        var actualData = new byte[expectedData.Length];
        await serverStream.Input.ReadExactlyAsync(actualData, TestToken);
        Equal(expectedData, actualData);

        // the rejected stream must not be accepted later
        using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(TestToken))
        {
            timeoutSource.CancelAfter(TimeSpan.FromMilliseconds(500));
            await ThrowsAnyAsync<OperationCanceledException>(() => server.AcceptAsync(timeoutSource.Token).AsTask());
        }

        await serverStream.Output.CompleteAsync();
        var result = await acceptedRead.WaitAsync(DefaultTimeout, TestToken);
        True(result.IsCompleted);
    }

    [Fact]
    public static async Task RemotePeerClosesConnectionAsync()
    {
        using var listener = new Socket(SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(LocalEndPoint);
        listener.Listen();

        // the timeout is long enough to make sure that the connection is not dropped by the timeout or heartbeat
        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = TimeSpan.FromMinutes(1) });
        var startTask = client.StartAsync(TestToken).AsTask();
        using var serverSocket = await listener.AcceptAsync(TestToken);
        await startTask;

        var stream = await client.OpenStreamAsync(TestToken);
        serverSocket.Shutdown(SocketShutdown.Send);

        await ThrowsAsync<ConnectionResetException>(() => stream.Input.ReadAsync(TestToken).AsTask().WaitAsync(DefaultTimeout / 4, TestToken));
    }

    [Fact]
    public static async Task FrameLargerThanServerBufferAsync()
    {
        // the frame size of the server is much smaller than the frame size of the client
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new()
        {
            Timeout = DefaultTimeout,
            Backlog = 1,
            BufferOptions = new(pauseWriterThreshold: 2048, resumeWriterThreshold: 1024),
        });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await client.StartAsync(TestToken);

        var expectedData = RandomBytes(32 * 1024);
        var clientStream = await client.OpenStreamAsync(TestToken);
        await clientStream.Output.WriteAsync(expectedData, TestToken);
        await clientStream.Output.CompleteAsync();

        var serverStream = await server.AcceptAsync(TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        var actualData = new byte[expectedData.Length];
        await serverStream.Input.ReadExactlyAsync(actualData, TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        Equal(expectedData, actualData);
    }

    [Fact]
    public static async Task ReconnectBackoffAsync()
    {
        var client = new UnreachableClient(DefaultTimeout);
        var startTask = client.StartAsync(TestToken).AsTask();
        await Task.Delay(TimeSpan.FromSeconds(1), TestToken);
        var attempts = client.Attempts;

        // the reconnection loop must observe the disposal even if ConnectAsync ignores the token
        await client.DisposeAsync().AsTask().WaitAsync(DefaultTimeout, TestToken);

        // 0 + 50 + 100 + 200 + 400 ms delays give 5 attempts per second, the loop without backoff gives thousands of them
        InRange(attempts, 2, 20);
        await ThrowsAsync<ObjectDisposedException>(() => startTask);
    }

    [Fact]
    public static void InvalidReconnectOptions()
    {
        Throws<ArgumentOutOfRangeException>(static () => new MultiplexedClient.Options { ReconnectDelay = TimeSpan.Zero });
        Throws<ArgumentOutOfRangeException>(static () => new MultiplexedClient.Options { ReconnectDelay = Timeout.InfiniteTimeSpan });
        Throws<ArgumentOutOfRangeException>(static () => new MultiplexedClient.Options { ReconnectBackoffLimit = -1 });
        Throws<ArgumentOutOfRangeException>(static () => new MultiplexedClient.Options { ReconnectBackoffLimit = 31 });
    }

    [Fact]
    public static void DisabledPauseWriterThreshold()
    {
        Throws<ArgumentException>(static () => new TcpMultiplexedClient.Options
        {
            BufferOptions = new(pauseWriterThreshold: 0L, resumeWriterThreshold: 0L),
        });
    }

    [Fact]
    public static async Task FrameWithoutOpeningFlagIsIgnoredAsync()
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await server.StartAsync(TestToken);

        using var client = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await client.ConnectAsync(LocalEndPoint, TestToken);

        // a late frame of the closed or rejected stream must not open a new stream
        await client.SendAsync(CreateFrame(1U, opensStream: false, [1, 2, 3]), TestToken);
        using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(TestToken))
        {
            timeoutSource.CancelAfter(TimeSpan.FromMilliseconds(500));
            await ThrowsAnyAsync<OperationCanceledException>(() => server.AcceptAsync(timeoutSource.Token).AsTask());
        }

        await client.SendAsync(CreateFrame(2U, opensStream: true, [4, 5, 6]), TestToken);
        var stream = await server.AcceptAsync(TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        var actualData = new byte[3];
        await stream.Input.ReadExactlyAsync(actualData, TestToken);
        Equal([4, 5, 6], actualData);

        static byte[] CreateFrame(uint streamId, bool opensStream, ReadOnlySpan<byte> payload)
        {
            var frame = new byte[FrameHeader.Size + payload.Length];
            var control = opensStream ? FrameControl.InitialDataChunk : FrameControl.DataChunk;
            new FrameHeader(streamId, control, (ushort)payload.Length).Format(frame);
            payload.CopyTo(frame.AsSpan(FrameHeader.Size));
            return frame;
        }
    }

    [Fact]
    public static async Task SingleFrameStreamAsync()
    {
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await server.StartAsync(TestToken);

        using var client = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await client.ConnectAsync(LocalEndPoint, TestToken);

        // the first data chunk of the stream is also the final one
        var frame = new byte[FrameHeader.Size + 3];
        new FrameHeader(1U, FrameControl.SingleDataChunk, 3).Format(frame);
        frame.AsSpan(FrameHeader.Size).Fill(42);
        await client.SendAsync(frame, TestToken);

        var stream = await server.AcceptAsync(TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        var result = await stream.Input.ReadAtLeastAsync(4, TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        True(result.IsCompleted);
        Equal([42, 42, 42], System.Buffers.BuffersExtensions.ToArray(result.Buffer));
        stream.Input.AdvanceTo(result.Buffer.End);
    }

    [Fact]
    public static async Task TerminateStream()
    {
        var streamCount = new StreamCountObserver();
        using var listener = new MeterListenerBuilder()
            .Observe(StreamCountObserver.IsStreamCount, streamCount)
            .Build();
        
        listener.Start();

        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout, MeasurementTags = new() });
        await server.StartAsync(TestToken);

        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout, MeasurementTags = new() });
        await client.StartAsync(TestToken);

        var clientStream = await client.OpenStreamAsync(TestToken);
        await clientStream.Input.CompleteAsync(new ArithmeticException());
        await clientStream.Output.WriteAsync(new byte[3], TestToken);

        var serverStream = await server.AcceptAsync(TestToken);
        await clientStream.Output.CompleteAsync(new ArithmeticException());

        ReadResult result;
        do
        {
            result = await serverStream.Input.ReadAsync(TestToken);
            serverStream.Input.AdvanceTo(result.Buffer.End);
        } while (!result.IsCompleted);
        
        await serverStream.Input.CompleteAsync();
        await serverStream.Output.CompleteAsync();

        await streamCount.WaitForZero(DefaultTimeout, TestToken);
    }

    [Fact]
    public static async Task WaitForConnectionAsync()
    {
        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        
        await using var server = new TcpMultiplexedListener(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await server.StartAsync(TestToken);

        var task = client.OpenStreamAsync(TestToken).AsTask();
        False(task.IsCompleted);

        await client.StartAsync(TestToken);
        await task;
        True(task.IsCompletedSuccessfully);
    }

    [Fact]
    public static async Task WaitForDisposedConnectionAsync()
    {
        Task task;
        await using (var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout }))
        {
            task = client.OpenStreamAsync(TestToken).AsTask();
        }

        await ThrowsAsync<ObjectDisposedException>(task);
    }
    
    [Fact]
    public static async Task WaitForCanceledConnectionAsync()
    {
        await using var client = new TcpMultiplexedClient(LocalEndPoint, new() { Timeout = DefaultTimeout });
        await ThrowsAnyAsync<OperationCanceledException>(client.OpenStreamAsync(new CancellationToken(canceled: true)).AsTask);
    }
}

file sealed class StreamCountObserver() : InstrumentObserver<long, UpDownCounter<long>>(static (instr, tags) => IsStreamCount(instr))
{
    private readonly TaskCompletionSource zeroReached = new();
    private long streamCount;

    internal static bool IsStreamCount(Instrument instrument)
        => instrument is { Meter.Name: "DotNext.Net.Multiplexing.Server", Name: "streams-count" };

    protected override void Record(long value)
    {
        if (Interlocked.Add(ref streamCount, value) is 0)
            zeroReached.TrySetResult();
    }

    public Task WaitForZero(TimeSpan timeout, CancellationToken token) => zeroReached.Task.WaitAsync(timeout, token);
}

file sealed class UnreachableClient(TimeSpan timeout) : MultiplexedClient(new() { Timeout = timeout })
{
    private volatile int attempts;

    internal int Attempts => attempts;

    protected override async ValueTask<Socket> ConnectAsync(CancellationToken token)
    {
        Interlocked.Increment(ref attempts);
        await Task.Yield(); // a real connection attempt completes asynchronously
        throw new SocketException((int)SocketError.ConnectionRefused);
    }
}