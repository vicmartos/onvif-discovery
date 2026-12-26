using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Moq;
using OnvifDiscovery.Tests.TestHelpers;
using OnvifDiscovery.Udp;
using Shouldly;
using Xunit;

namespace OnvifDiscovery.Tests.Client;

public class UdpClientFactoryTests
{
    private readonly List<IPEndPoint> createdEndPoints = [];

    [Theory]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true)]
    [InlineData(NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Unknown, true, true)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Down, true, false)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Up, false, false)]
    [InlineData(NetworkInterfaceType.Loopback, OperationalStatus.Up, true, false)]
    [InlineData(NetworkInterfaceType.Tunnel, OperationalStatus.Up, true, false)]
    public void CreateClientForeachInterface_OnlyUsesEligibleAdapters(NetworkInterfaceType type,
        OperationalStatus status, bool supportsIPv4, bool isEligible)
    {
        // Arrange
        var factory = CreateFactory(CreateAdapter(type, status, supportsIPv4, "192.168.1.10"));

        // Act
        var clients = factory.CreateClientForeachInterface().ToArray();

        // Assert
        clients.Length.ShouldBe(isEligible ? 1 : 0);
    }

    [Fact]
    public void CreateClientForeachInterface_CreatesOneClientForEachIPv4Address()
    {
        // Arrange
        var factory = CreateFactory(
            CreateAdapter(NetworkInterfaceType.Ethernet, OperationalStatus.Up, true,
                "192.168.1.10", "fe80::1", "192.168.1.11"),
            CreateAdapter(NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, "10.0.0.5"));

        // Act
        var clients = factory.CreateClientForeachInterface().ToArray();

        // Assert
        clients.Length.ShouldBe(3);
        createdEndPoints.ShouldBe([
            new IPEndPoint(IPAddress.Parse("192.168.1.10"), 0),
            new IPEndPoint(IPAddress.Parse("192.168.1.11"), 0),
            new IPEndPoint(IPAddress.Parse("10.0.0.5"), 0)
        ]);
    }

    [Fact]
    public void CreateClientForeachInterface_SocketExceptionCreatingClient_DiscardsOnlyThatClient()
    {
        // Arrange
        var adapter = CreateAdapter(NetworkInterfaceType.Ethernet, OperationalStatus.Up, true,
            "192.168.1.10", "192.168.1.11");
        var client = new FakeUdpClient();
        var factory = new UdpClientFactory(() => [adapter], endPoint =>
            endPoint.Address.Equals(IPAddress.Parse("192.168.1.10"))
                ? throw new SocketException((int)SocketError.AddressNotAvailable)
                : client);

        // Act
        var clients = factory.CreateClientForeachInterface().ToArray();

        // Assert
        clients.ShouldBe([client]);
    }

    [Fact]
    public void CreateClientForeachInterface_NoAdapters_ReturnsEmpty()
    {
        // Arrange
        var factory = CreateFactory();

        // Act
        var clients = factory.CreateClientForeachInterface();

        // Assert
        clients.ShouldBeEmpty();
    }

    private UdpClientFactory CreateFactory(params NetworkInterface[] adapters) =>
        new(() => adapters, endPoint =>
        {
            createdEndPoints.Add(endPoint);
            return new FakeUdpClient();
        });

    private static NetworkInterface CreateAdapter(NetworkInterfaceType type, OperationalStatus status,
        bool supportsIPv4, params string[] addresses)
    {
        var addressInformation = addresses.Select(address =>
        {
            var information = new Mock<UnicastIPAddressInformation>();
            information.Setup(i => i.Address).Returns(IPAddress.Parse(address));
            return information.Object;
        }).ToList();
        var unicastAddresses = new Mock<UnicastIPAddressInformationCollection>();
        unicastAddresses.Setup(c => c.GetEnumerator()).Returns(() => addressInformation.GetEnumerator());
        var properties = new Mock<IPInterfaceProperties>();
        properties.Setup(p => p.UnicastAddresses).Returns(unicastAddresses.Object);
        var adapter = new Mock<NetworkInterface>();
        adapter.Setup(a => a.NetworkInterfaceType).Returns(type);
        adapter.Setup(a => a.OperationalStatus).Returns(status);
        adapter.Setup(a => a.Supports(NetworkInterfaceComponent.IPv4)).Returns(supportsIPv4);
        adapter.Setup(a => a.GetIPProperties()).Returns(properties.Object);
        return adapter.Object;
    }
}
