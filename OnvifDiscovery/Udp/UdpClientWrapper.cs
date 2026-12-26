using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace OnvifDiscovery.Udp;

/// <summary>
///     Udp client bound to a single network interface, which defines how socket failures are handled.
/// </summary>
/// <remarks>
///     <list type="bullet">
///         <item>Cancellation always surfaces as <see cref="OperationCanceledException" />.</item>
///         <item>
///             Receive errors caused by a single peer or datagram (see <see cref="IsRecoverableReceiveError" />) are
///             retried until cancellation, waiting between consecutive errors from <see cref="InitialBackoff" /> up to
///             <see cref="MaxBackoff" />. A successful receive resets the wait.
///         </item>
///         <item>
///             Any other socket error, any send error and unexpected disposal are propagated with the same exception
///             type and a message that identifies the interface.
///         </item>
///     </list>
/// </remarks>
internal sealed class UdpClientWrapper : IUdpClient
{
    internal static readonly TimeSpan InitialBackoff = TimeSpan.FromMilliseconds(10);
    internal static readonly TimeSpan MaxBackoff = TimeSpan.FromMilliseconds(250);

    private readonly IUdpSocket socket;
    private readonly IPAddress localAddress;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    public UdpClientWrapper(IPEndPoint localEndpoint)
        : this(new UdpSocket(localEndpoint), localEndpoint.Address, Task.Delay)
    { }

    internal UdpClientWrapper(IUdpSocket socket, IPAddress localAddress,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        this.socket = socket;
        this.localAddress = localAddress;
        this.delay = delay;
    }

    public async Task<int> SendAsync(byte[] datagram, IPEndPoint endPoint, CancellationToken cancellationToken)
    {
        try
        {
            return await socket.SendAsync(datagram, endPoint, cancellationToken);
        } catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            throw CreateFailure(ex, "send", cancellationToken);
        }
    }

    public async IAsyncEnumerable<UdpReceiveResult> ReceiveResultsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            yield return await ReceiveNextAsync(cancellationToken);
        }
    }

    public void Close() => socket.Dispose();

    public void Dispose() => socket.Dispose();

    private async Task<UdpReceiveResult> ReceiveNextAsync(CancellationToken cancellationToken)
    {
        var backoff = InitialBackoff;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await socket.ReceiveAsync(cancellationToken);
            } catch (SocketException ex) when (IsRecoverableReceiveError(ex.SocketErrorCode))
            {
                // The socket is still usable, wait below and receive again
            } catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                throw CreateFailure(ex, "receive", cancellationToken);
            }

            await delay(backoff, cancellationToken);
            backoff = backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
        }
    }

    /// <summary>
    ///     Errors that report a problem with one peer or datagram and leave the socket usable
    /// </summary>
    private static bool IsRecoverableReceiveError(SocketError error) => error is
        // A peer rejected an earlier datagram (ICMP port unreachable). Windows reports it as a reset, see issue #13
        SocketError.ConnectionReset or SocketError.ConnectionRefused or
        // An earlier datagram expired in transit (ICMP time exceeded)
        SocketError.NetworkReset or
        // The received datagram did not fit in the buffer and was discarded
        SocketError.MessageSize;

    private Exception CreateFailure(Exception exception, string operation, CancellationToken cancellationToken)
    {
        // Closing the socket aborts pending operations, which is expected once cancellation was requested
        var isAborted = exception is ObjectDisposedException
            or SocketException { SocketErrorCode: SocketError.OperationAborted or SocketError.Interrupted };
        if (isAborted && cancellationToken.IsCancellationRequested)
        {
            return new OperationCanceledException(exception.Message, exception, cancellationToken);
        }

        var message = $"UDP {operation} failed on interface {localAddress}: {exception.Message}";
        return exception is SocketException socketException
            ? new SocketException((int)socketException.SocketErrorCode, message)
            : new ObjectDisposedException(message, exception);
    }
}
