using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("OnvifDiscovery.Tests")]

namespace OnvifDiscovery.Common;

internal static class Constants
{
#pragma warning disable S1313 // WS-Discovery specifies this fixed multicast address.
    public const string WS_MULTICAST_ADDRESS = "239.255.255.250";
#pragma warning restore S1313
    public const int WS_MULTICAST_PORT = 3702;

    public const string WS_PROBE_MESSAGE =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
        + "<e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\""
        + " xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\""
        + " xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\""
        + " xmlns:tds=\"https://www.onvif.org/ver10/device/wsdl/devicemgmt.wsdl\""
        + " xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\">"
        + "<e:Header>"
        + "<w:MessageID>uuid:{0}</w:MessageID>"
        + "<w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To> "
        + "<w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>"
        + "</e:Header>"
        + "<e:Body>"
        + "<d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe>"
        + "</e:Body>"
        + "</e:Envelope>";
}
