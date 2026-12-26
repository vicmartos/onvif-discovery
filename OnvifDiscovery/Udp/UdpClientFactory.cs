using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OnvifDiscovery.Udp;

internal class UdpClientFactory : IUdpClientFactory
{
    private readonly Func<IEnumerable<NetworkInterface>> getNetworkInterfaces;
    private readonly Func<IPEndPoint, IUdpClient> createClient;

    public UdpClientFactory()
        : this(NetworkInterface.GetAllNetworkInterfaces, localEndPoint => new UdpClientWrapper(localEndPoint))
    { }

    internal UdpClientFactory(Func<IEnumerable<NetworkInterface>> getNetworkInterfaces,
        Func<IPEndPoint, IUdpClient> createClient)
    {
        this.getNetworkInterfaces = getNetworkInterfaces;
        this.createClient = createClient;
    }

    public IEnumerable<IUdpClient> CreateClientForeachInterface()
    {
        var clients = new List<IUdpClient>();

        foreach (var adapter in getNetworkInterfaces())
        {
            if (!IsValidAdapter(adapter))
            {
                continue;
            }

            foreach (var address in adapter.GetIPProperties().UnicastAddresses.Select(x => x.Address))
            {
                if (address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                IPEndPoint myLocalEndPoint = new(address, 0); // port does not matter
                try
                {
                    clients.Add(createClient(myLocalEndPoint));
                } catch (SocketException)
                {
                    // Discard clients that produces a SocketException when created
                }
            }
        }

        return clients;
    }

    private static bool IsValidAdapter(NetworkInterface adapter) =>
        // Only select interfaces that are Ethernet type and support IPv4 (important to minimize waiting time)
        (adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
         adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) &&
        adapter.OperationalStatus != OperationalStatus.Down &&
        adapter.Supports(NetworkInterfaceComponent.IPv4);
}
