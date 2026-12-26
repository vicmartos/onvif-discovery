using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OnvifDiscovery.Models;

namespace OnvifDiscovery.Common;

internal static class ProbeMessageProcessor
{
    private static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Addressing = "http://schemas.xmlsoap.org/ws/2004/08/addressing";
    private static readonly XNamespace Discovery = "http://schemas.xmlsoap.org/ws/2005/04/discovery";

    /// <summary>
    ///     Creates a device for every valid probe match in a datagram.
    ///     Malformed datagrams and responses to other probes produce no devices.
    /// </summary>
    internal static IReadOnlyList<DiscoveryDevice> ProcessResponse(UdpReceiveResult response, Guid messageId)
    {
        var envelope = ParseEnvelope(response.Buffer);
        if (envelope is null || !IsFromProbeMessage(messageId, envelope))
        {
            return [];
        }

        // Matches are read one by one so that an invalid match does not affect the others.
        return envelope.Elements(Soap + "Body")
            .Elements(Discovery + "ProbeMatches")
            .Elements(Discovery + "ProbeMatch")
            .Select(ReadProbeMatch)
            .Where(match => !string.IsNullOrWhiteSpace(match.XAddrs))
            .Select(match => DeviceFactory.CreateDevice(match, response.RemoteEndPoint))
            .ToArray();
    }

    private static XElement? ParseEnvelope(byte[] datagram)
    {
        // Datagrams come from untrusted hosts: never process DTDs or resolve external resources.
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        try
        {
            using var textReader = new StreamReader(new MemoryStream(datagram), Encoding.UTF8);
            using var xmlReader = XmlReader.Create(textReader, settings);
            var root = XElement.Load(xmlReader);
            return root.Name == Soap + "Envelope" ? root : null;
        } catch (XmlException)
        {
            return null;
        }
    }

    private static bool IsFromProbeMessage(Guid messageId, XElement envelope) =>
        envelope.Elements(Soap + "Header")
            .Elements(Addressing + "RelatesTo")
            .Any(relatesTo => NormalizeMessageId(relatesTo.Value)
                .Equals(messageId.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     Devices may answer with "urn:uuid:{id}", "uuid:{id}" or the bare id, regardless of the form that was sent
    /// </summary>
    private static string NormalizeMessageId(string value) =>
        RemovePrefix(RemovePrefix(value.Trim(), "urn:"), "uuid:");

    private static string RemovePrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value[prefix.Length..] : value;

    private static ProbeMatch ReadProbeMatch(XElement match) => new()
    {
        Types = ReadValue(match, "Types"),
        Scopes = ReadValue(match, "Scopes"),
        XAddrs = ReadValue(match, "XAddrs")
    };

    private static string ReadValue(XElement match, string name) =>
        match.Element(Discovery + name)?.Value ?? string.Empty;
}
