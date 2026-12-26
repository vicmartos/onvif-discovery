using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using OnvifDiscovery.Udp;

namespace OnvifDiscovery.Tests.TestHelpers;

/// <summary>
///     In-memory client that lets a test observe each probe and decide exactly when a response arrives
/// </summary>
internal sealed class FakeUdpClient : IUdpClient
{
    private readonly Channel<(Guid MessageId, IPEndPoint EndPoint)> probes =
        Channel.CreateUnbounded<(Guid, IPEndPoint)>();

    private readonly Channel<UdpReceiveResult> responses = Channel.CreateUnbounded<UdpReceiveResult>();
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ChannelReader<(Guid MessageId, IPEndPoint EndPoint)> Probes => probes.Reader;

    public Task Closed => closed.Task;

    public Exception? SendError { get; init; }

    public void Respond(byte[] response, string ip) =>
        responses.Writer.TryWrite(new UdpReceiveResult(response, IPEndPoint.Parse(ip)));

    public void Respond(TestCamera camera) => Respond(Utils.CreateProbeResponse(camera), camera.IP);

    public Task<int> SendAsync(byte[] datagram, IPEndPoint endPoint, CancellationToken cancellationToken)
    {
        if (SendError is not null)
        {
            return Task.FromException<int>(SendError);
        }

        probes.Writer.TryWrite((ParseMessageId(datagram), endPoint));
        return Task.FromResult(datagram.Length);
    }

    public IAsyncEnumerable<UdpReceiveResult> ReceiveResultsAsync(CancellationToken cancellationToken) =>
        responses.Reader.ReadAllAsync(cancellationToken);

    public void Close() => closed.TrySetResult();

    public void Dispose() => Close();

    private static Guid ParseMessageId(byte[] datagram)
    {
        var message = Encoding.UTF8.GetString(datagram);
        var uuidIndex = message.IndexOf("uuid:", StringComparison.Ordinal);
        return Guid.Parse(message.AsSpan(uuidIndex + 5, Guid.Empty.ToString().Length));
    }
}
