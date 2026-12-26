using System.Net;
using OnvifDiscovery.Models;

namespace OnvifDiscovery.Common;

internal static class DeviceFactory
{
    internal static DiscoveryDevice CreateDevice(ProbeMatch probeMatch, IPEndPoint remoteEndpoint)
    {
        var scopes = probeMatch.Scopes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var (model, manufacturer) = ParseScopes(scopes);
        return new DiscoveryDevice(
            SplitAndTrim(probeMatch.Types),
            SplitAndTrim(probeMatch.XAddrs),
            model,
            manufacturer,
            remoteEndpoint.Address.ToString(),
            scopes
        );
    }

    private static (string Model, string Manufacturer) ParseScopes(IEnumerable<string> scopes)
    {
        string? model = null;
        string? manufacturer = null;
        string? name = null;
        foreach (var scope in scopes)
        {
            var (category, value) = ParseScope(scope);
            switch (category)
            {
                case "hardware":
                    model ??= value;
                    break;
                case "mfr":
                case "manufacturer":
                    manufacturer ??= value;
                    break;
                case "name":
                    name ??= value;
                    break;
            }
        }

        // Use the first word of the device name when no manufacturer was advertised.
        manufacturer ??= name?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return (model ?? string.Empty, manufacturer ?? string.Empty);
    }

    private static (string? Category, string? Value) ParseScope(string scope)
    {
        if (!Uri.TryCreate(scope, UriKind.Absolute, out _))
        {
            return (null, null);
        }

        // Read the path from the original text: Uri would cut values at a raw '#' or '?' and resolve dot segments.
        var segments = GetPathSegments(scope);

        // Some devices nest metadata under a leading "acc" segment, e.g. /acc/mfr/value.
        var categoryIndex = segments.Length > 0 && IsAccSegment(segments[0]) ? 1 : 0;
        if (segments.Length < categoryIndex + 2)
        {
            return (null, null);
        }

        var category = segments[categoryIndex].ToLowerInvariant();

        // ONVIF allows path values for hardware. Other values use the last segment, e.g. /name/acc/value.
        var rawValue = category == "hardware"
            ? string.Join('/', segments.Skip(categoryIndex + 1))
            : segments[^1];

        // Segments are split before decoding so encoded slashes remain part of the value.
        var value = Uri.UnescapeDataString(rawValue);
        return string.IsNullOrWhiteSpace(value) ? (null, null) : (category, value);
    }

    private static string[] GetPathSegments(string scope)
    {
        const string authorityPrefix = "://";
        var prefixIndex = scope.IndexOf(authorityPrefix, StringComparison.Ordinal);
        if (prefixIndex < 0)
        {
            return [];
        }

        var pathIndex = scope.IndexOf('/', prefixIndex + authorityPrefix.Length);
        return pathIndex < 0 ? [] : scope[pathIndex..].Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool IsAccSegment(string segment) => segment.Equals("acc", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> SplitAndTrim(string value) =>
        value.Split().Select(part => part.Trim());
}
