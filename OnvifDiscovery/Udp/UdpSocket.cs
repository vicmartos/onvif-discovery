using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace OnvifDiscovery.Udp;

/// <summary>
///     Forwards to <see cref="System.Net.Sockets.UdpClient" />
/// </summary>
[ExcludeFromCodeCoverage]
internal sealed class UdpSocket : IUdpSocket
{
    private readonly UdpClient client;

    public UdpSocket(IPEndPoint localEndpoint)
    {
        client = new UdpClient(localEndpoint)
        {
            EnableBroadcast = true
        };
    }

    public ValueTask<int> SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint endPoint,
        CancellationToken cancellationToken) => client.SendAsync(datagram, endPoint, cancellationToken);

    public ValueTask<UdpReceiveResult> ReceiveAsync(CancellationToken cancellationToken) =>
        client.ReceiveAsync(cancellationToken);

    public void Dispose() => client.Dispose();
}
