using OnvifDiscovery.Udp;
using Shouldly;
using Xunit;

namespace OnvifDiscovery.Tests.Client;

/// <summary>
///     Tests that use the network interfaces of the host. They only run when explicitly requested
/// </summary>
[Trait("Category", "Integration")]
public class UdpClientFactoryIntegrationTests
{
    [Fact(Explicit = true)]
    public void CreateClientForeachInterface_HostWithActiveAdapter_InstancesReturned()
    {
        // Arrange
        var factory = new UdpClientFactory();

        // Act
        var clients = factory.CreateClientForeachInterface().ToArray();

        // Assert
        try
        {
            clients.Length.ShouldBeGreaterThanOrEqualTo(1);
            clients.ShouldAllBe(c => c is UdpClientWrapper);
        } finally
        {
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }
    }
}
