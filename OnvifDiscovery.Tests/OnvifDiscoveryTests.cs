using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using Moq;
using OnvifDiscovery.Exceptions;
using OnvifDiscovery.Models;
using OnvifDiscovery.Tests.TestHelpers;
using OnvifDiscovery.Udp;
using Shouldly;
using Xunit;

namespace OnvifDiscovery.Tests;

public sealed class OnvifDiscoveryTests : IDisposable
{
    // Only stops a broken test from hanging. No assertion depends on real time.
    private readonly CancellationTokenSource hangGuard =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    private readonly FakeTimeProvider timeProvider = new();
    private readonly Mock<IUdpClientFactory> udpClientFactoryMock = new();
    private readonly Discovery wSDiscovery;
    private readonly CancellationToken cancellationToken;

    public OnvifDiscoveryTests()
    {
        wSDiscovery = new Discovery(udpClientFactoryMock.Object, timeProvider);
        cancellationToken = hangGuard.Token;
        hangGuard.CancelAfter(TimeSpan.FromSeconds(30));
    }

    public void Dispose() => hangGuard.Dispose();

    [Fact]
    public async Task DiscoverAsync_ClientFactoryMissingClients_ThrowsException()
    {
        // Arrange
        SetupClients();

        // Act
        var act = async () => await wSDiscovery.DiscoverAsync(5, cancellationToken).ToListAsync(cancellationToken);

        // Assert
        await Should.ThrowAsync<DiscoveryException>(act);
    }

    [Fact]
    public async Task DiscoverAsync_OneClient_TwoCameras_ReturnsListWithTwoCameras()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        await using var devices = StartDiscovery(1);
        var messageId = await ReadProbeMessageId(client);
        var camera1 = CreateCamera(messageId, "192.168.1.12");
        var camera2 = CreateCamera(messageId, "192.168.1.14", "Samsung");

        // Act and Assert
        client.Respond(camera1);
        await ShouldDiscover(devices, camera1);
        client.Respond(camera2);
        await ShouldDiscover(devices, camera2);
        await ShouldFinishOnTimeout(devices, 1);

        client.Closed.IsCompletedSuccessfully.ShouldBeTrue();
        udpClientFactoryMock.Verify(cf => cf.CreateClientForeachInterface(), Times.Once);
    }

    [Fact]
    public async Task DiscoverAsync_TwoClients_TwoCamerasPerClient_ReturnsAllCameras()
    {
        // Arrange
        var client1 = new FakeUdpClient();
        var client2 = new FakeUdpClient();
        SetupClients(client1, client2);
        await using var devices = StartDiscovery(1);
        var messageId1 = await ReadProbeMessageId(client1);
        var messageId2 = await ReadProbeMessageId(client2);

        // Act and Assert
        await RespondAndShouldDiscover(client1, devices, CreateCamera(messageId1, "192.168.1.12"));
        await RespondAndShouldDiscover(client2, devices, CreateCamera(messageId2, "192.168.1.14", "Samsung"));
        await RespondAndShouldDiscover(client1, devices, CreateCamera(messageId1, "192.168.1.16", "Samsung"));
        await RespondAndShouldDiscover(client2, devices, CreateCamera(messageId2, "192.168.1.18"));
        await ShouldFinishOnTimeout(devices, 1);

        client1.Closed.IsCompletedSuccessfully.ShouldBeTrue();
        client2.Closed.IsCompletedSuccessfully.ShouldBeTrue();
        udpClientFactoryMock.Verify(cf => cf.CreateClientForeachInterface(), Times.Once);
    }

    [Fact]
    public async Task DiscoverAsync_CancelBeforeFinish_ThrowsOperationCanceledException()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var devices = StartDiscovery(5, cancellation.Token);
        var messageId = await ReadProbeMessageId(client);
        await RespondAndShouldDiscover(client, devices, CreateCamera(messageId, "192.168.1.12"));

        // Act
        await cancellation.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(async () => await devices.MoveNextAsync());
        await client.Closed.WaitAsync(cancellationToken);
        cancellationToken.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task DiscoverAsync_WithChannelWriter_CancelBeforeFinish_ThrowsAndCompletesChannel()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        var channel = Channel.CreateUnbounded<DiscoveryDevice>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var discovery = wSDiscovery.DiscoverAsync(channel.Writer, 5, cancellation.Token);
        await ReadProbeMessageId(client);

        // Act
        await cancellation.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(discovery);
        await Should.ThrowAsync<OperationCanceledException>(channel.Reader.Completion);
        client.Closed.IsCompletedSuccessfully.ShouldBeTrue();
        cancellationToken.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task DiscoverAsync_DuplicatedResultsFromMultipleInterfaces_ResultDoesNotHaveDuplications()
    {
        // Arrange
        var clientA = new FakeUdpClient();
        var clientB = new FakeUdpClient();
        SetupClients(clientA, clientB);
        await using var devices = StartDiscovery(1);
        var cameraA = CreateCamera(await ReadProbeMessageId(clientA), "192.168.1.12", port: 1000);
        var cameraB = CreateCamera(await ReadProbeMessageId(clientB), "192.168.1.12", port: 1000);
        await RespondAndShouldDiscover(clientA, devices, cameraA);

        // Act
        clientB.Respond(cameraB);

        // Assert
        // Responses are processed in order, so discovering the next camera proves the duplicate was discarded
        await RespondAndShouldDiscover(clientB, devices, CreateCamera(cameraB.MessageId, "192.168.1.13"));
        await ShouldFinishOnTimeout(devices, 1);
    }

    [Fact]
    public async Task
        DiscoverAsync_ResultsFromMultipleInterfacesAndSameIpButDifferentPortForXAddress_ReturnsBothDevices()
    {
        // Arrange
        var clientA = new FakeUdpClient();
        var clientB = new FakeUdpClient();
        SetupClients(clientA, clientB);
        await using var devices = StartDiscovery(1);
        var cameraA = CreateCamera(await ReadProbeMessageId(clientA), "192.168.1.12", port: 1000);
        var cameraB = CreateCamera(await ReadProbeMessageId(clientB), "192.168.1.12", port: 1001);

        // Act and Assert
        await RespondAndShouldDiscover(clientA, devices, cameraA);
        await RespondAndShouldDiscover(clientB, devices, cameraB);
        await ShouldFinishOnTimeout(devices, 1);
    }

    [Fact]
    public async Task DiscoverAsync_ResponseWithNoHeader_DiscardsAndNotCrash()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        await using var devices = StartDiscovery(1);
        var messageId = await ReadProbeMessageId(client);
        var cameraWithNoHeader = CreateCamera(messageId, "192.168.1.14", "Samsung");

        // Act
        client.Respond(Utils.CreateProbeResponseWithNullHeader(cameraWithNoHeader), cameraWithNoHeader.IP);

        // Assert
        // Responses are processed in order, so discovering the next camera proves the invalid one was discarded
        await RespondAndShouldDiscover(client, devices, CreateCamera(messageId, "192.168.1.12"));
        await ShouldFinishOnTimeout(devices, 1);
    }

    [Fact]
    public async Task DiscoverAsync_ContinuouslyDiscoversNewCameras_UntilTimeout()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        await using var devices = StartDiscovery(1);
        var messageId = await ReadProbeMessageId(client);

        // Act and Assert
        for (var cameraNumber = 1; cameraNumber <= 4; cameraNumber++)
        {
            timeProvider.Advance(TimeSpan.FromMilliseconds(200));
            await RespondAndShouldDiscover(client, devices, CreateCamera(messageId, $"192.168.1.{cameraNumber}"));
        }

        timeProvider.Advance(TimeSpan.FromMilliseconds(199));
        await RespondAndShouldDiscover(client, devices, CreateCamera(messageId, "192.168.1.5"));
        timeProvider.Advance(TimeSpan.FromMilliseconds(1));
        (await devices.MoveNextAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task DiscoverAsync_PublicConstructor_ZeroTimeout_FinishesUsingSystemClock()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        var discovery = new Discovery(udpClientFactoryMock.Object);

        // Act
        var devices = await discovery.DiscoverAsync(0, cancellationToken).ToListAsync(cancellationToken);

        // Assert
        devices.ShouldBeEmpty();
        client.Closed.IsCompletedSuccessfully.ShouldBeTrue();
    }

    [Fact]
    public async Task DiscoverAsync_ResendsSameProbe_Every500Milliseconds()
    {
        // Arrange
        var client = new FakeUdpClient();
        SetupClients(client);
        await using var devices = StartDiscovery(5);
        var firstProbe = await client.Probes.ReadAsync(cancellationToken);
        firstProbe.EndPoint.ShouldBe(IPEndPoint.Parse("239.255.255.250:3702"));

        // Act and Assert
        timeProvider.Advance(TimeSpan.FromMilliseconds(499));
        client.Probes.TryRead(out _).ShouldBeFalse();
        timeProvider.Advance(TimeSpan.FromMilliseconds(1));
        (await client.Probes.ReadAsync(cancellationToken)).ShouldBe(firstProbe);
        await ShouldFinishOnTimeout(devices, 5);
    }

    [Fact]
    public async Task DiscoverAsync_ThrowsException_WhenSendingProbeMessage_ThrowsException()
    {
        // Arrange
        var sendError = new InvalidOperationException("Error sending udp message");
        var client = new FakeUdpClient { SendError = sendError };
        SetupClients(client);
        await using var devices = StartDiscovery(5);

        // Act
        // The send error surfaces once the receive loop also ends
        timeProvider.Advance(TimeSpan.FromSeconds(5));

        // Assert
        var exception = await Should.ThrowAsync<Exception>(async () => await devices.MoveNextAsync());
        exception.Message.ShouldBe(sendError.Message);
    }

    [Fact]
    public async Task DiscoverAsync_WithChannelWriter_TwoClients_ReturnsAllCameras()
    {
        // Arrange
        var client1 = new FakeUdpClient();
        var client2 = new FakeUdpClient();
        SetupClients(client1, client2);
        var channel = Channel.CreateUnbounded<DiscoveryDevice>();
        var discovery = wSDiscovery.DiscoverAsync(channel.Writer, 1, cancellationToken);
        await using var devices = channel.Reader.ReadAllAsync(cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        var messageId1 = await ReadProbeMessageId(client1);
        var messageId2 = await ReadProbeMessageId(client2);

        // Act and Assert
        await RespondAndShouldDiscover(client1, devices, CreateCamera(messageId1, "192.168.1.12"));
        await RespondAndShouldDiscover(client2, devices, CreateCamera(messageId2, "192.168.1.14", "Samsung"));
        await ShouldFinishOnTimeout(devices, 1);
        await discovery;
    }

    private void SetupClients(params IUdpClient[] clients) =>
        udpClientFactoryMock.Setup(cf => cf.CreateClientForeachInterface()).Returns(clients);

    private IAsyncEnumerator<DiscoveryDevice> StartDiscovery(int timeout, CancellationToken? token = null) =>
        wSDiscovery.DiscoverAsync(timeout, token ?? cancellationToken).GetAsyncEnumerator(cancellationToken);

    private async Task<Guid> ReadProbeMessageId(FakeUdpClient client) =>
        (await client.Probes.ReadAsync(cancellationToken)).MessageId;

    private async Task ShouldFinishOnTimeout(IAsyncEnumerator<DiscoveryDevice> devices, int timeout)
    {
        timeProvider.Advance(TimeSpan.FromSeconds(timeout));
        (await devices.MoveNextAsync()).ShouldBeFalse();
    }

    private static async Task RespondAndShouldDiscover(FakeUdpClient client,
        IAsyncEnumerator<DiscoveryDevice> devices, TestCamera camera)
    {
        client.Respond(camera);
        await ShouldDiscover(devices, camera);
    }

    private static async Task ShouldDiscover(IAsyncEnumerator<DiscoveryDevice> devices, TestCamera camera)
    {
        (await devices.MoveNextAsync()).ShouldBeTrue();
        devices.Current.Address.ShouldBe(camera.IP);
        devices.Current.Model.ShouldBe(camera.Model);
        devices.Current.Mfr.ShouldBe(camera.Manufacturer);
        devices.Current.XAddresses.ShouldBe([$"http://{camera.XAddressIp}/onvif/device_service"]);
    }

    private static TestCamera CreateCamera(Guid messageId, string ip, string brand = "Axis", int? port = null) =>
        new(messageId, Guid.NewGuid(), $"{brand}Hardware", $"{brand}Name", ip, port);
}
