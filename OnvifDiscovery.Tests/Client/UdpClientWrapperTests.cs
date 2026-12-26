using System.Net;
using System.Net.Sockets;
using OnvifDiscovery.Udp;
using Shouldly;
using Xunit;

namespace OnvifDiscovery.Tests.Client;

public sealed class UdpClientWrapperTests : IDisposable
{
    private static readonly IPAddress LocalAddress = IPAddress.Parse("192.168.1.5");
    private static readonly IPEndPoint RemoteEndPoint = new(IPAddress.Parse("192.168.1.12"), 3702);

    private readonly FakeUdpSocket socket = new();
    private readonly List<TimeSpan> delays = [];
    private readonly CancellationTokenSource cancellation =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly UdpClientWrapper client;

    public UdpClientWrapperTests()
    {
        client = new UdpClientWrapper(socket, LocalAddress, (delay, token) =>
        {
            delays.Add(delay);
            return token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask;
        });
    }

    public void Dispose()
    {
        client.Dispose();
        cancellation.Dispose();
    }

    [Fact]
    public async Task SendAsync_ForwardsDatagram()
    {
        socket.OnSend = (datagram, endPoint, _) =>
        {
            endPoint.ShouldBe(RemoteEndPoint);
            return ValueTask.FromResult(datagram.Length);
        };

        var sent = await client.SendAsync([1, 2, 3], RemoteEndPoint, cancellation.Token);

        sent.ShouldBe(3);
    }

    [Fact]
    public async Task SendAsync_CanceledWhileInProgress_ThrowsOperationCanceledException()
    {
        socket.OnSend = async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        };

        var send = client.SendAsync([1], RemoteEndPoint, cancellation.Token);
        send.IsCompleted.ShouldBeFalse();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => send);
    }

    [Fact]
    public async Task SendAsync_SocketError_PropagatesWithInterface()
    {
        socket.OnSend = (_, _, _) => throw new SocketException((int)SocketError.NetworkUnreachable);

        var exception = await Should.ThrowAsync<SocketException>(() =>
            client.SendAsync([1], RemoteEndPoint, cancellation.Token));

        exception.SocketErrorCode.ShouldBe(SocketError.NetworkUnreachable);
        exception.Message.ShouldContain(LocalAddress.ToString());
    }

    [Fact]
    public async Task ReceiveResultsAsync_CanceledWhileInProgress_ThrowsOperationCanceledException()
    {
        var receive = ReceiveAsync(1);
        receive.IsCompleted.ShouldBeFalse();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => receive);
    }

    [Fact]
    public async Task ReceiveResultsAsync_AlreadyCanceled_ThrowsOperationCanceledException()
    {
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => ReceiveAsync(1));

        socket.ReceiveCalls.ShouldBe(0);
    }

    // ConnectionReset is the error reported in issue #13
    [Theory]
    [InlineData(SocketError.ConnectionReset)]
    [InlineData(SocketError.ConnectionRefused)]
    [InlineData(SocketError.NetworkReset)]
    [InlineData(SocketError.MessageSize)]
    public async Task ReceiveResultsAsync_RecoverableError_KeepsReceiving(SocketError error)
    {
        socket.EnqueueDatagram(1);
        socket.EnqueueError(new SocketException((int)error));
        socket.EnqueueDatagram(2);

        var received = await ReceiveAsync(2);

        received.ShouldBe([1, 2]);
        delays.ShouldBe([UdpClientWrapper.InitialBackoff]);
    }

    [Fact]
    public async Task ReceiveResultsAsync_RepeatedRecoverableErrors_BackOffUpToMaximumAndResetOnSuccess()
    {
        EnqueueResets(7);
        socket.EnqueueDatagram(1);
        EnqueueResets(1);
        socket.EnqueueDatagram(2);

        await ReceiveAsync(2);

        delays.Select(d => d.TotalMilliseconds).ShouldBe([10, 20, 40, 80, 160, 250, 250, 10]);
    }

    [Fact]
    public async Task ReceiveResultsAsync_CanceledDuringBackoff_ThrowsOperationCanceledException()
    {
        var backoffStarted = new TaskCompletionSource();
        using var waitingClient = new UdpClientWrapper(socket, LocalAddress, (_, token) =>
        {
            backoffStarted.SetResult();
            return Task.Delay(Timeout.Infinite, token);
        });
        EnqueueResets(1);

        var receive = ReceiveAsync(1, waitingClient);
        await backoffStarted.Task;
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => receive);
        socket.ReceiveCalls.ShouldBe(1);
    }

    [Theory]
    [InlineData(SocketError.NetworkDown)]
    [InlineData(SocketError.OperationAborted)]
    public async Task ReceiveResultsAsync_UnexpectedError_PropagatesWithInterface(SocketError error)
    {
        socket.EnqueueError(new SocketException((int)error));

        var exception = await Should.ThrowAsync<SocketException>(() => ReceiveAsync(1));

        exception.SocketErrorCode.ShouldBe(error);
        exception.Message.ShouldContain(LocalAddress.ToString());
        socket.ReceiveCalls.ShouldBe(1);
    }

    [Fact]
    public async Task ReceiveResultsAsync_UnexpectedDisposal_PropagatesWithInterface()
    {
        socket.EnqueueError(new ObjectDisposedException("socket"));

        var exception = await Should.ThrowAsync<ObjectDisposedException>(() => ReceiveAsync(1));

        exception.Message.ShouldContain(LocalAddress.ToString());
        socket.ReceiveCalls.ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReceiveResultsAsync_SocketClosedByCancellation_ThrowsOperationCanceledException(bool disposed)
    {
        socket.OnReceive = _ =>
        {
            cancellation.Cancel();
            throw disposed
                ? new ObjectDisposedException("socket")
                : new SocketException((int)SocketError.OperationAborted);
        };

        await Should.ThrowAsync<OperationCanceledException>(() => ReceiveAsync(1));
    }

    private void EnqueueResets(int count)
    {
        for (var i = 0; i < count; i++)
        {
            socket.EnqueueError(new SocketException((int)SocketError.ConnectionReset));
        }
    }

    private Task<List<byte>> ReceiveAsync(int count) => ReceiveAsync(count, client);

    private async Task<List<byte>> ReceiveAsync(int count, UdpClientWrapper udpClient)
    {
        var received = new List<byte>();
        await foreach (var result in udpClient.ReceiveResultsAsync(cancellation.Token))
        {
            received.Add(result.Buffer[0]);
            if (received.Count == count)
            {
                break;
            }
        }

        return received;
    }

    private sealed class FakeUdpSocket : IUdpSocket
    {
        private readonly Queue<Func<UdpReceiveResult>> receives = new();

        public Func<ReadOnlyMemory<byte>, IPEndPoint, CancellationToken, ValueTask<int>>? OnSend { get; set; }

        public Func<CancellationToken, ValueTask<UdpReceiveResult>>? OnReceive { get; set; }

        public int ReceiveCalls { get; private set; }

        public void EnqueueDatagram(byte content) =>
            receives.Enqueue(() => new UdpReceiveResult([content], RemoteEndPoint));

        public void EnqueueError(Exception exception) => receives.Enqueue(() => throw exception);

        public ValueTask<int> SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint endPoint,
            CancellationToken cancellationToken) => OnSend!(datagram, endPoint, cancellationToken);

        public async ValueTask<UdpReceiveResult> ReceiveAsync(CancellationToken cancellationToken)
        {
            ReceiveCalls++;
            if (OnReceive is not null)
            {
                return await OnReceive(cancellationToken);
            }

            if (receives.TryDequeue(out var receive))
            {
                return receive();
            }

            // Nothing queued: wait for a datagram that never arrives
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }

        public void Dispose()
        { }
    }
}
