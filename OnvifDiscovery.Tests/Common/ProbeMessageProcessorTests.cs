using System.Net;
using System.Net.Sockets;
using System.Text;
using Moq;
using OnvifDiscovery.Common;
using OnvifDiscovery.Models;
using OnvifDiscovery.Udp;
using Shouldly;
using Xunit;

namespace OnvifDiscovery.Tests.Common;

public class ProbeMessageProcessorTests
{
    private const string VALID_MATCH =
        "<d:ProbeMatch><d:Types>dn:NetworkVideoTransmitter</d:Types>"
        + "<d:Scopes>onvif://www.onvif.org/hardware/Model onvif://www.onvif.org/mfr/Maker</d:Scopes>"
        + "<d:XAddrs>http://192.168.1.10/onvif/device_service</d:XAddrs></d:ProbeMatch>";

    private const string OTHER_VALID_MATCH =
        "<d:ProbeMatch><d:Scopes>onvif://www.onvif.org/hardware/Other</d:Scopes>"
        + "<d:XAddrs>http://192.168.1.11/onvif/device_service</d:XAddrs></d:ProbeMatch>";

    private static readonly IPEndPoint RemoteEndpoint = IPEndPoint.Parse("192.168.1.10:3702");

    private readonly Guid messageId = Guid.NewGuid();

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<unclosed>")]
    [InlineData("<html><body>unrelated</body></html>")]
    [InlineData("<Envelope xmlns=\"http://schemas.xmlsoap.org/soap/envelope/\" />")]
    [InlineData("<Envelope xmlns=\"http://www.w3.org/2003/05/soap-envelope\" />")]
    public void ProcessResponse_MalformedOrUnrelatedPayload_Ignored(string payload)
    {
        Process(payload).ShouldBeEmpty();
    }

    [Fact]
    public void ProcessResponse_TruncatedOrBinaryPayload_Ignored()
    {
        var envelope = CreateEnvelope($"uuid:{messageId}", VALID_MATCH);

        Process(envelope[..^10]).ShouldBeEmpty();
        Process([0x00, 0xFF, 0xFE, 0xC3, 0x28]).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("uuid:{0}")]
    [InlineData("urn:uuid:{0}")]
    [InlineData("URN:UUID:{0}")]
    [InlineData("{0}")]
    [InlineData(" \n uuid:{0} \n ")]
    public void ProcessResponse_MatchingRelatesTo_Accepted(string format)
    {
        Process(CreateEnvelope(string.Format(format, messageId), VALID_MATCH)).Count.ShouldBe(1);
        Process(CreateEnvelope(string.Format(format, messageId.ToString().ToUpperInvariant()), VALID_MATCH))
            .Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("uuid:")]
    [InlineData("uuid:7cf1c4a2-7f0d-4d57-a4a8-7f7d3b1f0f55")]
    [InlineData("uuid:{0}0")]
    [InlineData("uuid:{0}-extra")]
    [InlineData("uuid:0{0}")]
    [InlineData("other:{0}")]
    [InlineData("uuid:{0} uuid:{0}")]
    public void ProcessResponse_DifferentRelatesTo_Ignored(string format)
    {
        Process(CreateEnvelope(string.Format(format, messageId), VALID_MATCH)).ShouldBeEmpty();
    }

    [Fact]
    public void ProcessResponse_SeveralMatches_AllReturned()
    {
        var devices = Process(CreateEnvelope($"uuid:{messageId}", VALID_MATCH + OTHER_VALID_MATCH));

        devices.Select(d => d.Model).ShouldBe(["Model", "Other"]);
        devices.SelectMany(d => d.XAddresses).ShouldBe([
            "http://192.168.1.10/onvif/device_service",
            "http://192.168.1.11/onvif/device_service"
        ]);
    }

    [Theory]
    [InlineData("<d:ProbeMatch />")]
    [InlineData("<d:ProbeMatch><d:Scopes>onvif://www.onvif.org/hardware/Bad</d:Scopes></d:ProbeMatch>")]
    [InlineData("<d:ProbeMatch><d:XAddrs>  </d:XAddrs></d:ProbeMatch>")]
    [InlineData("<d:ProbeMatch><d:XAddrs><d:Nested /></d:XAddrs></d:ProbeMatch>")]
    public void ProcessResponse_InvalidMatch_DoesNotAffectOtherMatches(string invalidMatch)
    {
        var devices = Process(
            CreateEnvelope($"uuid:{messageId}", VALID_MATCH + invalidMatch + OTHER_VALID_MATCH));

        devices.Select(d => d.Model).ShouldBe(["Model", "Other"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<d:Scopes />")]
    [InlineData("<d:Scopes> \n </d:Scopes>")]
    public void ProcessResponse_NoScopes_ReturnedWithEmptyMetadata(string scopes)
    {
        var match = $"<d:ProbeMatch>{scopes}<d:XAddrs>\n http://192.168.1.10/a  http://192.168.1.10/b \n</d:XAddrs>"
                    + "</d:ProbeMatch>";

        var device = Process(CreateEnvelope($"uuid:{messageId}", match)).ShouldHaveSingleItem();

        device.XAddresses.ShouldBe(["http://192.168.1.10/a", "http://192.168.1.10/b"]);
        device.Address.ShouldBe("192.168.1.10");
        device.Types.ShouldBeEmpty();
        device.Scopes.ShouldBeEmpty();
        device.Model.ShouldBeEmpty();
        device.Mfr.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<!DOCTYPE Envelope>")]
    [InlineData("<!DOCTYPE Envelope [<!ENTITY e \"value\">]>")]
    [InlineData("<!DOCTYPE Envelope SYSTEM \"http://192.0.2.1/external.dtd\">")]
    public void ProcessResponse_Dtd_Rejected(string doctype)
    {
        var envelope = CreateEnvelope($"uuid:{messageId}", VALID_MATCH);

        Process(envelope).Count.ShouldBe(1);
        Process(doctype + envelope).ShouldBeEmpty();
    }

    [Fact]
    public void ProcessResponse_ByteOrderMark_Accepted()
    {
        var envelope = CreateEnvelope($"uuid:{messageId}", VALID_MATCH);

        Process([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(envelope)]).Count.ShouldBe(1);
    }

    [Fact]
    public async Task DiscoverAsync_ValidResponseAfterMalformedOne_EveryMatchEmitted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var discovery = CreateDiscovery(relatesTo => new[]
        {
            CreateResult("not xml"),
            CreateResult(CreateEnvelope(relatesTo, VALID_MATCH + OTHER_VALID_MATCH))
        }.ToAsyncEnumerable());

        var devices = await discovery.DiscoverAsync(1, cancellationToken).ToListAsync(cancellationToken);

        devices.Select(d => d.Model).ShouldBe(["Model", "Other"]);
    }

    [Fact]
    public async Task DiscoverAsync_TransportFailure_IsNotTreatedAsMalformedResponse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var discovery = CreateDiscovery(_ => throw new SocketException((int)SocketError.NetworkDown));

        await Should.ThrowAsync<SocketException>(async () =>
            await discovery.DiscoverAsync(1, cancellationToken).ToListAsync(cancellationToken));
    }

    [Fact]
    public async Task DiscoverAsync_CancelledAfterMalformedResponse_ThrowsOperationCanceled()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var discovery = CreateDiscovery(_ => MalformedThenCancel(cts));

        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await discovery.DiscoverAsync(30, cts.Token).ToListAsync(CancellationToken.None));
    }

    private static async IAsyncEnumerable<UdpReceiveResult> MalformedThenCancel(CancellationTokenSource cts)
    {
        yield return CreateResult("not xml");
        await cts.CancelAsync();
        cts.Token.ThrowIfCancellationRequested();
    }

    private static Discovery CreateDiscovery(Func<string, IAsyncEnumerable<UdpReceiveResult>> receive)
    {
        var relatesTo = string.Empty;
        var client = new Mock<IUdpClient>();
        client.Setup(c =>
                c.SendAsync(It.IsAny<byte[]>(), It.IsAny<IPEndPoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(200)
            .Callback<byte[], IPEndPoint, CancellationToken>((datagram, _, _) =>
            {
                var probe = Encoding.UTF8.GetString(datagram);
                relatesTo = probe.Split("<w:MessageID>")[1].Split("</w:MessageID>")[0];
            });
        client.Setup(c => c.ReceiveResultsAsync(It.IsAny<CancellationToken>())).Returns(() => receive(relatesTo));

        var factory = new Mock<IUdpClientFactory>();
        factory.Setup(f => f.CreateClientForeachInterface()).Returns([client.Object]);
        return new Discovery(factory.Object);
    }

    private IReadOnlyList<DiscoveryDevice> Process(string payload) => Process(Encoding.UTF8.GetBytes(payload));

    private IReadOnlyList<DiscoveryDevice> Process(byte[] payload) =>
        ProbeMessageProcessor.ProcessResponse(new UdpReceiveResult(payload, RemoteEndpoint), messageId);

    private static UdpReceiveResult CreateResult(string payload) =>
        new(Encoding.UTF8.GetBytes(payload), RemoteEndpoint);

    private static string CreateEnvelope(string relatesTo, string matches) =>
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\""
        + " xmlns:a=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\""
        + " xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\">"
        + $"<s:Header><a:RelatesTo>{relatesTo}</a:RelatesTo></s:Header>"
        + $"<s:Body><d:ProbeMatches>{matches}</d:ProbeMatches></s:Body></s:Envelope>";
}
