using System.Net;
using System.Net.Sockets;

namespace OnvifDiscovery.Udp;

/// <summary>
///     The raw socket operations used by <see cref="UdpClientWrapper" />, so its error handling can be tested without a
///     network
/// </summary>
internal interface IUdpSocket : IDisposable
{
    ValueTask<int> SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint endPoint, CancellationToken cancellationToken);

    ValueTask<UdpReceiveResult> ReceiveAsync(CancellationToken cancellationToken);
}
